namespace Meziantou.FuzzTesting.Runtime;

/// <summary>The kind of comparison recorded in the cmp log.</summary>
public enum CmpKind : byte
{
    Unknown = 0,

    // Integer comparisons. The result is "operand1 op operand2".
    Equal = 1,
    NotEqual = 2,
    LessThan = 3,
    LessThanOrEqual = 4,
    GreaterThan = 5,
    GreaterThanOrEqual = 6,
    LessThanUnsigned = 7,
    LessThanOrEqualUnsigned = 8,
    GreaterThanUnsigned = 9,
    GreaterThanOrEqualUnsigned = 10,

    /// <summary>A switch: operand1 is the value, operand2 the number of cases.</summary>
    Switch = 20,

    // String and memory comparisons. Operands are stored as bytes (UTF-8 for strings), truncated to 32 bytes.
    StringEquals = 40,
    StringStartsWith = 41,
    StringEndsWith = 42,
    StringContains = 43,
    StringIndexOf = 44,
    StringCompare = 45,
    MemoryEquals = 50,
    MemoryStartsWith = 51,
    MemoryEndsWith = 52,
    MemoryIndexOf = 53,
}
