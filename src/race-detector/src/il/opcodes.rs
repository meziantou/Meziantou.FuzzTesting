//! The instructions of IL (ECMA-335, partition III).

/// What follows an opcode.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) enum Operand {
    None,
    Byte,
    Short,
    Int,
    Long,
    Token,
    ShortBranch,
    Branch,
    Switch,
}

/// The number of values depends on the signature of the method.
pub(crate) const VARIABLE: usize = usize::MAX;

/// What must be known about an opcode to rewrite a method.
#[derive(Clone, Copy, Debug)]
pub(crate) struct Opcode {
    pub(crate) operand: Operand,
    /// The number of values taken from the stack
    pub(crate) pops: usize,
    /// The number of values added to the stack
    pub(crate) pushes: usize,
    /// Whether the next instruction always follows this one
    pub(crate) continues: bool,
}

impl Opcode {
    const fn new(operand: Operand, pops: usize, pushes: usize, continues: bool) -> Self {
        Self {
            operand,
            pops,
            pushes,
            continues,
        }
    }

    /// Finds an opcode. Those of two bytes start with `0xFE`.
    pub(crate) fn find(code: u16) -> Option<Self> {
        let index = OPCODES
            .binary_search_by_key(&code, |(code, _)| *code)
            .ok()?;
        OPCODES.get(index).map(|(_, opcode)| *opcode)
    }
}

pub(crate) const LDARG_0: u16 = 0x02;
pub(crate) const LDNULL: u16 = 0x14;
pub(crate) const LDARG_3: u16 = 0x05;
pub(crate) const LDLOC_0: u16 = 0x06;
pub(crate) const LDLOC_3: u16 = 0x09;
pub(crate) const LDARG_S: u16 = 0x0e;
pub(crate) const LDARGA_S: u16 = 0x0f;
pub(crate) const LDLOC_S: u16 = 0x11;
pub(crate) const LDLOCA_S: u16 = 0x12;
pub(crate) const LDC_I4: u16 = 0x20;
pub(crate) const LDC_I8: u16 = 0x21;
pub(crate) const DUP: u16 = 0x25;
pub(crate) const POP: u16 = 0x26;
pub(crate) const JMP: u16 = 0x27;
pub(crate) const CALL: u16 = 0x28;
pub(crate) const CALLI: u16 = 0x29;
pub(crate) const RET: u16 = 0x2a;
pub(crate) const BR_S: u16 = 0x2b;
pub(crate) const BLT_UN_S: u16 = 0x37;
pub(crate) const BR: u16 = 0x38;
pub(crate) const BRTRUE: u16 = 0x3a;
pub(crate) const BNE_UN: u16 = 0x40;
pub(crate) const BLT_UN: u16 = 0x44;
pub(crate) const LDIND_I1: u16 = 0x46;
pub(crate) const LDIND_U1: u16 = 0x47;
pub(crate) const LDIND_I: u16 = 0x4d;
pub(crate) const LDIND_REF: u16 = 0x50;
pub(crate) const STIND_REF: u16 = 0x51;
pub(crate) const STIND_R8: u16 = 0x57;
pub(crate) const CALLVIRT: u16 = 0x6f;
pub(crate) const LDOBJ: u16 = 0x71;
pub(crate) const NEWOBJ: u16 = 0x73;
pub(crate) const CASTCLASS: u16 = 0x74;
pub(crate) const UNBOX: u16 = 0x79;
pub(crate) const LDFLD: u16 = 0x7b;
pub(crate) const LDFLDA: u16 = 0x7c;
pub(crate) const STFLD: u16 = 0x7d;
pub(crate) const LDSFLD: u16 = 0x7e;
pub(crate) const LDSFLDA: u16 = 0x7f;
pub(crate) const STSFLD: u16 = 0x80;
pub(crate) const STOBJ: u16 = 0x81;
pub(crate) const BOX: u16 = 0x8c;
pub(crate) const NEWARR: u16 = 0x8d;
pub(crate) const LDELEMA: u16 = 0x8f;
pub(crate) const LDELEM_I1: u16 = 0x90;
pub(crate) const LDELEM_REF: u16 = 0x9a;
pub(crate) const STELEM_I: u16 = 0x9b;
pub(crate) const STELEM_REF: u16 = 0xa2;
pub(crate) const LDELEM: u16 = 0xa3;
pub(crate) const STELEM: u16 = 0xa4;
pub(crate) const UNBOX_ANY: u16 = 0xa5;
pub(crate) const LDTOKEN: u16 = 0xd0;
pub(crate) const CONV_I: u16 = 0xd3;
pub(crate) const ADD: u16 = 0x58;
pub(crate) const LEAVE: u16 = 0xdd;
pub(crate) const LEAVE_S: u16 = 0xde;
pub(crate) const STIND_I: u16 = 0xdf;
pub(crate) const CONV_I4: u16 = 0x69;
pub(crate) const CONV_U: u16 = 0xe0;
pub(crate) const LDFTN: u16 = 0xfe06;
pub(crate) const LDVIRTFTN: u16 = 0xfe07;
pub(crate) const LDARG: u16 = 0xfe09;
pub(crate) const LDARGA: u16 = 0xfe0a;
pub(crate) const LDLOC: u16 = 0xfe0c;
pub(crate) const LDLOCA: u16 = 0xfe0d;
pub(crate) const STLOC: u16 = 0xfe0e;
pub(crate) const UNALIGNED: u16 = 0xfe12;
pub(crate) const VOLATILE: u16 = 0xfe13;
pub(crate) const TAIL: u16 = 0xfe14;
pub(crate) const INITOBJ: u16 = 0xfe15;
pub(crate) const CONSTRAINED: u16 = 0xfe16;
pub(crate) const SIZEOF: u16 = 0xfe1c;
pub(crate) const READONLY: u16 = 0xfe1e;

/// The opcode with a 4-byte target that does the same as a short branch.
pub(crate) const fn long_branch(code: u16) -> u16 {
    match code {
        BR_S..=BLT_UN_S => code.saturating_sub(BR_S).saturating_add(BR),
        LEAVE_S => LEAVE,
        _ => code,
    }
}

/// Generated from `opcode.def` of `dotnet/runtime`, sorted by code.
#[rustfmt::skip]
const OPCODES: &[(u16, Opcode)] = &[
    (0x0000, Opcode::new(Operand::None, 0, 0, true)), // nop
    (0x0001, Opcode::new(Operand::None, 0, 0, true)), // break
    (0x0002, Opcode::new(Operand::None, 0, 1, true)), // ldarg.0
    (0x0003, Opcode::new(Operand::None, 0, 1, true)), // ldarg.1
    (0x0004, Opcode::new(Operand::None, 0, 1, true)), // ldarg.2
    (0x0005, Opcode::new(Operand::None, 0, 1, true)), // ldarg.3
    (0x0006, Opcode::new(Operand::None, 0, 1, true)), // ldloc.0
    (0x0007, Opcode::new(Operand::None, 0, 1, true)), // ldloc.1
    (0x0008, Opcode::new(Operand::None, 0, 1, true)), // ldloc.2
    (0x0009, Opcode::new(Operand::None, 0, 1, true)), // ldloc.3
    (0x000a, Opcode::new(Operand::None, 1, 0, true)), // stloc.0
    (0x000b, Opcode::new(Operand::None, 1, 0, true)), // stloc.1
    (0x000c, Opcode::new(Operand::None, 1, 0, true)), // stloc.2
    (0x000d, Opcode::new(Operand::None, 1, 0, true)), // stloc.3
    (0x000e, Opcode::new(Operand::Byte, 0, 1, true)), // ldarg.s
    (0x000f, Opcode::new(Operand::Byte, 0, 1, true)), // ldarga.s
    (0x0010, Opcode::new(Operand::Byte, 1, 0, true)), // starg.s
    (0x0011, Opcode::new(Operand::Byte, 0, 1, true)), // ldloc.s
    (0x0012, Opcode::new(Operand::Byte, 0, 1, true)), // ldloca.s
    (0x0013, Opcode::new(Operand::Byte, 1, 0, true)), // stloc.s
    (0x0014, Opcode::new(Operand::None, 0, 1, true)), // ldnull
    (0x0015, Opcode::new(Operand::None, 0, 1, true)), // ldc.i4.m1
    (0x0016, Opcode::new(Operand::None, 0, 1, true)), // ldc.i4.0
    (0x0017, Opcode::new(Operand::None, 0, 1, true)), // ldc.i4.1
    (0x0018, Opcode::new(Operand::None, 0, 1, true)), // ldc.i4.2
    (0x0019, Opcode::new(Operand::None, 0, 1, true)), // ldc.i4.3
    (0x001a, Opcode::new(Operand::None, 0, 1, true)), // ldc.i4.4
    (0x001b, Opcode::new(Operand::None, 0, 1, true)), // ldc.i4.5
    (0x001c, Opcode::new(Operand::None, 0, 1, true)), // ldc.i4.6
    (0x001d, Opcode::new(Operand::None, 0, 1, true)), // ldc.i4.7
    (0x001e, Opcode::new(Operand::None, 0, 1, true)), // ldc.i4.8
    (0x001f, Opcode::new(Operand::Byte, 0, 1, true)), // ldc.i4.s
    (0x0020, Opcode::new(Operand::Int, 0, 1, true)), // ldc.i4
    (0x0021, Opcode::new(Operand::Long, 0, 1, true)), // ldc.i8
    (0x0022, Opcode::new(Operand::Int, 0, 1, true)), // ldc.r4
    (0x0023, Opcode::new(Operand::Long, 0, 1, true)), // ldc.r8
    (0x0025, Opcode::new(Operand::None, 1, 2, true)), // dup
    (0x0026, Opcode::new(Operand::None, 1, 0, true)), // pop
    (0x0027, Opcode::new(Operand::Token, 0, 0, true)), // jmp
    (0x0028, Opcode::new(Operand::Token, VARIABLE, VARIABLE, true)), // call
    (0x0029, Opcode::new(Operand::Token, VARIABLE, VARIABLE, true)), // calli
    (0x002a, Opcode::new(Operand::None, VARIABLE, 0, false)), // ret
    (0x002b, Opcode::new(Operand::ShortBranch, 0, 0, false)), // br.s
    (0x002c, Opcode::new(Operand::ShortBranch, 1, 0, false)), // brfalse.s
    (0x002d, Opcode::new(Operand::ShortBranch, 1, 0, false)), // brtrue.s
    (0x002e, Opcode::new(Operand::ShortBranch, 2, 0, false)), // beq.s
    (0x002f, Opcode::new(Operand::ShortBranch, 2, 0, false)), // bge.s
    (0x0030, Opcode::new(Operand::ShortBranch, 2, 0, false)), // bgt.s
    (0x0031, Opcode::new(Operand::ShortBranch, 2, 0, false)), // ble.s
    (0x0032, Opcode::new(Operand::ShortBranch, 2, 0, false)), // blt.s
    (0x0033, Opcode::new(Operand::ShortBranch, 2, 0, false)), // bne.un.s
    (0x0034, Opcode::new(Operand::ShortBranch, 2, 0, false)), // bge.un.s
    (0x0035, Opcode::new(Operand::ShortBranch, 2, 0, false)), // bgt.un.s
    (0x0036, Opcode::new(Operand::ShortBranch, 2, 0, false)), // ble.un.s
    (0x0037, Opcode::new(Operand::ShortBranch, 2, 0, false)), // blt.un.s
    (0x0038, Opcode::new(Operand::Branch, 0, 0, false)), // br
    (0x0039, Opcode::new(Operand::Branch, 1, 0, false)), // brfalse
    (0x003a, Opcode::new(Operand::Branch, 1, 0, false)), // brtrue
    (0x003b, Opcode::new(Operand::Branch, 2, 0, false)), // beq
    (0x003c, Opcode::new(Operand::Branch, 2, 0, false)), // bge
    (0x003d, Opcode::new(Operand::Branch, 2, 0, false)), // bgt
    (0x003e, Opcode::new(Operand::Branch, 2, 0, false)), // ble
    (0x003f, Opcode::new(Operand::Branch, 2, 0, false)), // blt
    (0x0040, Opcode::new(Operand::Branch, 2, 0, false)), // bne.un
    (0x0041, Opcode::new(Operand::Branch, 2, 0, false)), // bge.un
    (0x0042, Opcode::new(Operand::Branch, 2, 0, false)), // bgt.un
    (0x0043, Opcode::new(Operand::Branch, 2, 0, false)), // ble.un
    (0x0044, Opcode::new(Operand::Branch, 2, 0, false)), // blt.un
    (0x0045, Opcode::new(Operand::Switch, 1, 0, false)), // switch
    (0x0046, Opcode::new(Operand::None, 1, 1, true)), // ldind.i1
    (0x0047, Opcode::new(Operand::None, 1, 1, true)), // ldind.u1
    (0x0048, Opcode::new(Operand::None, 1, 1, true)), // ldind.i2
    (0x0049, Opcode::new(Operand::None, 1, 1, true)), // ldind.u2
    (0x004a, Opcode::new(Operand::None, 1, 1, true)), // ldind.i4
    (0x004b, Opcode::new(Operand::None, 1, 1, true)), // ldind.u4
    (0x004c, Opcode::new(Operand::None, 1, 1, true)), // ldind.i8
    (0x004d, Opcode::new(Operand::None, 1, 1, true)), // ldind.i
    (0x004e, Opcode::new(Operand::None, 1, 1, true)), // ldind.r4
    (0x004f, Opcode::new(Operand::None, 1, 1, true)), // ldind.r8
    (0x0050, Opcode::new(Operand::None, 1, 1, true)), // ldind.ref
    (0x0051, Opcode::new(Operand::None, 2, 0, true)), // stind.ref
    (0x0052, Opcode::new(Operand::None, 2, 0, true)), // stind.i1
    (0x0053, Opcode::new(Operand::None, 2, 0, true)), // stind.i2
    (0x0054, Opcode::new(Operand::None, 2, 0, true)), // stind.i4
    (0x0055, Opcode::new(Operand::None, 2, 0, true)), // stind.i8
    (0x0056, Opcode::new(Operand::None, 2, 0, true)), // stind.r4
    (0x0057, Opcode::new(Operand::None, 2, 0, true)), // stind.r8
    (0x0058, Opcode::new(Operand::None, 2, 1, true)), // add
    (0x0059, Opcode::new(Operand::None, 2, 1, true)), // sub
    (0x005a, Opcode::new(Operand::None, 2, 1, true)), // mul
    (0x005b, Opcode::new(Operand::None, 2, 1, true)), // div
    (0x005c, Opcode::new(Operand::None, 2, 1, true)), // div.un
    (0x005d, Opcode::new(Operand::None, 2, 1, true)), // rem
    (0x005e, Opcode::new(Operand::None, 2, 1, true)), // rem.un
    (0x005f, Opcode::new(Operand::None, 2, 1, true)), // and
    (0x0060, Opcode::new(Operand::None, 2, 1, true)), // or
    (0x0061, Opcode::new(Operand::None, 2, 1, true)), // xor
    (0x0062, Opcode::new(Operand::None, 2, 1, true)), // shl
    (0x0063, Opcode::new(Operand::None, 2, 1, true)), // shr
    (0x0064, Opcode::new(Operand::None, 2, 1, true)), // shr.un
    (0x0065, Opcode::new(Operand::None, 1, 1, true)), // neg
    (0x0066, Opcode::new(Operand::None, 1, 1, true)), // not
    (0x0067, Opcode::new(Operand::None, 1, 1, true)), // conv.i1
    (0x0068, Opcode::new(Operand::None, 1, 1, true)), // conv.i2
    (0x0069, Opcode::new(Operand::None, 1, 1, true)), // conv.i4
    (0x006a, Opcode::new(Operand::None, 1, 1, true)), // conv.i8
    (0x006b, Opcode::new(Operand::None, 1, 1, true)), // conv.r4
    (0x006c, Opcode::new(Operand::None, 1, 1, true)), // conv.r8
    (0x006d, Opcode::new(Operand::None, 1, 1, true)), // conv.u4
    (0x006e, Opcode::new(Operand::None, 1, 1, true)), // conv.u8
    (0x006f, Opcode::new(Operand::Token, VARIABLE, VARIABLE, true)), // callvirt
    (0x0070, Opcode::new(Operand::Token, 2, 0, true)), // cpobj
    (0x0071, Opcode::new(Operand::Token, 1, 1, true)), // ldobj
    (0x0072, Opcode::new(Operand::Token, 0, 1, true)), // ldstr
    (0x0073, Opcode::new(Operand::Token, VARIABLE, 1, true)), // newobj
    (0x0074, Opcode::new(Operand::Token, 1, 1, true)), // castclass
    (0x0075, Opcode::new(Operand::Token, 1, 1, true)), // isinst
    (0x0076, Opcode::new(Operand::None, 1, 1, true)), // conv.r.un
    (0x0079, Opcode::new(Operand::Token, 1, 1, true)), // unbox
    (0x007a, Opcode::new(Operand::None, 1, 0, false)), // throw
    (0x007b, Opcode::new(Operand::Token, 1, 1, true)), // ldfld
    (0x007c, Opcode::new(Operand::Token, 1, 1, true)), // ldflda
    (0x007d, Opcode::new(Operand::Token, 2, 0, true)), // stfld
    (0x007e, Opcode::new(Operand::Token, 0, 1, true)), // ldsfld
    (0x007f, Opcode::new(Operand::Token, 0, 1, true)), // ldsflda
    (0x0080, Opcode::new(Operand::Token, 1, 0, true)), // stsfld
    (0x0081, Opcode::new(Operand::Token, 2, 0, true)), // stobj
    (0x0082, Opcode::new(Operand::None, 1, 1, true)), // conv.ovf.i1.un
    (0x0083, Opcode::new(Operand::None, 1, 1, true)), // conv.ovf.i2.un
    (0x0084, Opcode::new(Operand::None, 1, 1, true)), // conv.ovf.i4.un
    (0x0085, Opcode::new(Operand::None, 1, 1, true)), // conv.ovf.i8.un
    (0x0086, Opcode::new(Operand::None, 1, 1, true)), // conv.ovf.u1.un
    (0x0087, Opcode::new(Operand::None, 1, 1, true)), // conv.ovf.u2.un
    (0x0088, Opcode::new(Operand::None, 1, 1, true)), // conv.ovf.u4.un
    (0x0089, Opcode::new(Operand::None, 1, 1, true)), // conv.ovf.u8.un
    (0x008a, Opcode::new(Operand::None, 1, 1, true)), // conv.ovf.i.un
    (0x008b, Opcode::new(Operand::None, 1, 1, true)), // conv.ovf.u.un
    (0x008c, Opcode::new(Operand::Token, 1, 1, true)), // box
    (0x008d, Opcode::new(Operand::Token, 1, 1, true)), // newarr
    (0x008e, Opcode::new(Operand::None, 1, 1, true)), // ldlen
    (0x008f, Opcode::new(Operand::Token, 2, 1, true)), // ldelema
    (0x0090, Opcode::new(Operand::None, 2, 1, true)), // ldelem.i1
    (0x0091, Opcode::new(Operand::None, 2, 1, true)), // ldelem.u1
    (0x0092, Opcode::new(Operand::None, 2, 1, true)), // ldelem.i2
    (0x0093, Opcode::new(Operand::None, 2, 1, true)), // ldelem.u2
    (0x0094, Opcode::new(Operand::None, 2, 1, true)), // ldelem.i4
    (0x0095, Opcode::new(Operand::None, 2, 1, true)), // ldelem.u4
    (0x0096, Opcode::new(Operand::None, 2, 1, true)), // ldelem.i8
    (0x0097, Opcode::new(Operand::None, 2, 1, true)), // ldelem.i
    (0x0098, Opcode::new(Operand::None, 2, 1, true)), // ldelem.r4
    (0x0099, Opcode::new(Operand::None, 2, 1, true)), // ldelem.r8
    (0x009a, Opcode::new(Operand::None, 2, 1, true)), // ldelem.ref
    (0x009b, Opcode::new(Operand::None, 3, 0, true)), // stelem.i
    (0x009c, Opcode::new(Operand::None, 3, 0, true)), // stelem.i1
    (0x009d, Opcode::new(Operand::None, 3, 0, true)), // stelem.i2
    (0x009e, Opcode::new(Operand::None, 3, 0, true)), // stelem.i4
    (0x009f, Opcode::new(Operand::None, 3, 0, true)), // stelem.i8
    (0x00a0, Opcode::new(Operand::None, 3, 0, true)), // stelem.r4
    (0x00a1, Opcode::new(Operand::None, 3, 0, true)), // stelem.r8
    (0x00a2, Opcode::new(Operand::None, 3, 0, true)), // stelem.ref
    (0x00a3, Opcode::new(Operand::Token, 2, 1, true)), // ldelem
    (0x00a4, Opcode::new(Operand::Token, 3, 0, true)), // stelem
    (0x00a5, Opcode::new(Operand::Token, 1, 1, true)), // unbox.any
    (0x00b3, Opcode::new(Operand::None, 1, 1, true)), // conv.ovf.i1
    (0x00b4, Opcode::new(Operand::None, 1, 1, true)), // conv.ovf.u1
    (0x00b5, Opcode::new(Operand::None, 1, 1, true)), // conv.ovf.i2
    (0x00b6, Opcode::new(Operand::None, 1, 1, true)), // conv.ovf.u2
    (0x00b7, Opcode::new(Operand::None, 1, 1, true)), // conv.ovf.i4
    (0x00b8, Opcode::new(Operand::None, 1, 1, true)), // conv.ovf.u4
    (0x00b9, Opcode::new(Operand::None, 1, 1, true)), // conv.ovf.i8
    (0x00ba, Opcode::new(Operand::None, 1, 1, true)), // conv.ovf.u8
    (0x00c2, Opcode::new(Operand::Token, 1, 1, true)), // refanyval
    (0x00c3, Opcode::new(Operand::None, 1, 1, true)), // ckfinite
    (0x00c6, Opcode::new(Operand::Token, 1, 1, true)), // mkrefany
    (0x00d0, Opcode::new(Operand::Token, 0, 1, true)), // ldtoken
    (0x00d1, Opcode::new(Operand::None, 1, 1, true)), // conv.u2
    (0x00d2, Opcode::new(Operand::None, 1, 1, true)), // conv.u1
    (0x00d3, Opcode::new(Operand::None, 1, 1, true)), // conv.i
    (0x00d4, Opcode::new(Operand::None, 1, 1, true)), // conv.ovf.i
    (0x00d5, Opcode::new(Operand::None, 1, 1, true)), // conv.ovf.u
    (0x00d6, Opcode::new(Operand::None, 2, 1, true)), // add.ovf
    (0x00d7, Opcode::new(Operand::None, 2, 1, true)), // add.ovf.un
    (0x00d8, Opcode::new(Operand::None, 2, 1, true)), // mul.ovf
    (0x00d9, Opcode::new(Operand::None, 2, 1, true)), // mul.ovf.un
    (0x00da, Opcode::new(Operand::None, 2, 1, true)), // sub.ovf
    (0x00db, Opcode::new(Operand::None, 2, 1, true)), // sub.ovf.un
    (0x00dc, Opcode::new(Operand::None, 0, 0, false)), // endfinally
    (0x00dd, Opcode::new(Operand::Branch, 0, 0, false)), // leave
    (0x00de, Opcode::new(Operand::ShortBranch, 0, 0, false)), // leave.s
    (0x00df, Opcode::new(Operand::None, 2, 0, true)), // stind.i
    (0x00e0, Opcode::new(Operand::None, 1, 1, true)), // conv.u
    (0xfe00, Opcode::new(Operand::None, 0, 1, true)), // arglist
    (0xfe01, Opcode::new(Operand::None, 2, 1, true)), // ceq
    (0xfe02, Opcode::new(Operand::None, 2, 1, true)), // cgt
    (0xfe03, Opcode::new(Operand::None, 2, 1, true)), // cgt.un
    (0xfe04, Opcode::new(Operand::None, 2, 1, true)), // clt
    (0xfe05, Opcode::new(Operand::None, 2, 1, true)), // clt.un
    (0xfe06, Opcode::new(Operand::Token, 0, 1, true)), // ldftn
    (0xfe07, Opcode::new(Operand::Token, 1, 1, true)), // ldvirtftn
    (0xfe09, Opcode::new(Operand::Short, 0, 1, true)), // ldarg
    (0xfe0a, Opcode::new(Operand::Short, 0, 1, true)), // ldarga
    (0xfe0b, Opcode::new(Operand::Short, 1, 0, true)), // starg
    (0xfe0c, Opcode::new(Operand::Short, 0, 1, true)), // ldloc
    (0xfe0d, Opcode::new(Operand::Short, 0, 1, true)), // ldloca
    (0xfe0e, Opcode::new(Operand::Short, 1, 0, true)), // stloc
    (0xfe0f, Opcode::new(Operand::None, 1, 1, true)), // localloc
    (0xfe11, Opcode::new(Operand::None, 1, 0, false)), // endfilter
    (0xfe12, Opcode::new(Operand::Byte, 0, 0, true)), // unaligned.
    (0xfe13, Opcode::new(Operand::None, 0, 0, true)), // volatile.
    (0xfe14, Opcode::new(Operand::None, 0, 0, true)), // tail.
    (0xfe15, Opcode::new(Operand::Token, 1, 0, true)), // initobj
    (0xfe16, Opcode::new(Operand::Token, 0, 0, true)), // constrained.
    (0xfe17, Opcode::new(Operand::None, 3, 0, true)), // cpblk
    (0xfe18, Opcode::new(Operand::None, 3, 0, true)), // initblk
    (0xfe1a, Opcode::new(Operand::None, 0, 0, false)), // rethrow
    (0xfe1c, Opcode::new(Operand::Token, 0, 1, true)), // sizeof
    (0xfe1d, Opcode::new(Operand::None, 1, 1, true)), // refanytype
    (0xfe1e, Opcode::new(Operand::None, 0, 0, true)), // readonly.
];

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_table_is_sorted() {
        assert!(OPCODES.is_sorted_by_key(|(code, _)| *code));
    }

    #[test]
    fn short_branches_become_long() {
        assert_eq!(long_branch(BR_S), BR);
        assert_eq!(long_branch(BLT_UN_S), 0x44);
        assert_eq!(long_branch(LEAVE_S), LEAVE);
        assert_eq!(long_branch(RET), RET);
    }
}
