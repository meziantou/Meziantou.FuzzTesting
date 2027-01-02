//! Adds the hooks to one method.

use std::collections::{HashMap, HashSet};
use std::rc::Rc;

use super::collections::{self, Owner, Usage};
use super::members::{Callee, Field, FieldUse, Owners, ValueKind};
use super::runtime::{
    self, ASYNC_HELPERS, Condition, INTERLOCKED, Model, Share, Source, Waits, is_atomic_type,
    is_lock_type, is_read_only_structure,
};
use super::{Error, ModuleRewriter};
use crate::core::delays::Place;
use crate::core::history::AccessKind;
use crate::core::stacks::Site;
use crate::detector::{self, CollectionSite, MethodInfo, SiteInfo};
use crate::hooks::{Hook, collection_usage};
use crate::il::body::{Argument, Body, Edits, Instruction, Output};
use crate::il::opcodes::{self as op, Opcode, VARIABLE};
use crate::il::reader::IlError;
use crate::il::signature::{
    BYREF, I2, I4, I8, MethodSig, NATIVE_INT, OBJECT, R4, R8, Shape, TypeSig, U1, VOID, read_field,
    read_locals, write_locals,
};

/// The hooks need at most this number of values on the stack, above those of the method.
const EXTRA_STACK: u16 = 8;

/// What the reports call an access that is not to a field.
const ARRAY_ELEMENT: &str = "an element of an array";
const ADDRESS: &str = "a reference to a variable";

/// What a method has to do with the static constructor of its type.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(super) enum StaticConstructor {
    Unrelated,
    /// The method is the constructor: its end is before the uses of the type
    Itself,
    /// The constructor ends before the method starts
    Before,
}

/// The method to rewrite.
pub(super) struct Target {
    pub(super) token: u32,
    /// The type that contains the method
    pub(super) parent: u32,
    pub(super) name: String,
    pub(super) type_name: String,
    /// Whether the accesses to the memory are checked
    pub(super) is_checked: bool,
    /// Whether the static constructors are followed
    pub(super) follows_types: bool,
    pub(super) static_constructor: StaticConstructor,
    /// The runtime takes a lock around the method
    pub(super) is_synchronized: bool,
    pub(super) signature: MethodSig,
    pub(super) model: Option<Model>,
    /// What the method does with a collection of .NET
    pub(super) collection: Option<(Usage, Owner)>,
}

/// An access to check.
struct Access {
    /// The instruction that makes it
    index: usize,
    offset: u32,
    /// The name in the reports
    name: String,
    /// The type of the value. `void` for an instruction that erases what is there
    value: TypeSig,
    /// The type of what such an instruction erases
    erased: Option<TypeSig>,
    load_size: Instruction,
    /// Loads the address, when the value to store is not on the stack
    load_address: Vec<Instruction>,
    /// The value is stored where a structure that only exists on the stack can't be
    is_in_heap: bool,
    /// Loads what `load_address` removed from the stack
    restore: Option<Instruction>,
    is_write: bool,
}

/// What an instruction takes its value from.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
enum Origin {
    /// The stack of the thread: nobody else uses it
    Local,
    /// The result of `newobj`: a new object, or a structure that is on the stack
    Created,
    Shape(Shape),
}

impl Origin {
    /// What a value is when it comes from one of two branches.
    fn join(self, other: Self) -> Option<Self> {
        const ADDRESS: Origin = Origin::Shape(Shape::Address);
        const VALUE: Origin = Origin::Shape(Shape::Value);
        match (self, other) {
            (first, second) if first == second => Some(first),
            // It can be in an object
            (Self::Local, ADDRESS) | (ADDRESS, Self::Local) => Some(ADDRESS),
            (Self::Created, VALUE) | (VALUE, Self::Created) => Some(VALUE),
            _ => None,
        }
    }
}

/// The names of the fields contain the name of their type.
fn is_owner_field(name: &str) -> bool {
    name.rsplit('.').next().is_some_and(collections::is_owner)
}

pub(super) struct MethodRewriter<'a> {
    module: &'a mut ModuleRewriter,
    target: &'a Target,
    body: Body,
    entry_points: Vec<bool>,
    /// The instructions that jump to each instruction, once they are needed
    jumps: Option<HashMap<usize, Vec<usize>>>,
    locals: Vec<TypeSig>,
    /// The locals added for the hooks: their type, the use that they have, and their index
    temporaries: Vec<(TypeSig, usize, u16)>,
    /// The index of the method in the detector, once it has a hook
    method: Option<u32>,
    edits: Edits,
    /// What the next place has to do with a collection
    next_site: CollectionSite,
    /// Whether the method calls one that takes a lock, once this is known
    takes_locks: Option<bool>,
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
            jumps: None,
            module,
            target,
            body,
            locals,
            temporaries: Vec::new(),
            method: None,
            edits: Edits::default(),
            next_site: CollectionSite::None,
            takes_locks: None,
        })
    }

    /// Adds the hooks. Returns the new body, or `None` if the method doesn't need any.
    pub(super) fn rewrite(mut self) -> Result<Option<Output>, Error> {
        if self.target.is_checked {
            self.add_entry(Hook::Enter)?;
        }
        if self.target.static_constructor == StaticConstructor::Before {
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
        if let Some((usage, owner)) = self.target.collection {
            self.add_collection(usage, owner)?;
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
                _ => {
                    let waits = self.waits(start, index, &instruction);
                    if waits.before && !self.is_awaited(Some(index)) {
                        let instructions = self.wait_hook(instruction.offset, false)?;
                        self.edits.before(start, instructions);
                    }
                    self.add_hooks(start, index, &instruction)?;
                    if waits.after && !self.is_awaited(index.checked_add(1)) {
                        let instructions = self.wait_hook(instruction.offset, true)?;
                        self.edits.after(index, instructions);
                    }
                }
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
        let is_checked = self.target.is_checked;
        let is_volatile = self.has_prefix(start, index, op::VOLATILE)
            || (instruction.code == op::LDFLD && self.target.model == Some(Model::AcquireReads));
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
                } else if instruction.code == op::NEWOBJ && self.module.follows_references {
                    self.ignore_collection(index, instruction)?;
                }
            }
            op::LDFLD | op::STFLD | op::LDSFLD | op::STSFLD if is_volatile => {
                self.add_volatile_field(start, index, instruction)?;
            }
            op::LDFLD | op::STFLD | op::LDSFLD | op::STSFLD if is_checked => {
                self.add_field(start, index, instruction)?;
            }
            op::LDFLD if self.module.follows_references => {
                let token = instruction.token().ok_or(IlError::Invalid)?;
                let field = self.module.members.field(token)?;
                self.follow_field(start, index, token, &field)?;
            }
            op::LDELEM_REF | op::LDELEM if self.module.follows_references => {
                self.follow_element(start, index, instruction)?;
            }
            op::LDSFLD if self.target.follows_types => {
                let token = instruction.token().ok_or(IlError::Invalid)?;
                let field = self.module.members.field(token)?;
                if let Some(type_name) = &field.constructed_by {
                    let acquire = self.acquire_static_field(type_name, instruction.offset)?;
                    self.edits
                        .before(start, [Instruction::new(op::LDSFLDA, Argument::Int(token))]);
                    self.edits.before(start, acquire);
                }
            }
            op::LDSFLDA if self.target.follows_types => {
                let token = instruction.token().ok_or(IlError::Invalid)?;
                let field = self.module.members.field(token)?;
                if is_checked {
                    self.add_thread_static(start, &field, instruction.offset)?;
                }
                if let Some(type_name) = &field.constructed_by {
                    let acquire = self.acquire_static_field(type_name, instruction.offset)?;
                    let keep_address = Instruction::new(op::DUP, Argument::None);
                    self.edits
                        .after(index, std::iter::once(keep_address).chain(acquire));
                }
            }
            op::LDELEM_I1..=op::LDELEM_REF | op::LDELEM if is_checked => {
                self.add_element(start, index, instruction, false)?;
            }
            op::STELEM_I..=op::STELEM_REF | op::STELEM if is_checked => {
                self.add_element(start, index, instruction, true)?;
            }
            op::LDIND_I1..=op::LDIND_REF | op::LDOBJ if is_volatile => {
                self.add_volatile_load(start, index, instruction)?;
            }
            op::STIND_REF..=op::STIND_R8 | op::STIND_I if is_volatile => {
                self.add_volatile_store(start, instruction)?;
            }
            op::STOBJ if is_volatile => {
                return Err(Error::Unsupported("a volatile write of a structure"));
            }
            op::LDIND_I1..=op::LDIND_REF | op::LDOBJ | op::INITOBJ if is_checked => {
                self.add_indirect(start, index, instruction, instruction.code == op::INITOBJ)?;
            }
            op::LDIND_REF | op::LDOBJ if self.module.follows_references => {
                self.follow_indirect(start, index, instruction)?;
            }
            op::STIND_REF..=op::STIND_R8 | op::STIND_I | op::STOBJ
                if is_checked && self.pointed(start, 1).is_some() =>
            {
                self.add_indirect(start, index, instruction, true)?;
            }
            _ => {}
        }

        Ok(())
    }

    /// Where the thread waits around an instruction, to change what the other threads see.
    fn waits(&mut self, start: usize, index: usize, instruction: &Instruction) -> Waits {
        if !self.module.waits || !self.target.is_checked {
            return Waits::default();
        }

        match instruction.code {
            op::CALL | op::CALLVIRT if !self.has_prefix(start, index, op::TAIL) => instruction
                .token()
                .and_then(|token| self.module.members.callee(token).ok())
                .map_or_else(Waits::default, |callee| {
                    runtime::waits(&callee.type_name, &callee.name)
                }),
            _ if self.has_prefix(start, index, op::VOLATILE) => Waits::AROUND,
            _ => Waits::default(),
        }
    }

    /// Whether an instruction awaits the result of the previous one. The compiler recognizes them only together.
    fn is_awaited(&mut self, index: Option<usize>) -> bool {
        index
            .and_then(|index| self.body.instructions.get(index))
            .filter(|instruction| instruction.code == op::CALL)
            .and_then(Instruction::token)
            .is_some_and(|token| {
                self.module
                    .members
                    .callee(token)
                    .is_ok_and(|callee| callee.type_name == ASYNC_HELPERS)
            })
    }

    /// Waits for a random time, before or after an instruction.
    fn wait_hook(
        &mut self,
        offset: u32,
        is_after: bool,
    ) -> Result<impl Iterator<Item = Instruction> + use<>, Error> {
        // Two places for each instruction
        let offset = offset.wrapping_mul(2).wrapping_add(u32::from(is_after));
        let Place(place) = detector::place(&self.module.path, self.target.token, offset);
        let place = Instruction::new(op::LDC_I8, Argument::Long(place));
        let [address, convert] = self.load_frame()?;
        Ok([address, convert, place]
            .into_iter()
            .chain(self.call(Hook::Delay)?))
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
    fn load_site(
        &mut self,
        offset: u32,
        name: Option<String>,
        kind: ValueKind,
    ) -> Result<[Instruction; 3], Error> {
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
            can_be_reference: matches!(kind, ValueKind::Reference | ValueKind::Generic),
            collection: std::mem::take(&mut self.next_site),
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
        let site = self.load_site(
            offset,
            field.map(|field| field.name.clone()),
            ValueKind::Other,
        )?;
        Ok(site.into_iter().chain(self.call(hook)?))
    }

    /// The end of an access: the frame, the place with the name of what is accessed, and the call.
    fn access_hook(
        &mut self,
        hook: Hook,
        offset: u32,
        name: String,
        kind: ValueKind,
    ) -> Result<impl Iterator<Item = Instruction> + use<>, Error> {
        let site = self.load_site(offset, Some(name), kind)?;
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

    /// After a library that is not checked created a collection for itself. It can keep one for each thread, which the work
    /// items of this thread then use without any order.
    fn ignore_collection(&mut self, index: usize, instruction: &Instruction) -> Result<(), Error> {
        let token = instruction.token().ok_or(IlError::Invalid)?;
        let callee = self.module.members.callee(token)?;
        if collections::is_collection(&callee.type_name) {
            let hook = self.call(Hook::IgnoreCollection)?;
            self.edits.after(
                index,
                std::iter::once(Instruction::new(op::DUP, Argument::None)).chain(hook),
            );
        }
        Ok(())
    }

    /// Tells how the method uses its collection, when it starts.
    fn add_collection(&mut self, usage: Usage, owner: Owner) -> Result<(), Error> {
        let mut instructions = vec![Instruction::new(op::LDARG_0, Argument::None)];
        if owner == Owner::Member {
            // The instruction of the method already has the right token for a generic type
            let Some(member) = self.find_owner() else {
                return Ok(());
            };
            instructions.push(member);
        }
        instructions.push(load_number(collection_usage(match usage {
            Usage::Create => None,
            Usage::Read => Some(AccessKind::Read),
            Usage::Write => Some(AccessKind::Write),
        })));
        self.next_site = CollectionSite::Member;
        instructions.extend(self.place_hook(Hook::UseCollection, 0, None)?);
        self.edits.start.extend(instructions);
        Ok(())
    }

    /// The first instruction that gets the collection from a view.
    fn find_owner(&mut self) -> Option<Instruction> {
        let members = &mut self.module.members;
        self.body
            .instructions
            .iter()
            .find(|instruction| {
                let Some(token) = instruction.token() else {
                    return false;
                };
                match instruction.code {
                    op::LDFLD => members
                        .field(token)
                        .is_ok_and(|field| is_owner_field(&field.name)),
                    op::CALL => members
                        .callee(token)
                        .is_ok_and(|callee| collections::is_owner(&callee.name)),
                    _ => false,
                }
            })
            .cloned()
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
        if self.target.static_constructor == StaticConstructor::Itself {
            let instructions = self.type_hook(Hook::StaticConstructorRelease)?;
            self.edits.before(index, instructions);
        }
        if self.target.is_checked && !is_after_tail_call {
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

        self.add_member_use(start, index, instruction)?;

        // The compiler recognizes some instructions only when they follow each other: the creation of a delegate, the
        // data of an array, and the call of a method whose result is awaited
        let previous = index
            .checked_sub(1)
            .and_then(|previous| self.body.instructions.get(previous));
        let is_pair = match previous.map(|previous| previous.code) {
            Some(op::LDFTN | op::LDVIRTFTN | op::LDTOKEN) => true,
            Some(op::CALL | op::CALLVIRT) => {
                instruction.code == op::CALL && self.is_awaited(Some(index))
            }
            _ => false,
        };
        if !is_pair {
            let is_user = instruction.token().is_some_and(|token| {
                self.module
                    .members
                    .callee(token)
                    .is_ok_and(|callee| collections::is_used_through(&callee.type_name))
            });
            if is_user {
                self.next_site = CollectionSite::Caller;
            }
            let instructions = self.place_hook(Hook::Visit, instruction.offset, None)?;
            self.edits.before(start, instructions);
        }

        Ok(())
    }

    /// A call of a method of a structure of .NET, which reads the structure in code that is not checked.
    fn add_member_use(
        &mut self,
        start: usize,
        index: usize,
        instruction: &Instruction,
    ) -> Result<(), Error> {
        let Some(token) = instruction.token() else {
            return Ok(());
        };
        if !matches!(instruction.code, op::CALL | op::CALLVIRT) {
            return Ok(());
        }

        let callee = self.module.members.callee(token)?;
        if !callee.signature.has_this {
            return Ok(());
        }

        // The methods of `object` are called with the type of the structure in a prefix
        let constrained = self
            .body
            .instructions
            .get(start..index)
            .and_then(|prefixes| {
                prefixes
                    .iter()
                    .find(|prefix| prefix.code == op::CONSTRAINED)
            })
            .and_then(Instruction::token);
        let is_read_only = match constrained {
            Some(token) => is_read_only_structure(&self.module.members.type_name(token)?),
            None => is_read_only_structure(&callee.type_name),
        };
        let parameters = &callee.signature.parameters;
        if !is_read_only {
            return Ok(());
        }

        let Some(name) = self.pointed(start, parameters.len()) else {
            return Ok(());
        };

        // The arguments are above the address. They are computed first, as one of them can take a lock.
        let mut arguments = Vec::new();
        for (position, parameter) in parameters.iter().enumerate() {
            arguments.push(self.temporary(parameter, position.saturating_add(2))?);
        }
        let save = arguments
            .iter()
            .rev()
            .map(|local| Instruction::new(op::STLOC, Argument::Short(*local)));
        self.edits.before(start, save);
        self.add_access(
            start,
            Access {
                index,
                offset: instruction.offset,
                name,
                value: TypeSig::primitive(VOID),
                load_size: Instruction::new(
                    op::SIZEOF,
                    Argument::Int(constrained.unwrap_or(callee.parent)),
                ),
                load_address: vec![Instruction::new(op::DUP, Argument::None)],
                erased: None,
                is_in_heap: false,
                restore: None,
                is_write: callee.name == ".ctor",
            },
        )?;
        let load = arguments
            .iter()
            .map(|local| Instruction::new(op::LDLOC, Argument::Short(*local)));
        self.edits.before(start, load);
        Ok(())
    }

    // The fields

    fn add_field(
        &mut self,
        start: usize,
        index: usize,
        instruction: &Instruction,
    ) -> Result<(), Error> {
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
        if field.is_ignored() {
            if matches!(instruction.code, op::LDFLD | op::LDSFLD)
                && field.value.is_object()
                && self.takes_locks()
            {
                // Most locks are in read-only fields, whose reads are not checked
                let name = Some(field.name.clone());
                let site = self.load_site(instruction.offset, name, ValueKind::Other)?;
                let call = self.call(Hook::NameObject)?;
                let keep_object = Instruction::new(op::DUP, Argument::None);
                self.edits
                    .after(index, std::iter::once(keep_object).chain(site).chain(call));
            }
            if instruction.code == op::LDFLD {
                self.follow_field(start, index, token, &field)?;
            }
            return Ok(());
        }

        let is_write = matches!(instruction.code, op::STFLD | op::STSFLD);
        if instruction.code == op::LDFLD && !self.reads_memory(start, &field)? {
            return Ok(());
        }

        let load_address = if is_static {
            vec![Instruction::new(op::LDSFLDA, Argument::Int(token))]
        } else {
            vec![
                Instruction::new(op::DUP, Argument::None),
                Instruction::new(op::LDFLDA, Argument::Int(token)),
            ]
        };
        self.add_access(
            start,
            Access {
                index,
                offset: instruction.offset,
                name: field.name.clone(),
                value: field.value.clone(),
                load_size: self.load_size(&field.value)?,
                load_address,
                erased: None,
                is_in_heap: is_static || field.is_in_heap,
                restore: None,
                is_write,
            },
        )
    }

    /// Follows the references in a field of an object, without checking the access: what is found in a published object is
    /// visible too.
    fn follow_field(
        &mut self,
        start: usize,
        index: usize,
        token: u32,
        field: &Rc<Field>,
    ) -> Result<(), Error> {
        let owners = self.owners();
        let kind = self
            .module
            .members
            .value_kind(&field.value, owners, field.is_in_heap);
        if kind == ValueKind::Other
            || field.usage == FieldUse::ThreadStatic
            // The structures of an async method are its awaiters
            || (field.usage == FieldUse::Generated && kind != ValueKind::Reference)
            || !self.reads_memory(start, field).unwrap_or(false)
        {
            return Ok(());
        }

        let address = self.address_local()?;
        self.edits.before(
            start,
            [
                Instruction::new(op::DUP, Argument::None),
                Instruction::new(op::LDFLDA, Argument::Int(token)),
                Instruction::new(op::STLOC, Argument::Short(address)),
            ],
        );
        self.add_obtained(
            index,
            Instruction::new(op::LDLOC, Argument::Short(address)),
            &field.value,
            kind,
        )
    }

    /// The same for an element of an array.
    fn follow_element(
        &mut self,
        start: usize,
        index: usize,
        instruction: &Instruction,
    ) -> Result<(), Error> {
        let value = self.accessed_type(instruction, false)?;
        let owners = self.owners();
        let kind = self.module.members.value_kind(&value, owners, true);
        if kind == ValueKind::Other {
            return Ok(());
        }

        let element = self.element_type(instruction)?;
        let position = self.temporary(&TypeSig::primitive(NATIVE_INT), 0)?;
        let address = self.address_local()?;
        let mut instructions = load_element_address(position, element);
        instructions.push(Instruction::new(op::STLOC, Argument::Short(address)));
        instructions.push(Instruction::new(op::LDLOC, Argument::Short(position)));
        self.edits.before(start, instructions);
        self.add_obtained(
            index,
            Instruction::new(op::LDLOC, Argument::Short(address)),
            &value,
            kind,
        )
    }

    /// The same for what an address points to.
    fn follow_indirect(
        &mut self,
        start: usize,
        index: usize,
        instruction: &Instruction,
    ) -> Result<(), Error> {
        let value = self.accessed_type(instruction, false)?;
        let owners = self.owners();
        let is_in_heap = self.points_to_heap(start, 0);
        let kind = self.module.members.value_kind(&value, owners, is_in_heap);
        if kind == ValueKind::Other {
            return Ok(());
        }

        let address = self.address_local()?;
        self.edits.before(
            start,
            [
                Instruction::new(op::DUP, Argument::None),
                Instruction::new(op::STLOC, Argument::Short(address)),
            ],
        );
        self.add_obtained(
            index,
            Instruction::new(op::LDLOC, Argument::Short(address)),
            &value,
            kind,
        )
    }

    const fn owners(&self) -> Owners {
        Owners {
            method: self.target.token,
            parent: self.target.parent,
        }
    }

    fn add_access(&mut self, start: usize, access: Access) -> Result<(), Error> {
        let owners = self.owners();
        let kind = self.module.members.value_kind(
            access.erased.as_ref().unwrap_or(&access.value),
            owners,
            access.is_in_heap,
        );
        if kind != ValueKind::Other && !access.is_write {
            return self.add_reference_read(start, kind, access);
        }

        let hook = match (access.is_write, kind) {
            (false, _) => Hook::Read,
            (true, ValueKind::Other) => Hook::Write,
            (true, _) => Hook::WriteReference,
        };
        let mut instructions = Vec::new();
        let last_argument = if kind == ValueKind::Other {
            access.load_size
        } else {
            let value = access.erased.as_ref().unwrap_or(&access.value);
            let (observe, object) = self.observe(kind, value, true)?;
            if access.erased.is_some() {
                instructions.extend(self.load_empty(value)?);
            }
            instructions.extend(observe);
            if access.erased.is_some() {
                instructions.push(Instruction::new(op::POP, Argument::None));
            }
            Instruction::new(op::LDLOC, Argument::Short(object))
        };
        // The value to store is above what gives the address
        let value = if access.is_write && !access.value.is(VOID) {
            Some(self.temporary(&access.value, 1)?)
        } else {
            None
        };
        instructions.extend(value.map(|value| Instruction::new(op::STLOC, Argument::Short(value))));
        instructions.extend(access.load_address);
        instructions.push(last_argument);
        instructions.extend(self.access_hook(hook, access.offset, access.name, kind)?);
        instructions.extend(access.restore);
        instructions.extend(value.map(|value| Instruction::new(op::LDLOC, Argument::Short(value))));
        self.edits.before(start, instructions);
        Ok(())
    }

    /// Loads the value of a variable that was erased.
    fn load_empty(&mut self, value: &TypeSig) -> Result<[Instruction; 3], Error> {
        let token = self.module.metadata.type_token(&value.0)?;
        let empty = self.temporary(value, 3)?;
        Ok([
            Instruction::new(op::LDLOCA, Argument::Short(empty)),
            Instruction::new(op::INITOBJ, Argument::Int(token)),
            Instruction::new(op::LDLOC, Argument::Short(empty)),
        ])
    }

    /// Whether the method calls one that takes a lock.
    fn takes_locks(&mut self) -> bool {
        if let Some(takes_locks) = self.takes_locks {
            return takes_locks;
        }

        let members = &mut self.module.members;
        let takes_locks = self.body.instructions.iter().any(|instruction| {
            matches!(instruction.code, op::CALL | op::CALLVIRT)
                && instruction
                    .token()
                    .and_then(|token| members.callee(token).ok())
                    .is_some_and(|callee| is_lock_type(&callee.type_name))
        });
        self.takes_locks = Some(takes_locks);
        takes_locks
    }

    /// The read of a reference, or of what can be one. It is recorded after the instruction, as the hook needs the object
    /// that was really read.
    fn add_reference_read(
        &mut self,
        start: usize,
        kind: ValueKind,
        access: Access,
    ) -> Result<(), Error> {
        let address = self.address_local()?;
        self.edits.before(start, access.load_address);
        self.edits.before(
            start,
            [Instruction::new(op::STLOC, Argument::Short(address))],
        );
        self.edits.before(start, access.restore);

        let (observe, object) = self.observe(kind, &access.value, false)?;
        self.edits.after(access.index, observe);
        self.edits.after(
            access.index,
            [
                Instruction::new(op::LDLOC, Argument::Short(address)),
                Instruction::new(op::LDLOC, Argument::Short(object)),
            ],
        );
        let hook = self.access_hook(Hook::ReadReference, access.offset, access.name, kind)?;
        self.edits.after(access.index, hook);
        Ok(())
    }

    /// Keeps the object that is on the stack in a local variable, whose index is returned. For the other values, a hook
    /// looks where the references are.
    fn observe(
        &mut self,
        kind: ValueKind,
        value: &TypeSig,
        is_write: bool,
    ) -> Result<(Vec<Instruction>, u16), Error> {
        let object = self.temporary(&TypeSig::primitive(OBJECT), 2)?;
        let keep_object = [
            Instruction::new(op::DUP, Argument::None),
            Instruction::new(op::STLOC, Argument::Short(object)),
        ];
        if kind == ValueKind::Reference {
            return Ok((keep_object.to_vec(), object));
        }

        let token = self.module.metadata.type_token(&value.0)?;
        let copy = self.temporary(value, 3)?;
        // What tells the type of the value
        let described = self.temporary(&TypeSig::primitive(OBJECT), 4)?;
        let mut convert = vec![
            Instruction::new(op::LDLOC, Argument::Short(copy)),
            Instruction::new(op::BOX, Argument::Int(token)),
        ];
        convert.extend(keep_object);
        convert.push(Instruction::new(op::STLOC, Argument::Short(described)));
        if kind == ValueKind::Generic {
            // Nothing says whether null is a reference, but the type of an array does
            let create_array = [
                load_number(0),
                Instruction::new(op::NEWARR, Argument::Int(token)),
                Instruction::new(op::STLOC, Argument::Short(described)),
            ];
            convert.push(Instruction::new(op::LDLOC, Argument::Short(object)));
            convert.push(Instruction::skip(op::BRTRUE, &create_array)?);
            convert.extend(create_array);
        }

        let mut instructions = vec![
            Instruction::new(op::DUP, Argument::None),
            Instruction::new(op::STLOC, Argument::Short(copy)),
            Instruction::new(op::LDNULL, Argument::None),
            Instruction::new(op::DUP, Argument::None),
            Instruction::new(op::STLOC, Argument::Short(object)),
            Instruction::new(op::STLOC, Argument::Short(described)),
            // The compiler knows the size, so it removes the allocation for a value that is too small for a reference. Only
            // what is written as a single reference matters
            Instruction::new(op::SIZEOF, Argument::Int(token)),
            load_number(8),
            Instruction::skip(if is_write { op::BNE_UN } else { op::BLT_UN }, &convert)?,
        ];
        instructions.extend(convert);
        instructions.extend([
            Instruction::new(op::LDLOCA, Argument::Short(copy)),
            Instruction::new(op::CONV_U, Argument::None),
            Instruction::new(op::SIZEOF, Argument::Int(token)),
            Instruction::new(op::LDLOC, Argument::Short(described)),
        ]);
        instructions.extend(self.call(Hook::ObserveValue)?);
        Ok((instructions, object))
    }

    /// After an instruction that gave a value without an access to check: the objects of its references can come from an
    /// ordinary write, or be found in a published object.
    fn add_obtained(
        &mut self,
        index: usize,
        load_address: Instruction,
        value: &TypeSig,
        kind: ValueKind,
    ) -> Result<(), Error> {
        let (observe, object) = self.observe(kind, value, false)?;
        let hook = self.frame_hook(Hook::ObtainReference)?;
        self.edits.after(index, observe);
        self.edits.after(
            index,
            [
                load_address,
                Instruction::new(op::LDLOC, Argument::Short(object)),
            ],
        );
        self.edits.after(index, hook);
        Ok(())
    }

    fn add_thread_static(&mut self, start: usize, field: &Field, offset: u32) -> Result<(), Error> {
        if field.usage == FieldUse::ThreadStatic {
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

    /// An access to the element of an array.
    fn add_element(
        &mut self,
        start: usize,
        index: usize,
        instruction: &Instruction,
        is_write: bool,
    ) -> Result<(), Error> {
        let element = self.element_type(instruction)?;
        let position = self.temporary(&TypeSig::primitive(NATIVE_INT), 0)?;
        let access = Access {
            index,
            offset: instruction.offset,
            name: ARRAY_ELEMENT.to_owned(),
            value: self.accessed_type(instruction, is_write)?,
            load_size: Self::load_accessed_size(instruction),
            load_address: load_element_address(position, element),
            erased: None,
            is_in_heap: true,
            restore: Some(Instruction::new(op::LDLOC, Argument::Short(position))),
            is_write,
        };
        self.add_access(start, access)
    }

    /// An access to an address, such as a `ref` variable.
    fn add_indirect(
        &mut self,
        start: usize,
        index: usize,
        instruction: &Instruction,
        is_write: bool,
    ) -> Result<(), Error> {
        let has_value = is_write && instruction.code != op::INITOBJ;
        let depth = usize::from(has_value);
        let Some(name) = self.pointed(start, depth) else {
            return Ok(());
        };
        let is_in_heap = self.points_to_heap(start, depth);
        let access = Access {
            index,
            offset: instruction.offset,
            name,
            value: if has_value || !is_write {
                self.accessed_type(instruction, is_write)?
            } else {
                TypeSig::primitive(VOID)
            },
            load_size: Self::load_accessed_size(instruction),
            load_address: vec![Instruction::new(op::DUP, Argument::None)],
            erased: if instruction.code == op::INITOBJ {
                let token = instruction.token().ok_or(IlError::Invalid)?;
                self.module.members.type_signature(token).ok()
            } else {
                None
            },
            is_in_heap,
            restore: None,
            is_write,
        };
        self.add_access(start, access)
    }

    /// Whether what an address points to is stored where a structure that only exists on the stack can't be.
    fn points_to_heap(&mut self, index: usize, depth: usize) -> bool {
        let Some(producer) = self.producer(index, depth) else {
            return false;
        };
        let Some(instruction) = self.body.instructions.get(producer) else {
            return false;
        };
        match (instruction.code, instruction.token()) {
            (op::DUP, _) => self.points_to_heap(producer, 0),
            (op::LDELEMA | op::LDSFLDA, _) => true,
            (op::LDFLDA, Some(token)) => self
                .module
                .members
                .field(token)
                .is_ok_and(|field| field.is_in_heap),
            _ => false,
        }
    }

    /// The type of the value that an instruction reads or stores. A read of an unknown type only matters for the
    /// references, so it is seen as a number.
    fn accessed_type(
        &mut self,
        instruction: &Instruction,
        is_write: bool,
    ) -> Result<TypeSig, Error> {
        if is_write {
            return self.stored_type(instruction);
        }

        Ok(match (instruction.code, instruction.token()) {
            (op::LDIND_REF | op::LDELEM_REF, _) => TypeSig::primitive(OBJECT),
            (_, Some(token)) => self
                .module
                .members
                .type_signature(token)
                .unwrap_or_else(|_| TypeSig::primitive(I4)),
            _ => TypeSig::primitive(I4),
        })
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
                return (is_in_object && !field.is_ignored()).then(|| field.name.clone());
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
            Some(Origin::Created) if field.in_value_type == Some(true) => Ok(false),
            Some(Origin::Shape(Shape::Address)) => Ok(true),
            Some(Origin::Created | Origin::Shape(Shape::Unknown)) | None => {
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
                    &field.value,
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
                    &field.value,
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
        value: &TypeSig,
    ) -> Result<(), Error> {
        let acquire = self.place_hook(Hook::AtomicAcquire, offset, None)?;
        self.edits
            .after(index, std::iter::once(load_address.clone()).chain(acquire));
        let owners = self.owners();
        let kind = self.module.members.value_kind(value, owners, false);
        if !self.target.is_checked || kind == ValueKind::Other {
            return Ok(());
        }

        self.add_obtained(index, load_address, value, kind)
    }

    fn add_volatile_load(
        &mut self,
        start: usize,
        index: usize,
        instruction: &Instruction,
    ) -> Result<(), Error> {
        if self.module.ignores_statics() && self.is_static_address(start, 0) {
            return Ok(());
        }

        let address = self.address_local()?;
        let before = [
            Instruction::new(op::DUP, Argument::None),
            Instruction::new(op::STLOC, Argument::Short(address)),
        ];
        self.edits.before(start, before);
        let value = self.accessed_type(instruction, false)?;
        self.add_acquire(
            index,
            Instruction::new(op::LDLOC, Argument::Short(address)),
            instruction.offset,
            &value,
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

        let name = if self.target.is_checked {
            self.pointed(start, values.len())
        } else {
            None
        };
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
        let is_update = callee.type_name == INTERLOCKED
            && callee.name != "Read"
            && callee.signature.result.is_number();
        if let Some(name) = name
            && is_update
        {
            let size = self.load_size(&callee.signature.result)?;
            let hook = self.access_hook(Hook::Update, offset, name, ValueKind::Other)?;
            self.edits
                .before(start, [load_address.clone(), size].into_iter().chain(hook));
        }
        if callee.name != "Read" {
            let release = self.place_hook(Hook::AtomicRelease, offset, None)?;
            self.edits
                .before(start, std::iter::once(load_address.clone()).chain(release));
        }
        self.edits.before(start, loads);
        // Without its result, the strand learns nothing about who changed the number before. The result of `CompareExchange`
        // is often ignored by code that reads the number again to see who won
        let is_ignored = is_update
            && callee.name != "CompareExchange"
            && self
                .body
                .instructions
                .get(index.saturating_add(1))
                .is_some_and(|next| next.code == op::POP);
        if callee.name != "Write" && !is_ignored {
            self.add_acquire(index, load_address, offset, &callee.signature.result)?;
        }

        Ok(())
    }

    // The known methods of .NET

    fn load_source(&self, source: Source) -> Result<Vec<Instruction>, Error> {
        Ok(match source {
            Source::Argument(index) => {
                vec![Instruction::new(op::LDARG_S, Argument::Byte(index))]
            }
            Source::Handles => vec![Instruction::new(op::LDARGA_S, Argument::Byte(0))],
            Source::StartHelper => vec![
                Instruction::new(op::LDARG_0, Argument::None),
                Instruction::new(op::LDFLD, Argument::Int(self.module.start_helper_field()?)),
            ],
            Source::Result => vec![Instruction::new(op::DUP, Argument::None)],
            Source::CurrentThread => vec![Instruction::new(
                op::CALL,
                Argument::Int(self.module.current_thread_method()?),
            )],
            Source::Path(index) => {
                let index_of_parameter = if self.target.signature.has_this {
                    usize::from(index).checked_sub(1)
                } else {
                    Some(usize::from(index))
                };
                let handle = index_of_parameter
                    .and_then(|index| self.target.signature.parameters.get(index))
                    .ok_or(Error::Unsupported("the file is not an argument"))?;
                vec![
                    Instruction::new(op::LDARG_S, Argument::Byte(index)),
                    self.call_getter(handle, "get_Path")?,
                ]
            }
            Source::OperationPath => self.load_property("_fileHandle", "get_Path")?,
            Source::OperationSocket => {
                self.load_property("_currentSocket", "get_InternalSafeHandle")?
            }
        })
    }

    /// Calls a method without argument of a class of this module.
    fn call_getter(&self, class: &TypeSig, name: &str) -> Result<Instruction, Error> {
        let class = class.named_types()?;
        let getter = class
            .first()
            .and_then(|class| self.module.metadata.find_method(class.token, name))
            .ok_or(Error::Unsupported("a property of .NET doesn't exist"))?;
        Ok(Instruction::new(op::CALL, Argument::Int(getter)))
    }

    /// Loads a property of an object that is in a field of `this`.
    fn load_property(&self, field: &str, getter: &str) -> Result<Vec<Instruction>, Error> {
        let metadata = &self.module.metadata;
        let token = metadata
            .find_field(self.target.parent, field)
            .ok_or(Error::Unsupported("a field of .NET doesn't exist"))?;
        let value = read_field(&metadata.field(token)?.signature)?;
        Ok(vec![
            Instruction::new(op::LDARG_0, Argument::None),
            Instruction::new(op::LDFLD, Argument::Int(token)),
            self.call_getter(&value, getter)?,
        ])
    }

    /// At the start of the method that finishes an asynchronous operation of a socket.
    fn finish_socket_operation(&mut self) -> Result<Vec<Instruction>, Error> {
        let operation = self
            .module
            .metadata
            .find_method(self.target.parent, "get_LastOperation")
            .ok_or(Error::Unsupported("the operation of a socket is unknown"))?;
        let mut instructions = self.load_source(Source::OperationSocket)?;
        instructions.push(Instruction::new(op::LDARG_0, Argument::None));
        instructions.push(Instruction::new(op::CALL, Argument::Int(operation)));
        instructions.extend(self.place_hook(Hook::SocketOperationAcquire, 0, None)?);
        Ok(instructions)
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

    /// Loads the time limit of a method that waits, in milliseconds. It is negative when there is none.
    fn load_time_limit(&self) -> Option<Vec<Instruction>> {
        let signature = &self.target.signature;
        let index = signature
            .parameters
            .iter()
            .position(|parameter| parameter.is(I4) || parameter.is(I8))?;
        let is_long = signature.parameters.get(index)?.is(I8);
        let index = index.checked_add(usize::from(signature.has_this))?;
        let mut instructions = vec![Instruction::new(
            op::LDARG_S,
            Argument::Byte(u8::try_from(index).ok()?),
        )];
        if is_long {
            instructions.push(Instruction::new(op::CONV_I4, Argument::None));
        }
        Some(instructions)
    }

    /// Before a method waits for a lock, or for the end of something.
    fn request(
        &mut self,
        hook: Hook,
        source: Source,
        condition: Condition,
    ) -> Result<Vec<Instruction>, Error> {
        let limit = match (self.load_time_limit(), condition) {
            (Some(limit), _) => limit,
            (None, Condition::Always) => vec![load_number(u32::MAX)],
            // The method doesn't wait
            (None, _) => return Ok(Vec::new()),
        };
        let mut instructions = self.load_source(source)?;
        instructions.extend(limit);
        instructions.extend(self.place_hook(hook, 0, None)?);
        Ok(instructions)
    }

    /// At the start of a method that takes, releases or waits for something. `None` for the other methods.
    fn start_wait(&mut self, model: Model) -> Result<Option<Vec<Instruction>>, Error> {
        Ok(Some(match model {
            Model::Acquire(source, condition) => {
                self.request(Hook::LockRequest, source, condition)?
            }
            Model::RequestWriteLock(source) => {
                self.request(Hook::WriteLockRequest, source, Condition::Result)?
            }
            Model::WaitHandle(source) => {
                self.request(Hook::WaitHandleRequest, source, Condition::Result)?
            }
            Model::TakeSemaphore(source) => {
                self.request(Hook::SemaphoreRequest, source, Condition::Result)?
            }
            Model::Join(source, condition) => self.request(Hook::Block, source, condition)?,
            Model::Block(source) => self.request(Hook::Block, source, Condition::Result)?,
            Model::Wait(source) => self.object_hook(Hook::MonitorSuspend, source)?,
            Model::ReleaseSemaphore(source) => self.object_hook(Hook::SemaphoreRelease, source)?,
            Model::Pulse(source) => self.object_hook(Hook::MonitorPulse, source)?,
            Model::Release(source) => self.object_hook(Hook::LockRelease, source)?,
            Model::ReleaseShared(source, share) => {
                let hook = match share {
                    Share::Read => Hook::ReadLockRelease,
                    Share::Write => Hook::WriteLockRelease,
                    Share::Upgradeable => Hook::UpgradeableLockRelease,
                };
                self.object_hook(hook, source)?
            }
            _ => return Ok(None),
        }))
    }

    fn add_model_start(&mut self, model: Model) -> Result<(), Error> {
        let instructions = match model {
            Model::Acquire(..)
            | Model::RequestWriteLock(_)
            | Model::WaitHandle(_)
            | Model::TakeSemaphore(_)
            | Model::Join(..)
            | Model::Block(_)
            | Model::Wait(_)
            | Model::ReleaseSemaphore(_)
            | Model::Release(_)
            | Model::ReleaseShared(..)
            | Model::Pulse(_) => self.start_wait(model)?.unwrap_or_default(),
            Model::AcquireShared(..)
            | Model::CreateMutex
            | Model::CreateNamedMutex
            | Model::CreateSemaphore
            | Model::CreateSlimSemaphore
            | Model::TakeContent(_)
            | Model::Stop(_)
            | Model::WaitHandles
            | Model::AcquireReads
            | Model::ReceiveData(..)
            | Model::ReceiveShared
            | Model::ReadFile(_)
            | Model::Service => Vec::new(),
            Model::RunScheduled => self.frame_hook(Hook::EnterScheduler)?.collect(),
            Model::Send(source) => self.object_hook(Hook::SocketRelease, source)?,
            Model::FinishSocketOperation => self.finish_socket_operation()?,
            Model::SendShared => self
                .place_hook(Hook::SharedChannelRelease, 0, None)?
                .collect(),
            Model::ReceiveSharedFirst => self
                .place_hook(Hook::SharedChannelAcquire, 0, None)?
                .collect(),
            Model::WriteFile(source) => self.object_hook(Hook::FileRelease, path_of(source))?,
            Model::FinishFileOperation => {
                self.object_hook(Hook::FileAcquire, Source::OperationPath)?
            }
            Model::RunAlone => {
                if self.module.isolates_services() {
                    let mut instructions = vec![Instruction::new(op::LDNULL, Argument::None)];
                    instructions.extend(self.place_hook(Hook::StartWork, 0, None)?);
                    instructions
                } else {
                    Vec::new()
                }
            }
            Model::Signal(source) => self.object_hook(Hook::WaitHandleRelease, source)?,
            Model::SignalAndWait => {
                self.object_hook(Hook::WaitHandleRelease, Source::Argument(0))?
            }
            Model::SignalAny => self
                .place_hook(Hook::AnyWaitHandleRelease, 0, None)?
                .collect(),
            Model::RegisteredWait => self
                .place_hook(Hook::RegisteredWaitAcquire, 0, None)?
                .collect(),
            Model::Receive(source) => {
                let mut instructions = self.load_source(source)?;
                instructions.push(load_number(1));
                instructions.extend(self.place_hook(Hook::HandoffAcquire, 0, None)?);
                instructions
            }
            Model::UseThreadData => self.place_hook(Hook::UseThreadData, 0, None)?.collect(),
            Model::Give(source) | Model::GiveToService(source) => {
                self.object_hook(Hook::HandoffRelease, source)?
            }
            Model::GiveContent(source) => self.object_hook(Hook::ContentRelease, source)?,
            Model::NotifyEnd(source) => {
                let hook = if self.module.isolates_services() {
                    Hook::StartNotification
                } else {
                    Hook::CallbacksAcquire
                };
                self.object_hook(hook, source)?
            }
            Model::Run(source) | Model::RunThread(source) | Model::RunCallback(source) => {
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
        if matches!(model, Model::RunThread(_)) {
            let instructions = self.object_hook(Hook::RunThread, Source::CurrentThread)?;
            self.edits.start.extend(instructions);
        }
        if model.is_service() && self.module.isolates_services() {
            let instructions = self.frame_hook(Hook::EnterService)?;
            self.edits.start.extend(instructions);
        }

        Ok(())
    }

    /// Describes the lock that a method created in `this`.
    fn create_hook(&mut self, hook: Hook, value: Instruction) -> Result<Vec<Instruction>, Error> {
        let mut instructions = vec![Instruction::new(op::LDARG_0, Argument::None), value];
        instructions.extend(self.place_hook(hook, 0, None)?);
        Ok(instructions)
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
            Model::AcquireShared(source, share, condition) => {
                let hook = match share {
                    Share::Read => Hook::ReadLockAcquire,
                    Share::Write => Hook::WriteLockAcquire,
                    Share::Upgradeable => Hook::UpgradeableLockAcquire,
                };
                self.conditional_hook(hook, source, condition)?
            }
            Model::Wait(source) => self.object_hook(Hook::MonitorResume, source)?,
            Model::Join(source, condition) => {
                let mut instructions =
                    self.conditional_hook(Hook::HandoffAcquire, source, condition)?;
                instructions.extend(self.frame_hook(Hook::Unblock)?);
                instructions
            }
            Model::Block(_) => self.frame_hook(Hook::Unblock)?.collect(),
            Model::TakeSemaphore(source) => {
                self.conditional_hook(Hook::SemaphoreAcquire, source, Condition::Result)?
            }
            Model::CreateMutex => self.create_hook(Hook::MutexCreate, FIRST_ARGUMENT)?,
            Model::CreateNamedMutex => self.create_hook(Hook::MutexCreate, load_number(0))?,
            Model::CreateSemaphore => self.create_hook(Hook::SemaphoreCreate, FIRST_ARGUMENT)?,
            Model::CreateSlimSemaphore => {
                self.create_hook(Hook::SlimSemaphoreCreate, FIRST_ARGUMENT)?
            }
            Model::TakeContent(source) => self.object_hook(Hook::ContentAcquire, source)?,
            Model::RunThread(_) => self.object_hook(Hook::HandoffRelease, Source::CurrentThread)?,
            Model::WaitHandle(source) => {
                self.conditional_hook(Hook::WaitHandleAcquire, source, Condition::Result)?
            }
            Model::SignalAndWait => self.conditional_hook(
                Hook::WaitHandleAcquire,
                Source::Argument(1),
                Condition::Result,
            )?,
            Model::WaitHandles => {
                let result = self.temporary(&TypeSig::primitive(I4), usize::MAX)?;
                let mut instructions = vec![
                    Instruction::new(op::DUP, Argument::None),
                    Instruction::new(op::STLOC, Argument::Short(result)),
                ];
                instructions.extend(self.load_source(Source::Handles)?);
                instructions.push(Instruction::new(op::LDARG_S, Argument::Byte(1)));
                instructions.push(Instruction::new(op::LDLOC, Argument::Short(result)));
                instructions.extend(self.place_hook(Hook::WaitHandlesAcquire, 0, None)?);
                instructions
            }
            Model::RunCallback(source) => self.object_hook(Hook::CallbacksRelease, source)?,
            Model::Stop(source) => self.object_hook(Hook::CallbacksAcquire, source)?,
            Model::ReceiveData(source, condition) => {
                self.conditional_hook(Hook::SocketAcquire, source, condition)?
            }
            Model::ReceiveShared => self
                .place_hook(Hook::SharedChannelAcquire, 0, None)?
                .collect(),
            Model::ReadFile(source) => self.object_hook(Hook::FileAcquire, path_of(source))?,
            Model::Release(_)
            | Model::RequestWriteLock(_)
            | Model::ReleaseSemaphore(_)
            | Model::Pulse(_)
            | Model::Send(_)
            | Model::SendShared
            | Model::ReceiveSharedFirst
            | Model::WriteFile(_)
            | Model::FinishSocketOperation
            | Model::FinishFileOperation
            | Model::RunAlone
            | Model::ReleaseShared(..)
            | Model::Give(_)
            | Model::GiveToService(_)
            | Model::GiveContent(_)
            | Model::Run(_)
            | Model::NotifyEnd(_)
            | Model::Receive(_)
            | Model::Signal(_)
            | Model::SignalAny
            | Model::RegisteredWait
            | Model::UseThreadData
            | Model::AcquireReads
            | Model::Service => Vec::new(),
            Model::RunScheduled => self.frame_hook(Hook::LeaveScheduler)?.collect(),
        };
        self.edits.before(index, instructions);
        if model.is_work() && is_isolated {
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

    /// The instructions that can run just before this one, and leave their values on the stack. Empty for the start of a
    /// handler, as .NET gives it its value.
    fn previous(&mut self, index: usize) -> Option<Vec<usize>> {
        let mut result = Vec::new();
        if let Some(previous) = index.checked_sub(1) {
            let code = self.body.instructions.get(previous)?.code;
            if Opcode::find(code)?.continues || matches!(code, 0x39..=0x45) {
                result.push(previous);
            }
        }

        if *self.entry_points.get(index)? {
            let jumps = self.jumps.get_or_insert_with(|| self.body.jumps());
            result.extend(jumps.get(&index).into_iter().flatten());
        }

        Some(result)
    }

    /// The instructions that can give a value, in all the branches, where `depth` is the number of values above it.
    fn producers(&mut self, index: usize, depth: usize) -> Option<Vec<usize>> {
        let mut result = Vec::new();
        let mut visited = HashSet::new();
        let mut pending = vec![(index, depth)];
        while let Some((index, depth)) = pending.pop() {
            if !visited.insert((index, depth)) {
                continue; // A loop
            }

            let previous = self.previous(index)?;
            if previous.is_empty() {
                return None;
            }

            for index in previous {
                let code = self.body.instructions.get(index)?.code;
                let (pops, pushes) = self.stack_effect(index, Opcode::find(code)?)?;
                if depth >= pushes {
                    pending.push((index, depth.checked_sub(pushes)?.checked_add(pops)?));
                } else if code == op::DUP {
                    pending.push((index, 0));
                } else {
                    result.push(index);
                }
            }
        }

        Some(result)
    }

    /// What the value is, where `depth` is the number of values above it.
    fn origin(&mut self, index: usize, depth: usize) -> Option<Origin> {
        let mut result: Option<Origin> = None;
        for producer in self.producers(index, depth)? {
            let origin = self.origin_of(producer)?;
            result = Some(match result {
                Some(result) => result.join(origin)?,
                None => origin,
            });
        }

        result
    }

    /// What an instruction gives.
    fn origin_of(&mut self, producer: usize) -> Option<Origin> {
        let instruction = self.body.instructions.get(producer)?.clone();
        let number = |first| match instruction.argument {
            Argument::Byte(number) => usize::from(number),
            Argument::Short(number) => usize::from(number),
            _ => usize::from(instruction.code.saturating_sub(first)),
        };
        let shape = match instruction.code {
            op::NEWOBJ => return Some(Origin::Created),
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

/// The path of a file given by its handle.
const fn path_of(source: Source) -> Source {
    match source {
        Source::Argument(index) => Source::Path(index),
        source => source,
    }
}

/// Loads the first argument of an instance method.
const FIRST_ARGUMENT: Instruction = Instruction::new(op::LDARG_S, Argument::Byte(1));

/// Keeps the position of an element, and loads the address of the element above the array.
fn load_element_address(position: u16, element: u32) -> Vec<Instruction> {
    vec![
        Instruction::new(op::STLOC, Argument::Short(position)),
        Instruction::new(op::DUP, Argument::None),
        Instruction::new(op::LDLOC, Argument::Short(position)),
        // Without this prefix, the array must have exactly this type
        Instruction::new(op::READONLY, Argument::None),
        Instruction::new(op::LDELEMA, Argument::Int(element)),
    ]
}

const fn load_number(value: u32) -> Instruction {
    Instruction::new(op::LDC_I4, Argument::Int(value))
}
