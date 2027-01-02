//! The body of a method: its instructions and its exception handlers (ECMA-335, II.25.4).

use std::collections::HashMap;

use super::opcodes::{self as op, Opcode, Operand, long_branch};
use super::reader::{IlError, Reader};

const TINY_FORMAT: u8 = 2;
const FAT_FORMAT: u16 = 3;
const MORE_SECTIONS: u16 = 0x08;
const INIT_LOCALS: u16 = 0x10;
/// The size of the fat header, in units of 4 bytes, where the header has it
const FAT_HEADER_SIZE: u16 = 3 << 12;

const SECTION_HANDLERS: u8 = 0x01;
const SECTION_FAT: u8 = 0x40;
const SECTION_MORE: u8 = 0x80;
const SECTION_KIND: u8 = 0x3F;
const HANDLER_FILTER: u32 = 1;

/// The value that follows an opcode. The targets of the branches are indexes in the list of instructions.
#[derive(Clone, Debug, PartialEq, Eq)]
pub(crate) enum Argument {
    None,
    Byte(u8),
    Short(u16),
    Int(u32),
    Long(u64),
    Branch(usize),
    Switch(Vec<usize>),
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub(crate) struct Instruction {
    /// The offset in the original method
    pub(crate) offset: u32,
    pub(crate) code: u16,
    pub(crate) argument: Argument,
}

impl Instruction {
    /// An instruction that is not in the original method.
    pub(crate) const fn new(code: u16, argument: Argument) -> Self {
        Self {
            offset: 0,
            code,
            argument,
        }
    }

    pub(crate) const fn token(&self) -> Option<u32> {
        match self.argument {
            Argument::Int(token) => Some(token),
            _ => None,
        }
    }

    /// Skips the instructions that follow this one in the same edit, when the condition of the branch is true. A branch
    /// that is not in the original method contains its distance.
    pub(crate) fn skip(code: u16, skipped: &[Self]) -> Result<Self, IlError> {
        Ok(Self::new(code, Argument::Int(to_u32(total_size(skipped))?)))
    }

    const fn size(&self) -> usize {
        let operand = match &self.argument {
            Argument::None => 0,
            Argument::Byte(_) => 1,
            Argument::Short(_) => 2,
            Argument::Int(_) | Argument::Branch(_) => 4,
            Argument::Long(_) => 8,
            Argument::Switch(targets) => targets.len().saturating_add(1).saturating_mul(4),
        };
        operand.saturating_add(if self.code > 0xFF { 2 } else { 1 })
    }
}

/// The instructions from `start` to `end`, without `end`.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) struct Region {
    pub(crate) start: usize,
    pub(crate) end: usize,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) struct Handler {
    flags: u32,
    pub(crate) protected: Region,
    pub(crate) handled: Region,
    /// The token of the exception, or the first instruction of the filter
    class_or_filter: u32,
    pub(crate) filter: Option<usize>,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub(crate) struct Body {
    pub(crate) max_stack: u16,
    init_locals: bool,
    /// The token of the signature of the local variables, or 0
    pub(crate) locals: u32,
    pub(crate) instructions: Vec<Instruction>,
    pub(crate) handlers: Vec<Handler>,
}

/// The instructions to add to a method.
#[derive(Debug, Default)]
pub(crate) struct Edits {
    /// Runs once, even if the method branches to its first instruction
    pub(crate) start: Vec<Instruction>,
    /// Runs before an instruction, also when a branch goes to it
    before: HashMap<usize, Vec<Instruction>>,
    /// Runs after an instruction, when it doesn't branch
    after: HashMap<usize, Vec<Instruction>>,
}

impl Edits {
    pub(crate) fn before(
        &mut self,
        index: usize,
        instructions: impl IntoIterator<Item = Instruction>,
    ) {
        self.before.entry(index).or_default().extend(instructions);
    }

    pub(crate) fn after(
        &mut self,
        index: usize,
        instructions: impl IntoIterator<Item = Instruction>,
    ) {
        self.after.entry(index).or_default().extend(instructions);
    }

    pub(crate) fn is_empty(&self) -> bool {
        self.start.is_empty() && self.before.is_empty() && self.after.is_empty()
    }
}

/// A method after the edits.
#[derive(Debug)]
pub(crate) struct Output {
    pub(crate) bytes: Vec<u8>,
    /// For each original offset, the new one
    pub(crate) offsets: Vec<(u32, u32)>,
}

impl Body {
    /// A method without local variables nor exception handlers.
    pub(crate) const fn of(instructions: Vec<Instruction>) -> Self {
        Self {
            max_stack: 8,
            init_locals: false,
            locals: 0,
            instructions,
            handlers: Vec::new(),
        }
    }

    pub(crate) fn read(bytes: &[u8]) -> Result<Self, IlError> {
        let mut reader = Reader::new(bytes);
        let first = reader.peek()?;
        let (flags, max_stack, code_size, locals) = if first & 3 == TINY_FORMAT {
            (0, 8, u32::from(reader.u8()? >> 2), 0)
        } else {
            (reader.u16()?, reader.u16()?, reader.u32()?, reader.u32()?)
        };
        if first & 3 != TINY_FORMAT && flags & 3 != FAT_FORMAT {
            return Err(IlError::Invalid);
        }

        let code = reader.take(usize::try_from(code_size).map_err(|_| IlError::TooLarge)?)?;
        let (instructions, indexes) = read_instructions(code)?;
        let handlers = if flags & MORE_SECTIONS == 0 {
            Vec::new()
        } else {
            read_handlers(&mut reader, &indexes)?
        };

        Ok(Self {
            max_stack,
            init_locals: flags & INIT_LOCALS != 0,
            locals,
            instructions,
            handlers,
        })
    }

    /// Writes the method with the edits. The short branches become long, as their target can be further.
    pub(crate) fn write(
        &self,
        edits: &Edits,
        locals: u32,
        extra_stack: u16,
    ) -> Result<Output, IlError> {
        let none = Vec::new();
        let edited = |index| {
            (
                edits.before.get(&index).unwrap_or(&none),
                edits.after.get(&index).unwrap_or(&none),
            )
        };

        // Where each original instruction starts, with what was added before it
        let mut labels = Vec::new();
        let mut offsets = Vec::new();
        let mut position = total_size(&edits.start);
        for (index, instruction) in self.instructions.iter().enumerate() {
            let (before, after) = edited(index);
            labels.push(to_u32(position)?);
            offsets.push((instruction.offset, to_u32(position)?));
            position = position
                .saturating_add(total_size(before))
                .saturating_add(instruction.size())
                .saturating_add(total_size(after));
        }
        labels.push(to_u32(position)?);
        if let Some((_, first)) = offsets.first_mut() {
            *first = 0;
        }

        let more_sections = if self.handlers.is_empty() {
            0
        } else {
            MORE_SECTIONS
        };
        let init_locals = if self.init_locals { INIT_LOCALS } else { 0 };
        let mut output = Vec::new();
        output.extend((FAT_HEADER_SIZE | FAT_FORMAT | more_sections | init_locals).to_le_bytes());
        output.extend(self.max_stack.saturating_add(extra_stack).to_le_bytes());
        output.extend(to_u32(position)?.to_le_bytes());
        output.extend(locals.to_le_bytes());

        let header_size = output.len();
        write_instructions(&mut output, header_size, &edits.start, &labels)?;
        for (index, instruction) in self.instructions.iter().enumerate() {
            let (before, after) = edited(index);
            write_instructions(&mut output, header_size, before, &labels)?;
            write_instructions(
                &mut output,
                header_size,
                std::slice::from_ref(instruction),
                &labels,
            )?;
            write_instructions(&mut output, header_size, after, &labels)?;
        }

        if !self.handlers.is_empty() {
            self.write_handlers(&mut output, &labels)?;
        }

        Ok(Output {
            bytes: output,
            offsets,
        })
    }

    fn write_handlers(&self, output: &mut Vec<u8>, labels: &[u32]) -> Result<(), IlError> {
        output.resize(output.len().next_multiple_of(4), 0);
        let size = self.handlers.len().saturating_mul(24).saturating_add(4);
        let [first, second, third, 0] = to_u32(size)?.to_le_bytes() else {
            return Err(IlError::TooLarge);
        };
        output.extend([SECTION_HANDLERS | SECTION_FAT, first, second, third]);
        for handler in &self.handlers {
            output.extend(handler.flags.to_le_bytes());
            for region in [handler.protected, handler.handled] {
                let start = label(labels, region.start)?;
                let end = label(labels, region.end)?;
                output.extend(start.to_le_bytes());
                output.extend(end.saturating_sub(start).to_le_bytes());
            }

            let last = match handler.filter {
                Some(filter) => label(labels, filter)?,
                None => handler.class_or_filter,
            };
            output.extend(last.to_le_bytes());
        }

        Ok(())
    }

    /// The instructions that jump to each instruction, without the ones that empty the stack.
    pub(crate) fn jumps(&self) -> HashMap<usize, Vec<usize>> {
        let mut result: HashMap<usize, Vec<usize>> = HashMap::new();
        for (index, instruction) in self.instructions.iter().enumerate() {
            let targets = match &instruction.argument {
                Argument::Branch(target) if instruction.code != op::LEAVE => {
                    std::slice::from_ref(target)
                }
                Argument::Switch(targets) => targets,
                _ => continue,
            };
            for target in targets {
                result.entry(*target).or_default().push(index);
            }
        }

        result
    }

    /// Whether an instruction can be reached from elsewhere than the previous one.
    pub(crate) fn entry_points(&self) -> Vec<bool> {
        let mut result = vec![false; self.instructions.len()];
        let mut mark = |index: usize| {
            if let Some(entry) = result.get_mut(index) {
                *entry = true;
            }
        };
        for instruction in &self.instructions {
            match &instruction.argument {
                Argument::Branch(target) => mark(*target),
                Argument::Switch(targets) => targets.iter().copied().for_each(&mut mark),
                _ => {}
            }
        }
        for handler in &self.handlers {
            mark(handler.protected.start);
            mark(handler.handled.start);
            handler.filter.into_iter().for_each(&mut mark);
        }

        result
    }
}

fn to_u32(value: usize) -> Result<u32, IlError> {
    u32::try_from(value).map_err(|_| IlError::TooLarge)
}

fn label(labels: &[u32], index: usize) -> Result<u32, IlError> {
    labels.get(index).copied().ok_or(IlError::Invalid)
}

fn total_size(instructions: &[Instruction]) -> usize {
    instructions
        .iter()
        .fold(0, |total, next| total.saturating_add(next.size()))
}

/// The index of the instruction at each offset.
struct Indexes(HashMap<u32, usize>);

impl Indexes {
    fn find(&self, offset: u32) -> Result<usize, IlError> {
        self.0.get(&offset).copied().ok_or(IlError::Invalid)
    }

    fn region(&self, start: u32, length: u32) -> Result<Region, IlError> {
        Ok(Region {
            start: self.find(start)?,
            end: self.find(start.checked_add(length).ok_or(IlError::Invalid)?)?,
        })
    }
}

/// An instruction whose branches are still offsets.
struct RawInstruction {
    offset: u32,
    code: u16,
    argument: RawArgument,
}

enum RawArgument {
    Final(Argument),
    Branch(u32),
    Switch(Vec<u32>),
}

fn read_instructions(code: &[u8]) -> Result<(Vec<Instruction>, Indexes), IlError> {
    let mut reader = Reader::new(code);
    let mut raw = Vec::new();
    let mut indexes = HashMap::new();
    while !reader.is_at_end() {
        let offset = to_u32(reader.position())?;
        indexes.insert(offset, raw.len());
        let code = match reader.u8()? {
            0xFE => u16::from_be_bytes([0xFE, reader.u8()?]),
            code => u16::from(code),
        };
        let opcode = Opcode::find(code).ok_or(IlError::Invalid)?;
        raw.push(RawInstruction {
            offset,
            code: long_branch(code),
            argument: read_argument(&mut reader, opcode.operand)?,
        });
    }

    // A region can end after the last instruction
    indexes.insert(to_u32(code.len())?, raw.len());
    let indexes = Indexes(indexes);
    let count = raw.len();
    let target = |offset| {
        indexes
            .find(offset)
            .and_then(|index| (index < count).then_some(index).ok_or(IlError::Invalid))
    };
    let instructions = raw
        .into_iter()
        .map(|raw| {
            let argument = match raw.argument {
                RawArgument::Final(argument) => argument,
                RawArgument::Branch(offset) => Argument::Branch(target(offset)?),
                RawArgument::Switch(offsets) => {
                    Argument::Switch(offsets.into_iter().map(target).collect::<Result<_, _>>()?)
                }
            };
            Ok(Instruction {
                offset: raw.offset,
                code: raw.code,
                argument,
            })
        })
        .collect::<Result<_, _>>()?;
    Ok((instructions, indexes))
}

fn read_argument(reader: &mut Reader<'_>, operand: Operand) -> Result<RawArgument, IlError> {
    Ok(RawArgument::Final(match operand {
        Operand::None => Argument::None,
        Operand::Byte => Argument::Byte(reader.u8()?),
        Operand::Short => Argument::Short(reader.u16()?),
        Operand::Int | Operand::Token => Argument::Int(reader.u32()?),
        Operand::Long => Argument::Long(reader.u64()?),
        Operand::ShortBranch => {
            let distance = i32::from(reader.u8()?.cast_signed());
            return branch_target(reader, distance).map(RawArgument::Branch);
        }
        Operand::Branch => {
            let distance = reader.u32()?.cast_signed();
            return branch_target(reader, distance).map(RawArgument::Branch);
        }
        Operand::Switch => {
            let count = reader.u32()?;
            let mut distances = Vec::new();
            for _ in 0..count {
                distances.push(reader.u32()?.cast_signed());
            }

            return distances
                .into_iter()
                .map(|distance| branch_target(reader, distance))
                .collect::<Result<_, _>>()
                .map(RawArgument::Switch);
        }
    }))
}

/// The branches are relative to the end of the instruction.
fn branch_target(reader: &Reader<'_>, distance: i32) -> Result<u32, IlError> {
    to_u32(reader.position())?
        .checked_add_signed(distance)
        .ok_or(IlError::Invalid)
}

fn read_handlers(reader: &mut Reader<'_>, indexes: &Indexes) -> Result<Vec<Handler>, IlError> {
    let mut handlers = Vec::new();
    loop {
        reader.seek(reader.position().next_multiple_of(4));
        let kind = reader.u8()?;
        if kind & SECTION_KIND != SECTION_HANDLERS {
            return Err(IlError::Invalid);
        }

        let is_fat = kind & SECTION_FAT != 0;
        let [first, second, third] = [reader.u8()?, reader.u8()?, reader.u8()?];
        let (size, entry_size) = if is_fat {
            (u32::from_le_bytes([first, second, third, 0]), 24)
        } else {
            (u32::from(first), 12)
        };
        let count = size
            .saturating_sub(4)
            .checked_div(entry_size)
            .unwrap_or_default();
        for _ in 0..count {
            let (flags, protected, handled) = if is_fat {
                (
                    reader.u32()?,
                    indexes.region(reader.u32()?, reader.u32()?)?,
                    indexes.region(reader.u32()?, reader.u32()?)?,
                )
            } else {
                (
                    u32::from(reader.u16()?),
                    indexes.region(u32::from(reader.u16()?), u32::from(reader.u8()?))?,
                    indexes.region(u32::from(reader.u16()?), u32::from(reader.u8()?))?,
                )
            };
            let class_or_filter = reader.u32()?;
            handlers.push(Handler {
                flags,
                protected,
                handled,
                class_or_filter,
                filter: (flags & HANDLER_FILTER != 0)
                    .then(|| indexes.find(class_or_filter))
                    .transpose()?,
            });
        }

        if kind & SECTION_MORE == 0 {
            return Ok(handlers);
        }
    }
}

fn write_instructions(
    output: &mut Vec<u8>,
    header_size: usize,
    instructions: &[Instruction],
    labels: &[u32],
) -> Result<(), IlError> {
    for instruction in instructions {
        // The branches are relative to the end of the instruction
        let end = to_u32(
            output
                .len()
                .saturating_sub(header_size)
                .saturating_add(instruction.size()),
        )?;
        let distance = |target| label(labels, target).map(|label| label.wrapping_sub(end));

        let [high, low] = instruction.code.to_be_bytes();
        if high != 0 {
            output.push(high);
        }
        output.push(low);
        match &instruction.argument {
            Argument::None => {}
            Argument::Byte(value) => output.push(*value),
            Argument::Short(value) => output.extend(value.to_le_bytes()),
            Argument::Int(value) => output.extend(value.to_le_bytes()),
            Argument::Long(value) => output.extend(value.to_le_bytes()),
            Argument::Branch(target) => output.extend(distance(*target)?.to_le_bytes()),
            Argument::Switch(targets) => {
                output.extend(to_u32(targets.len())?.to_le_bytes());
                for target in targets {
                    output.extend(distance(*target)?.to_le_bytes());
                }
            }
        }
    }

    Ok(())
}

#[cfg(test)]
mod tests {
    use super::super::opcodes::{BR, BRTRUE, DUP, LDC_I4, RET};
    use super::*;

    const NOP: u16 = 0;
    const POP: u16 = 0x26;

    fn tiny(code: &[u8]) -> Vec<u8> {
        let size = u8::try_from(code.len()).unwrap();
        let mut bytes = vec![(size << 2) | TINY_FORMAT];
        bytes.extend(code);
        bytes
    }

    /// 0: ldc.i4.1, 1: brtrue.s 5, 3: nop, 4: pop, 5: ret. The `nop` is protected, and the `pop` is the handler.
    fn with_handler() -> Vec<u8> {
        let mut bytes = Vec::new();
        bytes.extend((FAT_HEADER_SIZE | FAT_FORMAT | MORE_SECTIONS | INIT_LOCALS).to_le_bytes());
        bytes.extend(3_u16.to_le_bytes());
        bytes.extend(6_u32.to_le_bytes());
        bytes.extend(0x1100_0001_u32.to_le_bytes());
        bytes.extend([0x17, 0x2D, 2, 0, 0x26, 0x2A]);
        bytes.extend([0, 0]); // The sections are aligned
        bytes.extend([SECTION_HANDLERS, 16, 0, 0]);
        bytes.extend([0, 0, 3, 0, 1, 4, 0, 1]);
        bytes.extend(0x0100_0005_u32.to_le_bytes());
        bytes
    }

    #[test]
    fn a_method_without_edits_is_read_again_as_the_same() {
        for bytes in [
            tiny(&[0x17, 0x2D, 0xFD, 0x2A]),
            tiny(&[
                0x17, 0x45, 2, 0, 0, 0, 0, 0, 0, 0, 0xF2, 0xFF, 0xFF, 0xFF, 0x2A,
            ]),
            with_handler(),
        ] {
            let body = Body::read(&bytes).unwrap();
            let output = body.write(&Edits::default(), body.locals, 0).unwrap();
            let again = Body::read(&output.bytes).unwrap();

            assert_eq!(again.handlers, body.handlers);
            assert_eq!(again.max_stack, body.max_stack);
            assert_eq!(again.init_locals, body.init_locals);
            let simplify = |body: &Body| -> Vec<_> {
                body.instructions
                    .iter()
                    .map(|next| (next.code, next.argument.clone()))
                    .collect()
            };
            assert_eq!(simplify(&again), simplify(&body));
        }
    }

    #[test]
    fn a_branch_goes_to_what_is_added_before_its_target() {
        // A loop to the first instruction
        let body = Body::read(&tiny(&[0x17, 0x2D, 0xFD, 0x2A])).unwrap();
        let mut edits = Edits::default();
        edits.start.push(Instruction::new(NOP, Argument::None));
        edits.before(0, [Instruction::new(LDC_I4, Argument::Int(7))]);
        edits.before(0, [Instruction::new(POP, Argument::None)]);
        edits.after(1, [Instruction::new(NOP, Argument::None)]);
        let output = body.write(&edits, 0, 1).unwrap();
        let result = Body::read(&output.bytes).unwrap();

        let codes: Vec<u16> = result.instructions.iter().map(|next| next.code).collect();
        assert_eq!(codes, [NOP, LDC_I4, POP, 0x17, 0x3A, NOP, RET]);
        assert_eq!(result.instructions[4].argument, Argument::Branch(1));
        assert_eq!(output.offsets, [(0, 0), (1, 8), (3, 14)]);
        assert_eq!(result.max_stack, 9);
    }

    #[test]
    fn an_added_branch_skips_the_next_instructions() {
        let body = Body::read(&tiny(&[0x17, 0x26, 0x2A])).unwrap();
        let skipped = [
            Instruction::new(LDC_I4, Argument::Int(7)),
            Instruction::new(POP, Argument::None),
        ];
        let mut edits = Edits::default();
        edits.after(0, [Instruction::new(DUP, Argument::None)]);
        edits.after(0, [Instruction::skip(BRTRUE, &skipped).unwrap()]);
        edits.after(0, skipped);
        edits.after(0, [Instruction::new(NOP, Argument::None)]);
        let output = body.write(&edits, 0, 1).unwrap();
        let result = Body::read(&output.bytes).unwrap();

        let codes: Vec<u16> = result.instructions.iter().map(|next| next.code).collect();
        assert_eq!(codes, [0x17, DUP, BRTRUE, LDC_I4, POP, NOP, POP, RET]);
        assert_eq!(result.instructions[2].argument, Argument::Branch(5));
    }

    #[test]
    fn a_handler_contains_what_is_added_in_it() {
        let body = Body::read(&with_handler()).unwrap();
        let handler = body.handlers[0];
        let mut edits = Edits::default();
        edits.before(
            handler.protected.start,
            [Instruction::new(NOP, Argument::None)],
        );
        edits.after(
            handler.protected.start,
            [Instruction::new(NOP, Argument::None)],
        );
        let output = body.write(&edits, body.locals, 0).unwrap();
        let result = Body::read(&output.bytes).unwrap();

        let region = result.handlers[0].protected;
        assert_eq!(region.start, handler.protected.start);
        assert_eq!(
            region.end.strict_sub(region.start),
            handler
                .protected
                .end
                .strict_sub(handler.protected.start)
                .strict_add(2)
        );
    }

    #[test]
    fn invalid_methods_are_errors() {
        for bytes in [
            vec![],
            tiny(&[0x24]),             // not an opcode
            tiny(&[0x20, 1, 2]),       // truncated
            tiny(&[0x2B, 5, 0x2A]),    // a branch outside of the method
            tiny(&[0x2B, 0xFF, 0x2A]), // a branch inside an instruction
        ] {
            assert!(Body::read(&bytes).is_err(), "{bytes:?}");
        }
    }

    #[test]
    fn the_entry_points_are_the_targets() {
        let body = Body::read(&tiny(&[0x17, 0x2D, 0, 0x38, 0, 0, 0, 0, 0x2A])).unwrap();
        assert_eq!(body.instructions[2].code, BR);
        assert_eq!(body.entry_points(), [false, false, true, true]);
    }
}
