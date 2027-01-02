//! Adds the hooks to one method.

use std::rc::Rc;

use super::members::{Callee, Field};
use super::runtime::{Condition, Model, Source, is_atomic_type};
use super::{Error, ModuleRewriter, Role};
use crate::core::stacks::Site;
use crate::detector::{self, MethodInfo, SiteInfo};
use crate::hooks::Hook;
use crate::il::body::{Argument, Body, Edits, Instruction, Output};
use crate::il::opcodes::{self as op, Opcode, VARIABLE};
use crate::il::reader::IlError;
use crate::il::signature::{
    BYREF, I2, I4, I8, MethodSig, NATIVE_INT, OBJECT, R4, R8, Shape, TypeSig, U1, read_locals,
    write_locals,
};

/// The hooks need at most this number of values on the stack, above those of the method.
const EXTRA_STACK: u16 = 8;

/// What the reports call an access that is not to a field.
const ARRAY_ELEMENT: &str = "an element of an array";
const ADDRESS: &str = "a reference to a variable";

/// The method to rewrite.
pub(super) struct Target {
    pub(super) token: u32,
    pub(super) name: String,
    pub(super) type_name: String,
    /// The end of the method is before the uses of the type
    pub(super) is_static_constructor: bool,
    /// The static constructor of the type ends before the method starts
    pub(super) needs_static_constructor: bool,
    /// The runtime takes a lock around the method
    pub(super) is_synchronized: bool,
    pub(super) signature: MethodSig,
    pub(super) model: Option<Model>,
}

/// What an instruction takes its value from.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
enum Origin {
    /// The stack of the thread: nobody else uses it
    Local,
    Shape(Shape),
}

pub(super) struct MethodRewriter<'a> {
    module: &'a mut ModuleRewriter,
    target: &'a Target,
    body: Body,
    entry_points: Vec<bool>,
    locals: Vec<TypeSig>,
    /// The locals added for the hooks: their type, the use that they have, and their index
    temporaries: Vec<(TypeSig, usize, u16)>,
    /// The index of the method in the detector, once it has a hook
    method: Option<u32>,
    edits: Edits,
}

impl<'a> MethodRewriter<'a> {
    pub(super) fn new(
        module: &'a mut ModuleRewriter,
        target: &'a Target,
        body: Body,
    ) -> Result<Self, Error> {
        let locals = if body.locals == 0 {
            Vec::new()
        } else {
            read_locals(&module.metadata.standalone_signature(body.locals)?)?
        };
        Ok(Self {
            entry_points: body.entry_points(),
            module,
            target,
            body,
            locals,
            temporaries: Vec::new(),
            method: None,
            edits: Edits::default(),
        })
    }

    /// Adds the hooks. Returns the new body, or `None` if the method doesn't need any.
    pub(super) fn rewrite(mut self) -> Result<Option<Output>, Error> {
        if self.module.role == Role::Checked {
            self.add_entry(Hook::Enter)?;
        }
        if self.target.needs_static_constructor {
            let instructions = self.type_hook(Hook::StaticConstructorAcquire)?;
            self.edits.start.extend(instructions);
        }
        if self.target.is_synchronized {
            let instructions = self.synchronized_hook(true)?;
            self.edits.start.extend(instructions);
        }
        if let Some(model) = self.target.model {
            self.add_model_start(model)?;
        }

        let mut start = 0;
        for index in 0..self.body.instructions.len() {
            let Some(instruction) = self.body.instructions.get(index).cloned() else {
                break;
            };
            match instruction.code {
                // The hooks go before the prefixes of the instruction
                op::VOLATILE | op::UNALIGNED | op::TAIL | op::CONSTRAINED | op::READONLY => {
                    continue;
                }
                _ => self.add_hooks(start, index, &instruction)?,
            }
            start = index.saturating_add(1);
        }

        if self.edits.is_empty() {
            return Ok(None);
        }

        let locals = write_locals(&self.locals)?;
        let locals = self.module.metadata.signature_token(&locals)?;
        Ok(Some(self.body.write(&self.edits, locals, EXTRA_STACK)?))
    }

    /// Adds the hooks of an instruction whose prefixes start at `start`.
    fn add_hooks(
        &mut self,
        start: usize,
        index: usize,
        instruction: &Instruction,
    ) -> Result<(), Error> {
        let is_checked = self.module.role == Role::Checked;
        let is_volatile = self.has_prefix(start, index, op::VOLATILE);
        match instruction.code {
            op::RET => self.add_return(index)?,
            op::CALL | op::CALLVIRT | op::NEWOBJ | op::CALLI | op::JMP => {
                if instruction.code == op::CALL
                    && let Some(token) = instruction.token()
                {
                    let callee = self.module.members.callee(token)?;
                    if is_atomic_type(&callee.type_name) {
                        return self.add_atomic_call(start, index, &callee, instruction.offset);
                    }
                }
                if is_checked {
                    self.add_call(start, index, instruction)?;
                }
            }
            op::LDFLD | op::STFLD | op::LDSFLD | op::STSFLD if is_volatile => {
                self.add_volatile_field(start, index, instruction)?;
            }
            op::LDFLD | op::STFLD | op::LDSFLD | op::STSFLD if is_checked => {
                self.add_field(start, instruction)?;
            }
            op::LDSFLDA if is_checked => {
                let token = instruction.token().ok_or(IlError::Invalid)?;
                let field = self.module.members.field(token)?;
                self.add_thread_static(start, &field, instruction.offset)?;
                if let Some(type_name) = &field.constructed_by {
                    let acquire = self.acquire_static_field(type_name, instruction.offset)?;
                    let keep_address = Instruction::new(op::DUP, Argument::None);
                    self.edits
                        .after(index, std::iter::once(keep_address).chain(acquire));
                }
            }
            op::LDELEM_I1..=op::LDELEM_REF | op::LDELEM if is_checked => {
                self.add_element(start, instruction, None)?;
            }
            op::STELEM_I..=op::STELEM_REF | op::STELEM if is_checked => {
                let value = self.stored_type(instruction)?;
                self.add_element(start, instruction, Some(&value))?;
            }
            op::LDIND_I1..=op::LDIND_REF | op::LDOBJ if is_volatile => {
                self.add_volatile_load(start, index, instruction.offset)?;
            }
            op::STIND_REF..=op::STIND_R8 | op::STIND_I if is_volatile => {
                self.add_volatile_store(start, instruction)?;
            }
            op::STOBJ if is_volatile => {
                return Err(Error::Unsupported("a volatile write of a structure"));
            }
            op::LDIND_I1..=op::LDIND_REF | op::LDOBJ | op::INITOBJ if is_checked => {
                self.add_indirect(start, instruction, None)?;
            }
            op::STIND_REF..=op::STIND_R8 | op::STIND_I | op::STOBJ
                if is_checked && self.pointed(start, 1).is_some() =>
            {
                let value = self.stored_type(instruction)?;
                self.add_indirect(start, instruction, Some(&value))?;
            }
            _ => {}
        }

        Ok(())
    }

    fn has_prefix(&self, start: usize, index: usize, code: u16) -> bool {
        self.body
            .instructions
            .get(start..index)
            .is_some_and(|prefixes| prefixes.iter().any(|prefix| prefix.code == code))
    }

    // The blocks of instructions

    /// A local variable of this type, different from those of the other uses.
    fn temporary(&mut self, kind: &TypeSig, usage: usize) -> Result<u16, Error> {
        let known = self
            .temporaries
            .iter()
            .find(|(known, known_usage, _)| known == kind && *known_usage == usage);
        if let Some((_, _, index)) = known {
            return Ok(*index);
        }

        let index = u16::try_from(self.locals.len()).map_err(|_| IlError::TooLarge)?;
        self.locals.push(kind.clone());
        self.temporaries.push((kind.clone(), usage, index));
        Ok(index)
    }

    /// The local that keeps an address during an instruction.
    fn address_local(&mut self) -> Result<u16, Error> {
        self.temporary(&TypeSig(vec![BYREF, U1]), usize::MAX)
    }

    /// Loads the address that identifies the frame.
    fn load_frame(&mut self) -> Result<[Instruction; 2], Error> {
        let frame = self.temporary(&TypeSig::primitive(NATIVE_INT), usize::MAX)?;
        Ok([
            Instruction::new(op::LDLOCA, Argument::Short(frame)),
            Instruction::new(op::CONV_U, Argument::None),
        ])
    }

    fn call(&mut self, hook: Hook) -> Result<[Instruction; 3], Error> {
        self.module.call(hook)
    }

    /// Loads the number of a place, and the frame before it.
    fn load_site(&mut self, offset: u32, name: Option<String>) -> Result<[Instruction; 3], Error> {
        let method = if let Some(method) = self.method {
            method
        } else {
            let method = detector::lock().add_method(MethodInfo {
                name: self.target.name.clone(),
                module: self.module.path.clone(),
                token: self.target.token,
            });
            self.module.add_hooked_method(self.target.token, method);
            self.method = Some(method);
            method
        };
        let Site(site) = detector::lock().add_site(SiteInfo {
            method,
            offset,
            field: name,
        });
        let [address, convert] = self.load_frame()?;
        Ok([address, convert, load_number(site)])
    }

    /// The frame, the place, and the call of a hook that only needs them.
    fn place_hook(
        &mut self,
        hook: Hook,
        offset: u32,
        field: Option<&Field>,
    ) -> Result<impl Iterator<Item = Instruction> + use<>, Error> {
        let site = self.load_site(offset, field.map(|field| field.name.clone()))?;
        Ok(site.into_iter().chain(self.call(hook)?))
    }

    /// The end of an access: the frame, the place with the name of what is accessed, and the call.
    fn access_hook(
        &mut self,
        hook: Hook,
        offset: u32,
        name: String,
    ) -> Result<impl Iterator<Item = Instruction> + use<>, Error> {
        let site = self.load_site(offset, Some(name))?;
        Ok(site.into_iter().chain(self.call(hook)?))
    }

    /// The frame, and the call of a hook that only needs it.
    fn frame_hook(
        &mut self,
        hook: Hook,
    ) -> Result<impl Iterator<Item = Instruction> + use<>, Error> {
        let frame = self.load_frame()?;
        Ok(frame.into_iter().chain(self.call(hook)?))
    }

    fn add_entry(&mut self, hook: Hook) -> Result<(), Error> {
        let instructions = self.place_hook(hook, 0, None)?;
        self.edits.start.extend(instructions);
        Ok(())
    }

    // What belongs to a type

    /// Calls a hook with the number of the type of the method.
    fn type_hook(&mut self, hook: Hook) -> Result<Vec<Instruction>, Error> {
        let number = detector::lock().type_number(&self.target.type_name);
        let mut instructions = vec![load_number(number)];
        instructions.extend(self.place_hook(hook, 0, None)?);
        Ok(instructions)
    }

    /// The lock of a synchronized method is its object, or its type.
    fn synchronized_hook(&mut self, is_start: bool) -> Result<Vec<Instruction>, Error> {
        match (self.target.signature.has_this, is_start) {
            (true, true) => self.object_hook(Hook::EnterSynchronized, Source::Argument(0)),
            (true, false) => self.object_hook(Hook::LeaveSynchronized, Source::Argument(0)),
            (false, true) => self.type_hook(Hook::EnterStaticSynchronized),
            (false, false) => self.type_hook(Hook::LeaveStaticSynchronized),
        }
    }

    /// Puts the access to a static field after the static constructor. The address of the field is on the stack.
    fn acquire_static_field(
        &mut self,
        type_name: &str,
        offset: u32,
    ) -> Result<Vec<Instruction>, Error> {
        let number = detector::lock().type_number(type_name);
        let mut instructions = vec![load_number(number)];
        instructions.extend(self.place_hook(Hook::StaticFieldAcquire, offset, None)?);
        Ok(instructions)
    }

    // The stack of the checked code

    fn add_return(&mut self, index: usize) -> Result<(), Error> {
        // A tail call is followed by `ret`, with nothing between them: the hook is before the call
        let is_after_tail_call = index
            .checked_sub(2)
            .and_then(|prefix| self.body.instructions.get(prefix))
            .is_some_and(|prefix| prefix.code == op::TAIL);
        if let Some(model) = self.target.model {
            if is_after_tail_call {
                return Err(Error::Unsupported("a tail call in a known method"));
            }
            self.add_model_end(index, model)?;
        }
        if self.target.is_synchronized {
            if is_after_tail_call {
                return Err(Error::Unsupported("a tail call in a synchronized method"));
            }
            let instructions = self.synchronized_hook(false)?;
            self.edits.before(index, instructions);
        }
        if self.target.is_static_constructor {
            let instructions = self.type_hook(Hook::StaticConstructorRelease)?;
            self.edits.before(index, instructions);
        }
        if self.module.role == Role::Checked && !is_after_tail_call {
            let instructions = self.frame_hook(Hook::Leave)?;
            self.edits.before(index, instructions);
        }

        Ok(())
    }

    fn add_call(
        &mut self,
        start: usize,
        index: usize,
        instruction: &Instruction,
    ) -> Result<(), Error> {
        if self.has_prefix(start, index, op::TAIL) || instruction.code == op::JMP {
            let instructions = self.frame_hook(Hook::Leave)?;
            self.edits.before(start, instructions);
            return Ok(());
        }

        // The compiler recognizes some instructions only when they follow each other: the creation of a delegate, the
        // data of an array, and the call of a method whose result is awaited
        let previous = index
            .checked_sub(1)
            .and_then(|previous| self.body.instructions.get(previous));
        let is_pair = match previous.map(|previous| previous.code) {
            Some(op::LDFTN | op::LDVIRTFTN | op::LDTOKEN) => true,
            Some(op::CALL | op::CALLVIRT) => {
                instruction.code == op::CALL
                    && instruction.token().is_some_and(|token| {
                        self.module.members.callee(token).is_ok_and(|callee| {
                            callee.type_name == "System.Runtime.CompilerServices.AsyncHelpers"
                        })
                    })
            }
            _ => false,
        };
        if !is_pair {
            let instructions = self.place_hook(Hook::Visit, instruction.offset, None)?;
            self.edits.before(start, instructions);
        }

        Ok(())
    }

    // The fields

    fn add_field(&mut self, start: usize, instruction: &Instruction) -> Result<(), Error> {
        let token = instruction.token().ok_or(IlError::Invalid)?;
        let field = self.module.members.field(token)?;
        let is_static = matches!(instruction.code, op::LDSFLD | op::STSFLD);
        if is_static && let Some(type_name) = &field.constructed_by {
            let acquire = self.acquire_static_field(type_name, instruction.offset)?;
            self.edits
                .before(start, [Instruction::new(op::LDSFLDA, Argument::Int(token))]);
            self.edits.before(start, acquire);
        }
        self.add_thread_static(start, &field, instruction.offset)?;
        if field.is_ignored {
            return Ok(());
        }

        let is_write = matches!(instruction.code, op::STFLD | op::STSFLD);
        if instruction.code == op::LDFLD && !self.reads_memory(start, &field)? {
            return Ok(());
        }

        let mut instructions = Vec::new();
        let value = if is_static {
            instructions.push(Instruction::new(op::LDSFLDA, Argument::Int(token)));
            None
        } else {
            let value = if is_write {
                let value = self.temporary(&field.value, 0)?;
                instructions.push(Instruction::new(op::STLOC, Argument::Short(value)));
                Some(value)
            } else {
                None
            };
            instructions.push(Instruction::new(op::DUP, Argument::None));
            instructions.push(Instruction::new(op::LDFLDA, Argument::Int(token)));
            value
        };
        instructions.push(self.load_size(&field.value)?);
        let hook = if is_write { Hook::Write } else { Hook::Read };
        instructions.extend(self.place_hook(hook, instruction.offset, Some(&field))?);
        instructions.extend(value.map(|value| Instruction::new(op::LDLOC, Argument::Short(value))));
        self.edits.before(start, instructions);
        Ok(())
    }

    fn add_thread_static(&mut self, start: usize, field: &Field, offset: u32) -> Result<(), Error> {
        if field.is_thread_static {
            let instructions = self.place_hook(Hook::UseThreadData, offset, None)?;
            self.edits.before(start, instructions);
        }
        Ok(())
    }

    // The elements of arrays, and the accesses that only have an address

    /// The type of the value that an instruction stores, as it is on the stack.
    fn stored_type(&mut self, instruction: &Instruction) -> Result<TypeSig, Error> {
        Ok(TypeSig::primitive(match instruction.code {
            op::STOBJ | op::STELEM => {
                let token = instruction.token().ok_or(IlError::Invalid)?;
                return self.module.members.type_signature(token);
            }
            op::STIND_REF | op::STELEM_REF => OBJECT,
            // stind.i1, i2, i4, i8, r4, r8, then stelem.i1, i2, i4, i8, r4, r8
            0x52..=0x54 | 0x9c..=0x9e => I4,
            0x55 | 0x9f => I8,
            0x56 | 0xa0 => R4,
            0x57 | 0xa1 => R8,
            _ => NATIVE_INT,
        }))
    }

    /// Loads the size of what an instruction accesses.
    const fn load_accessed_size(instruction: &Instruction) -> Instruction {
        if let Some(token) = instruction.token() {
            return Instruction::new(op::SIZEOF, Argument::Int(token));
        }

        // ldind and ldelem: i1, u1, i2, u2, i4, u4, i8, i, r4, r8, ref. stind has ref first, and stelem has i first
        load_number(match instruction.code {
            0x46 | 0x47 | 0x52 | 0x90 | 0x91 | 0x9c => 1,
            0x48 | 0x49 | 0x53 | 0x92 | 0x93 | 0x9d => 2,
            0x4a | 0x4b | 0x4e | 0x54 | 0x56 | 0x94 | 0x95 | 0x98 | 0x9e | 0xa0 => 4,
            _ => 8,
        })
    }

    /// The type to use to get the address of an element.
    fn element_type(&self, instruction: &Instruction) -> Result<u32, Error> {
        if let Some(token) = instruction.token() {
            return Ok(token);
        }

        let element = match instruction.code {
            0x90 | 0x91 | 0x9c => U1,
            0x92 | 0x93 | 0x9d => I2,
            0x94 | 0x95 | 0x9e => I4,
            0x96 | 0x9f => I8,
            0x97 | 0x9b => NATIVE_INT,
            0x98 | 0xa0 => R4,
            0x99 | 0xa1 => R8,
            _ => OBJECT,
        };
        Ok(self.module.metadata.type_token(&[element])?)
    }

    /// An access to the element of an array. `value` is the type of what is stored.
    fn add_element(
        &mut self,
        start: usize,
        instruction: &Instruction,
        value: Option<&TypeSig>,
    ) -> Result<(), Error> {
        let element = self.element_type(instruction)?;
        let index = self.temporary(&TypeSig::primitive(NATIVE_INT), 0)?;
        let value = value.map(|value| self.temporary(value, 1)).transpose()?;

        let mut instructions = Vec::new();
        instructions.extend(value.map(|value| Instruction::new(op::STLOC, Argument::Short(value))));
        instructions.extend([
            Instruction::new(op::STLOC, Argument::Short(index)),
            Instruction::new(op::DUP, Argument::None),
            Instruction::new(op::LDLOC, Argument::Short(index)),
            // Without this prefix, the array must have exactly this type
            Instruction::new(op::READONLY, Argument::None),
            Instruction::new(op::LDELEMA, Argument::Int(element)),
            Self::load_accessed_size(instruction),
        ]);
        let hook = if value.is_some() {
            Hook::Write
        } else {
            Hook::Read
        };
        instructions.extend(self.access_hook(
            hook,
            instruction.offset,
            ARRAY_ELEMENT.to_owned(),
        )?);
        instructions.push(Instruction::new(op::LDLOC, Argument::Short(index)));
        instructions.extend(value.map(|value| Instruction::new(op::LDLOC, Argument::Short(value))));
        self.edits.before(start, instructions);
        Ok(())
    }

    /// An access to an address, such as a `ref` variable. `value` is the type of what is stored.
    fn add_indirect(
        &mut self,
        start: usize,
        instruction: &Instruction,
        value: Option<&TypeSig>,
    ) -> Result<(), Error> {
        let Some(name) = self.pointed(start, usize::from(value.is_some())) else {
            return Ok(());
        };
        let value = value.map(|value| self.temporary(value, 0)).transpose()?;

        let mut instructions = Vec::new();
        instructions.extend(value.map(|value| Instruction::new(op::STLOC, Argument::Short(value))));
        instructions.push(Instruction::new(op::DUP, Argument::None));
        instructions.push(Self::load_accessed_size(instruction));
        let is_write = value.is_some() || instruction.code == op::INITOBJ;
        let hook = if is_write { Hook::Write } else { Hook::Read };
        instructions.extend(self.access_hook(hook, instruction.offset, name)?);
        instructions.extend(value.map(|value| Instruction::new(op::LDLOC, Argument::Short(value))));
        self.edits.before(start, instructions);
        Ok(())
    }

    /// The name of what an address points to, or `None` when it must not be checked: the stack of the thread, a field that
    /// is ignored, or memory that .NET doesn't manage, as it can be freed and used again without any order.
    fn pointed(&mut self, index: usize, depth: usize) -> Option<String> {
        let producer = self.producer(index, depth)?;
        let instruction = self.body.instructions.get(producer)?.clone();
        let number = |first| match instruction.argument {
            Argument::Byte(number) => usize::from(number),
            Argument::Short(number) => usize::from(number),
            _ => usize::from(instruction.code.saturating_sub(first)),
        };
        let is_managed = match instruction.code {
            op::DUP => return self.pointed(producer, 0),
            op::LDELEMA => return Some(ARRAY_ELEMENT.to_owned()),
            op::LDFLDA | op::LDSFLDA => {
                let field = self.module.members.field(instruction.token()?).ok()?;
                let is_in_object = instruction.code == op::LDSFLDA
                    || field.in_value_type == Some(false)
                    || self.pointed(producer, 0).is_some();
                return (is_in_object && !field.is_ignored).then(|| field.name.clone());
            }
            op::LDARG_0..=op::LDARG_3 | op::LDARG_S | op::LDARG => {
                let number = number(op::LDARG_0);
                let number = if self.target.signature.has_this {
                    match number.checked_sub(1) {
                        Some(number) => number,
                        None => return Some(ADDRESS.to_owned()),
                    }
                } else {
                    number
                };
                self.target.signature.parameters.get(number)?.is_managed()
            }
            op::LDLOC_0..=op::LDLOC_3 | op::LDLOC_S | op::LDLOC => {
                self.locals.get(number(op::LDLOC_0))?.is_managed()
            }
            op::LDFLD | op::LDSFLD => {
                let field = self.module.members.field(instruction.token()?).ok()?;
                field.value.is_managed()
            }
            op::CALL | op::CALLVIRT => {
                let callee = self.module.members.callee(instruction.token()?).ok()?;
                callee.signature.result.is_managed()
            }
            op::LDIND_REF | op::CASTCLASS | op::LDELEM_REF => true,
            _ => false,
        };
        is_managed.then(|| ADDRESS.to_owned())
    }

    /// Whether `ldfld` reads the memory of an object, and not a structure that is on the stack.
    fn reads_memory(&mut self, start: usize, field: &Rc<Field>) -> Result<bool, Error> {
        if field.in_value_type == Some(false) {
            return Ok(true);
        }

        match self.origin(start, 0) {
            Some(Origin::Local | Origin::Shape(Shape::Value)) => Ok(false),
            Some(Origin::Shape(Shape::Address)) => Ok(true),
            Some(Origin::Shape(Shape::Unknown)) | None => {
                Err(Error::Unsupported("a field of a value of an unknown type"))
            }
        }
    }

    fn load_size(&self, value: &TypeSig) -> Result<Instruction, Error> {
        Ok(match value.size() {
            Some(size) => Instruction::new(op::LDC_I4, Argument::Int(size.cast_unsigned())),
            None => Instruction::new(
                op::SIZEOF,
                Argument::Int(self.module.metadata.type_token(&value.0)?),
            ),
        })
    }

    // The atomic operations

    fn add_volatile_field(
        &mut self,
        start: usize,
        index: usize,
        instruction: &Instruction,
    ) -> Result<(), Error> {
        let token = instruction.token().ok_or(IlError::Invalid)?;
        let is_static = matches!(instruction.code, op::LDSFLD | op::STSFLD);
        if is_static && self.module.ignores_statics() {
            return Ok(());
        }

        let field = self.module.members.field(token)?;
        if instruction.code == op::LDFLD && !self.reads_memory(start, &field)? {
            return Ok(()); // A copy of the structure, on the stack
        }

        let offset = instruction.offset;
        match instruction.code {
            op::LDFLD => {
                let address = self.address_local()?;
                let before = [
                    Instruction::new(op::DUP, Argument::None),
                    Instruction::new(op::LDFLDA, Argument::Int(token)),
                    Instruction::new(op::STLOC, Argument::Short(address)),
                ];
                self.edits.before(start, before);
                self.add_acquire(
                    index,
                    Instruction::new(op::LDLOC, Argument::Short(address)),
                    offset,
                )?;
            }
            op::STFLD => {
                let value = self.temporary(&field.value, 0)?;
                let before = [
                    Instruction::new(op::STLOC, Argument::Short(value)),
                    Instruction::new(op::DUP, Argument::None),
                    Instruction::new(op::LDFLDA, Argument::Int(token)),
                ];
                let release = self.place_hook(Hook::AtomicRelease, offset, None)?;
                self.edits.before(start, before.into_iter().chain(release));
                self.edits
                    .before(start, [Instruction::new(op::LDLOC, Argument::Short(value))]);
            }
            op::LDSFLD => {
                self.add_acquire(
                    index,
                    Instruction::new(op::LDSFLDA, Argument::Int(token)),
                    offset,
                )?;
            }
            _ => {
                let release = self.place_hook(Hook::AtomicRelease, offset, None)?;
                self.edits
                    .before(start, [Instruction::new(op::LDSFLDA, Argument::Int(token))]);
                self.edits.before(start, release);
            }
        }

        Ok(())
    }

    /// Acquires after the instruction, as the value must be read before.
    fn add_acquire(
        &mut self,
        index: usize,
        load_address: Instruction,
        offset: u32,
    ) -> Result<(), Error> {
        let acquire = self.place_hook(Hook::AtomicAcquire, offset, None)?;
        self.edits
            .after(index, std::iter::once(load_address).chain(acquire));
        Ok(())
    }

    fn add_volatile_load(&mut self, start: usize, index: usize, offset: u32) -> Result<(), Error> {
        if self.module.ignores_statics() && self.is_static_address(start, 0) {
            return Ok(());
        }

        let address = self.address_local()?;
        let before = [
            Instruction::new(op::DUP, Argument::None),
            Instruction::new(op::STLOC, Argument::Short(address)),
        ];
        self.edits.before(start, before);
        self.add_acquire(
            index,
            Instruction::new(op::LDLOC, Argument::Short(address)),
            offset,
        )
    }

    fn add_volatile_store(&mut self, start: usize, instruction: &Instruction) -> Result<(), Error> {
        if self.module.ignores_statics() && self.is_static_address(start, 1) {
            return Ok(());
        }

        let value = self.stored_type(instruction)?;
        let value = self.temporary(&value, 0)?;
        let release = self.place_hook(Hook::AtomicRelease, instruction.offset, None)?;
        let before = [
            Instruction::new(op::STLOC, Argument::Short(value)),
            Instruction::new(op::DUP, Argument::None),
        ];
        self.edits.before(start, before.into_iter().chain(release));
        self.edits
            .before(start, [Instruction::new(op::LDLOC, Argument::Short(value))]);
        Ok(())
    }

    /// A call to `Interlocked` or `Volatile`, whose first argument is the address.
    fn add_atomic_call(
        &mut self,
        start: usize,
        index: usize,
        callee: &Callee,
        offset: u32,
    ) -> Result<(), Error> {
        let Some((first, values)) = callee.signature.parameters.split_first() else {
            return Ok(()); // A memory barrier
        };
        if !first.is_reference()
            || (self.module.ignores_statics() && self.is_static_address(start, values.len()))
        {
            return Ok(());
        }

        let address = self.address_local()?;
        let mut stores = Vec::new();
        let mut loads = Vec::new();
        for (usage, value) in values.iter().enumerate() {
            let local = Argument::Short(self.temporary(value, usage)?);
            stores.insert(0, Instruction::new(op::STLOC, local.clone()));
            loads.push(Instruction::new(op::LDLOC, local));
        }
        self.edits.before(start, stores);
        let keep_address = [
            Instruction::new(op::DUP, Argument::None),
            Instruction::new(op::STLOC, Argument::Short(address)),
        ];
        self.edits.before(start, keep_address);
        let load_address = Instruction::new(op::LDLOC, Argument::Short(address));
        if callee.name != "Read" {
            let release = self.place_hook(Hook::AtomicRelease, offset, None)?;
            self.edits
                .before(start, std::iter::once(load_address.clone()).chain(release));
        }
        self.edits.before(start, loads);
        if callee.name != "Write" {
            self.add_acquire(index, load_address, offset)?;
        }

        Ok(())
    }

    // The known methods of .NET

    fn load_source(&self, source: Source) -> Result<Vec<Instruction>, Error> {
        Ok(match source {
            Source::Argument(index) => {
                vec![Instruction::new(op::LDARG_S, Argument::Byte(index))]
            }
            Source::StartHelper => vec![
                Instruction::new(op::LDARG_0, Argument::None),
                Instruction::new(op::LDFLD, Argument::Int(self.module.start_helper_field()?)),
            ],
            Source::Result => vec![Instruction::new(op::DUP, Argument::None)],
            Source::CurrentThread => vec![Instruction::new(
                op::CALL,
                Argument::Int(self.module.current_thread_method()?),
            )],
        })
    }

    /// Calls a hook with an object.
    fn object_hook(&mut self, hook: Hook, source: Source) -> Result<Vec<Instruction>, Error> {
        let mut instructions = self.load_source(source)?;
        instructions.extend(self.place_hook(hook, 0, None)?);
        Ok(instructions)
    }

    /// Calls a hook with an object and a condition, just before the end of the method.
    fn conditional_hook(
        &mut self,
        hook: Hook,
        source: Source,
        condition: Condition,
    ) -> Result<Vec<Instruction>, Error> {
        let mut instructions = Vec::new();
        let load_condition = match condition {
            Condition::Always => vec![load_number(1)],
            Condition::Argument(index) => vec![
                Instruction::new(op::LDARG_S, Argument::Byte(index)),
                Instruction::new(op::LDIND_U1, Argument::None),
            ],
            Condition::Result => {
                let result = self.temporary(&TypeSig::primitive(I4), usize::MAX)?;
                instructions.push(Instruction::new(op::DUP, Argument::None));
                instructions.push(Instruction::new(op::STLOC, Argument::Short(result)));
                vec![Instruction::new(op::LDLOC, Argument::Short(result))]
            }
        };
        instructions.extend(self.load_source(source)?);
        instructions.extend(load_condition);
        instructions.extend(self.place_hook(hook, 0, None)?);
        Ok(instructions)
    }

    fn add_model_start(&mut self, model: Model) -> Result<(), Error> {
        let instructions = match model {
            Model::Acquire(..) | Model::Join(..) | Model::TakeContent(_) | Model::Service => {
                Vec::new()
            }
            Model::UseThreadData => self.place_hook(Hook::UseThreadData, 0, None)?.collect(),
            Model::Release(source) | Model::Wait(source) => {
                self.object_hook(Hook::LockRelease, source)?
            }
            Model::Give(source) | Model::GiveToService(source) => {
                self.object_hook(Hook::HandoffRelease, source)?
            }
            Model::GiveContent(source) => self.object_hook(Hook::ContentRelease, source)?,
            Model::Run(source) | Model::RunThread(source) => {
                if self.module.isolates_services() {
                    self.object_hook(Hook::StartWork, source)?
                } else {
                    let mut instructions = self.load_source(source)?;
                    instructions.push(load_number(1));
                    instructions.extend(self.place_hook(Hook::HandoffAcquire, 0, None)?);
                    instructions
                }
            }
        };
        self.edits.start.extend(instructions);
        if model.is_service() && self.module.isolates_services() {
            let instructions = self.frame_hook(Hook::EnterService)?;
            self.edits.start.extend(instructions);
        }

        Ok(())
    }

    fn add_model_end(&mut self, index: usize, model: Model) -> Result<(), Error> {
        let is_isolated = self.module.isolates_services();
        if model.is_service() && is_isolated {
            let instructions = self.frame_hook(Hook::LeaveService)?;
            self.edits.before(index, instructions);
        }
        let instructions = match model {
            Model::Acquire(source, condition) => {
                self.conditional_hook(Hook::LockAcquire, source, condition)?
            }
            Model::Wait(source) => {
                self.conditional_hook(Hook::LockAcquire, source, Condition::Always)?
            }
            Model::Join(source, condition) => {
                self.conditional_hook(Hook::HandoffAcquire, source, condition)?
            }
            Model::TakeContent(source) => self.object_hook(Hook::ContentAcquire, source)?,
            Model::RunThread(_) => self.object_hook(Hook::HandoffRelease, Source::CurrentThread)?,
            Model::Release(_)
            | Model::Give(_)
            | Model::GiveToService(_)
            | Model::GiveContent(_)
            | Model::Run(_)
            | Model::UseThreadData
            | Model::Service => Vec::new(),
        };
        self.edits.before(index, instructions);
        if matches!(model, Model::Run(_) | Model::RunThread(_)) && is_isolated {
            let instructions = self.frame_hook(Hook::EndWork)?;
            self.edits.before(index, instructions);
        }

        Ok(())
    }

    // Where the values come from

    /// The instruction that gave a value, where `depth` is the number of values above it. `None` when several
    /// instructions can give it.
    fn producer(&mut self, mut index: usize, mut depth: usize) -> Option<usize> {
        loop {
            if *self.entry_points.get(index)? {
                return None;
            }

            index = index.checked_sub(1)?;
            let code = self.body.instructions.get(index)?.code;
            let opcode = Opcode::find(code)?;
            if !opcode.continues && !matches!(code, 0x39..=0x45) {
                return None; // The next instruction doesn't follow this one
            }

            let (pops, pushes) = self.stack_effect(index, opcode)?;
            if depth < pushes {
                return Some(index);
            }
            depth = depth.checked_sub(pushes)?.checked_add(pops)?;
        }
    }

    /// The number of values that an instruction takes and gives.
    fn stack_effect(&mut self, index: usize, opcode: Opcode) -> Option<(usize, usize)> {
        if opcode.pops != VARIABLE && opcode.pushes != VARIABLE {
            return Some((opcode.pops, opcode.pushes));
        }

        let instruction = self.body.instructions.get(index)?;
        let (code, token) = (instruction.code, instruction.token()?);
        if code == op::CALLI {
            let signature = self.module.metadata.standalone_signature(token).ok()?;
            let signature = MethodSig::read(&signature).ok()?;
            return Some((
                signature.argument_count().saturating_add(1),
                usize::from(signature.returns_value()),
            ));
        }

        let callee = self.module.members.callee(token).ok()?;
        Some(if code == op::NEWOBJ {
            (callee.signature.parameters.len(), 1)
        } else {
            (
                callee.signature.argument_count(),
                usize::from(callee.signature.returns_value()),
            )
        })
    }

    fn is_static_address(&mut self, index: usize, depth: usize) -> bool {
        self.producer(index, depth)
            .and_then(|producer| self.body.instructions.get(producer))
            .is_some_and(|producer| producer.code == op::LDSFLDA)
    }

    /// What the value is, where `depth` is the number of values above it.
    fn origin(&mut self, index: usize, depth: usize) -> Option<Origin> {
        let producer = self.producer(index, depth)?;
        let instruction = self.body.instructions.get(producer)?.clone();
        let number = |first| match instruction.argument {
            Argument::Byte(number) => usize::from(number),
            Argument::Short(number) => usize::from(number),
            _ => usize::from(instruction.code.saturating_sub(first)),
        };
        let shape = match instruction.code {
            op::DUP => return self.origin(producer, 0),
            op::LDLOCA | op::LDLOCA_S | op::LDARGA | op::LDARGA_S => return Some(Origin::Local),
            op::LDARG_0..=op::LDARG_3 | op::LDARG_S | op::LDARG => {
                self.argument_shape(number(op::LDARG_0))?
            }
            op::LDLOC_0..=op::LDLOC_3 | op::LDLOC_S | op::LDLOC => {
                self.locals.get(number(op::LDLOC_0))?.shape()
            }
            op::LDFLDA
            | op::LDSFLDA
            | op::LDELEMA
            | op::UNBOX
            | op::CONV_I
            | op::CONV_U
            | op::ADD
            | op::LDIND_I
            | op::LDIND_REF
            | op::CASTCLASS
            | op::LDELEM_REF => Shape::Address,
            op::LDFLD | op::LDSFLD => {
                let field = self.module.members.field(instruction.token()?).ok()?;
                field.value.shape()
            }
            op::LDELEM | op::LDOBJ | op::UNBOX_ANY => self
                .module
                .members
                .type_signature(instruction.token()?)
                .ok()?
                .shape(),
            op::CALL | op::CALLVIRT => {
                let callee = self.module.members.callee(instruction.token()?).ok()?;
                callee.signature.result.shape()
            }
            _ => return None,
        };
        Some(Origin::Shape(shape))
    }

    fn argument_shape(&self, index: usize) -> Option<Shape> {
        let index = if self.target.signature.has_this {
            match index.checked_sub(1) {
                Some(index) => index,
                None => return Some(Shape::Address), // `this` is a reference, even in a structure
            }
        } else {
            index
        };
        Some(self.target.signature.parameters.get(index)?.shape())
    }
}

const fn load_number(value: u32) -> Instruction {
    Instruction::new(op::LDC_I4, Argument::Int(value))
}
