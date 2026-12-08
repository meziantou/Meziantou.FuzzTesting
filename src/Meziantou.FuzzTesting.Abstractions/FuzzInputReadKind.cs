namespace Meziantou.FuzzTesting;

/// <summary>The kind of value read from a <see cref="FuzzInput"/>.</summary>
public enum FuzzInputReadKind : byte
{
    Unknown = 0,
    Boolean,
    SByte,
    Byte,
    Int16,
    UInt16,
    Int32,
    UInt32,
    Int64,
    UInt64,
    Int128,
    UInt128,
    Half,
    Single,
    Double,
    Decimal,
    Char,
    Guid,
    DateTime,
    DateTimeOffset,
    TimeSpan,

    /// <summary>An integer constrained to [Minimum, Maximum].</summary>
    IntegerInRange,

    /// <summary>An enum value, stored as an index in [Minimum, Maximum] into the defined values.</summary>
    Enum,

    /// <summary>An index in [Minimum, Maximum] into a list of choices.</summary>
    Choice,

    /// <summary>A length prefix (e.g. for collections), in [Minimum, Maximum].</summary>
    Length,

    /// <summary>A fixed number of bytes.</summary>
    Bytes,

    /// <summary>Bytes using the variable-length encoding (terminated by <c>\</c> followed by a byte other than <c>\</c>).</summary>
    VariableLengthBytes,

    /// <summary>A string using the variable-length encoding.</summary>
    String,

    /// <summary>All the remaining bytes.</summary>
    RemainingBytes,

    /// <summary>All the remaining bytes, decoded as a string.</summary>
    RemainingString,

    /// <summary>
    /// A <see cref="FlagsAttribute"/> enum value, stored as a bit mask in [Minimum, Maximum] (Minimum is 0, Maximum is 2^n - 1, or -1 for 64 bits)
    /// where bit i selects the i-th distinct non-zero defined value. The value is the bitwise OR of the selected values.
    /// </summary>
    FlagsEnum,
}
