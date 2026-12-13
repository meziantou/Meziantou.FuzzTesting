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

    // String and memory comparisons. Operands are stored as bytes (UTF-8 for strings), truncated to CmpLogEntry.MaxOperandLength (128) bytes.
    StringEquals = 40,
    StringStartsWith = 41,
    StringEndsWith = 42,
    StringContains = 43,
    StringIndexOf = 44,
    StringCompare = 45,

    /// <summary>
    /// A regular expression test (<c>Regex.IsMatch</c>, <c>Regex.Match</c>). The operands are an edit of the input that
    /// flips the result: operand1 is a part of the input, operand2 its replacement. The result is the one of the test.
    /// </summary>
    RegexMatch = 46,

    /// <summary>
    /// A lookup of a key that failed (dictionary, set, list, enum): operand1 is the key, operand2 a key of the
    /// collection. The operands are strings or integers.
    /// </summary>
    KeyLookup = 47,

    /// <summary>A parse that failed (dates, GUIDs, numbers…): an edit of the input (as <see cref="RegexMatch"/>) that parses.</summary>
    Parse = 48,

    /// <summary>A lookup of a JSON property name: operand1 is the name in the input, operand2 the expected name.</summary>
    JsonProperty = 49,
    MemoryEquals = 50,
    MemoryStartsWith = 51,
    MemoryEndsWith = 52,
    MemoryIndexOf = 53,

    /// <summary>
    /// A comparison of values that have no integer operands (dates, GUIDs, versions, decimals...), written as they may be
    /// in the input: operand1 is a value, operand2 a value that changes the result of the comparison. Floating-point
    /// numbers are also recorded as integers: their bits.
    /// </summary>
    Value = 54,
}
