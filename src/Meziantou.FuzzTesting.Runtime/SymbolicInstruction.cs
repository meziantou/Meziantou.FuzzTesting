namespace Meziantou.FuzzTesting.Runtime;

/// <summary>The IL instruction replaced by a call to a <see cref="Symbolic"/> hook.</summary>
public enum SymbolicInstruction
{
    Add,
    AddOvf,
    AddOvfUn,
    Sub,
    SubOvf,
    SubOvfUn,
    Mul,
    MulOvf,
    MulOvfUn,
    Div,
    DivUn,
    Rem,
    RemUn,
    And,
    Or,
    Xor,

    Shl,
    Shr,
    ShrUn,

    Neg,
    Not,

    Ceq,
    Cgt,
    CgtUn,
    Clt,
    CltUn,

    Beq,
    BneUn,
    Blt,
    BltUn,
    Ble,
    BleUn,
    Bgt,
    BgtUn,
    Bge,
    BgeUn,

    ConvI1,
    ConvU1,
    ConvI2,
    ConvU2,
    ConvI4,
    ConvU4,
    ConvI8,
    ConvU8,
    ConvOvfI1,
    ConvOvfU1,
    ConvOvfI2,
    ConvOvfU2,
    ConvOvfI4,
    ConvOvfU4,
    ConvOvfI8,
    ConvOvfU8,
    ConvOvfI1Un,
    ConvOvfU1Un,
    ConvOvfI2Un,
    ConvOvfU2Un,
    ConvOvfI4Un,
    ConvOvfU4Un,
    ConvOvfI8Un,
    ConvOvfU8Un,

    LdelemI1,
    LdelemU1,
    LdelemI2,
    LdelemU2,
    LdelemI4,
    LdelemU4,
    LdelemI8,
    StelemI1,
    StelemI2,
    StelemI4,
    StelemI8,

    LdindI1,
    LdindU1,
    LdindI2,
    LdindU2,
    LdindI4,
    LdindU4,
}

/// <summary>A <c>char</c> predicate modeled by <see cref="Symbolic.CharPredicate"/>.</summary>
public enum SymbolicCharPredicate
{
    IsAsciiDigit,
    IsAsciiLetter,
    IsAsciiLetterLower,
    IsAsciiLetterUpper,
    IsAsciiLetterOrDigit,
    IsAsciiHexDigit,
    IsDigit,
    IsLetter,
    IsLetterOrDigit,
    IsLower,
    IsUpper,
    IsWhiteSpace,
    IsAsciiHexDigitLower,
    IsAsciiHexDigitUpper,
    IsControl,
}

/// <summary>The <see cref="Math"/> methods modeled for concolic execution (see <see cref="Symbolic.Math32"/>).</summary>
public enum SymbolicMathFunction
{
    Min,
    Max,
    MinUnsigned,
    MaxUnsigned,
}
