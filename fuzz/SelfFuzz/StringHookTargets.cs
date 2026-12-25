using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Meziantou.FuzzTesting;
using Meziantou.FuzzTesting.Runtime;

namespace SelfFuzz;

#pragma warning disable CA1304, CA1307, CA1309, CA1310, MA0001, MA0002, MA0006, MA0011, MA0021, MA0074 // The methods without a comparison are hooked too

public static class StringHookTargets
{
    /// <summary>The hooks of the string methods do what the methods do, with null strings and invalid arguments too.</summary>
    [FuzzTarget(MaxLength = 128)]
    [FuzzSeedSource(nameof(RandomInputs.Small), MemberType = typeof(RandomInputs))]
    [FuzzSeed("\0\u0004\0\u0003\0Hello\\ ell")]
    public static void Strings(FuzzInput input)
    {
        var flags = input.ReadByte();
        var comparison = (StringComparison)(input.ReadByte() % 7); // 6 is invalid
        var start = (int)input.ReadSByte();
        var count = (int)input.ReadSByte();
        var options = (CompareOptions)input.ReadByte();
        var a = ReadString(input, isNull: (flags & 7) == 7);
        var b = ReadString(input, isNull: (flags & 0x38) == 0x38);
        var ignoreCase = (flags & 0x40) != 0;

        HookAssert.Same("Equals", () => string.Equals(a, b), site => CmpLog.StringEquals(a, b, site));
        HookAssert.Same("!=", () => a != b, site => CmpLog.StringNotEquals(a, b, site));
        HookAssert.Same("Equals", () => string.Equals(a, b, comparison), site => CmpLog.StringEqualsComparison(a, b, comparison, site));
        HookAssert.Same("Equals", () => a!.Equals(b), site => CmpLog.StringInstanceEquals(a!, b, site));
        HookAssert.Same("Equals", () => a!.Equals(b, comparison), site => CmpLog.StringInstanceEqualsComparison(a!, b, comparison, site));
        HookAssert.Same("StartsWith", () => a!.StartsWith(b!), site => CmpLog.StringStartsWith(a!, b!, site));
        HookAssert.Same("StartsWith", () => a!.StartsWith(b!, comparison), site => CmpLog.StringStartsWithComparison(a!, b!, comparison, site));
        HookAssert.Same("EndsWith", () => a!.EndsWith(b!), site => CmpLog.StringEndsWith(a!, b!, site));
        HookAssert.Same("EndsWith", () => a!.EndsWith(b!, comparison), site => CmpLog.StringEndsWithComparison(a!, b!, comparison, site));
        HookAssert.Same("Contains", () => a!.Contains(b!), site => CmpLog.StringContains(a!, b!, site));
        HookAssert.Same("Contains", () => a!.Contains(b!, comparison), site => CmpLog.StringContainsComparison(a!, b!, comparison, site));
        HookAssert.Same("Compare", () => string.Compare(a, b), site => CmpLog.StringCompare(a, b, site));
        HookAssert.Same("Compare", () => string.Compare(a, b, comparison), site => CmpLog.StringCompareComparison(a, b, comparison, site));
        HookAssert.Same("Compare", () => string.Compare(a, b, ignoreCase), site => CmpLog.StringCompareIgnoreCase(a, b, ignoreCase, site));
        HookAssert.Same("Compare", () => string.Compare(a, b, CultureInfo.InvariantCulture, options), site => CmpLog.StringCompareCultureOptions(a, b, CultureInfo.InvariantCulture, options, site));
        HookAssert.Same("CompareOrdinal", () => string.CompareOrdinal(a, b), site => CmpLog.StringCompareOrdinal(a, b, site));
        HookAssert.Same("CompareTo", () => a!.CompareTo(b), site => CmpLog.StringCompareTo(a!, b, site));
        HookAssert.Same("Compare", () => string.Compare(a, start, b, start, count), site => CmpLog.StringCompareParts(a, start, b, start, count, site));
        HookAssert.Same("Compare", () => string.Compare(a, start, b, 0, count, ignoreCase), site => CmpLog.StringComparePartsIgnoreCase(a, start, b, 0, count, ignoreCase, site));
        HookAssert.Same("Compare", () => string.Compare(a, start, b, 0, count, comparison), site => CmpLog.StringComparePartsComparison(a, start, b, 0, count, comparison, site));
        HookAssert.Same("CompareOrdinal", () => string.CompareOrdinal(a, 0, b, start, count), site => CmpLog.StringCompareOrdinalParts(a, 0, b, start, count, site));
        HookAssert.Same("IndexOf", () => a!.IndexOf(b!), site => CmpLog.StringIndexOf(a!, b!, site));
        HookAssert.Same("IndexOf", () => a!.IndexOf(b!, comparison), site => CmpLog.StringIndexOfComparison(a!, b!, comparison, site));
        HookAssert.Same("IndexOf", () => a!.IndexOf(b!, start), site => CmpLog.StringIndexOfStart(a!, b!, start, site));
        HookAssert.Same("IndexOf", () => a!.IndexOf(b!, start, comparison), site => CmpLog.StringIndexOfStartComparison(a!, b!, start, comparison, site));
        HookAssert.Same("IndexOf", () => a!.IndexOf(b!, start, count), site => CmpLog.StringIndexOfStartCount(a!, b!, start, count, site));
        HookAssert.Same("IndexOf", () => a!.IndexOf(b!, start, count, comparison), site => CmpLog.StringIndexOfStartCountComparison(a!, b!, start, count, comparison, site));
        HookAssert.Same("LastIndexOf", () => a!.LastIndexOf(b!), site => CmpLog.StringLastIndexOf(a!, b!, site));
        HookAssert.Same("LastIndexOf", () => a!.LastIndexOf(b!, comparison), site => CmpLog.StringLastIndexOfComparison(a!, b!, comparison, site));
        HookAssert.Same("LastIndexOf", () => a!.LastIndexOf(b!, start), site => CmpLog.StringLastIndexOfStart(a!, b!, start, site));
        HookAssert.Same("LastIndexOf", () => a!.LastIndexOf(b!, start, comparison), site => CmpLog.StringLastIndexOfStartComparison(a!, b!, start, comparison, site));

        var comparer = ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Create(CultureInfo.InvariantCulture, options: default);
        HookAssert.Same("StringComparer.Equals", () => comparer.Equals(a, b), site => CmpLog.StringComparerEquals(comparer, a, b, site));
        HookAssert.Same("StringComparer.Compare", () => comparer.Compare(a, b), site => CmpLog.StringComparerCompare(comparer, a, b, site));
    }

    /// <summary>The hooks of the span methods do what the methods do.</summary>
    [FuzzTarget(MaxLength = 128)]
    [FuzzSeedSource(nameof(RandomInputs.Small), MemberType = typeof(RandomInputs))]
    [FuzzSeed("\u0004Hello\\ ell")]
    public static void Spans(FuzzInput input)
    {
        var comparison = (StringComparison)(input.ReadByte() % 7); // 6 is invalid
        var a = input.ReadVariableLengthBytes();
        var b = input.ReadVariableLengthBytes();

        HookAssert.Same("SequenceEqual", () => a.AsSpan().SequenceEqual(b), site => CmpLog.BytesSequenceEqual(a, b, site));
        HookAssert.Same("StartsWith", () => a.AsSpan().StartsWith(b), site => CmpLog.BytesStartsWith(a, b, site));
        HookAssert.Same("EndsWith", () => a.AsSpan().EndsWith(b), site => CmpLog.BytesEndsWith(a, b, site));
        HookAssert.Same("IndexOf", () => a.AsSpan().IndexOf(b), site => CmpLog.BytesIndexOf(a, b, site));
        HookAssert.Same("LastIndexOf", () => a.AsSpan().LastIndexOf(b), site => CmpLog.BytesLastIndexOf(a, b, site));
        HookAssert.Same("SequenceCompareTo", () => a.AsSpan().SequenceCompareTo(b), site => CmpLog.BytesSequenceCompareTo(a, b, site));
        HookAssert.Same("FixedTimeEquals", () => CryptographicOperations.FixedTimeEquals(a, b), site => CmpLog.BytesFixedTimeEquals(a, b, site));
        HookAssert.Same("Enumerable.SequenceEqual", () => Enumerable.SequenceEqual(a, b), site => CmpLog.EnumerableBytesSequenceEqual(a, b, site));

        var c = ToChars(a);
        var d = ToChars(b);
        HookAssert.Same("SequenceEqual", () => c.AsSpan().SequenceEqual(d), site => CmpLog.CharsSequenceEqual(c, d, site));
        HookAssert.Same("StartsWith", () => c.AsSpan().StartsWith(d), site => CmpLog.CharsStartsWith(c, d, site));
        HookAssert.Same("EndsWith", () => c.AsSpan().EndsWith(d), site => CmpLog.CharsEndsWith(c, d, site));
        HookAssert.Same("IndexOf", () => c.AsSpan().IndexOf(d), site => CmpLog.CharsIndexOf(c, d, site));
        HookAssert.Same("LastIndexOf", () => c.AsSpan().LastIndexOf(d), site => CmpLog.CharsLastIndexOf(c, d, site));
        HookAssert.Same("SequenceCompareTo", () => c.AsSpan().SequenceCompareTo(d), site => CmpLog.CharsSequenceCompareTo(c, d, site));
        HookAssert.Same("Equals", () => c.AsSpan().Equals(d, comparison), site => CmpLog.CharsEqualsComparison(c, d, comparison, site));
        HookAssert.Same("StartsWith", () => c.AsSpan().StartsWith(d, comparison), site => CmpLog.CharsStartsWithComparison(c, d, comparison, site));
        HookAssert.Same("EndsWith", () => c.AsSpan().EndsWith(d, comparison), site => CmpLog.CharsEndsWithComparison(c, d, comparison, site));
        HookAssert.Same("Contains", () => c.AsSpan().Contains(d, comparison), site => CmpLog.CharsContainsComparison(c, d, comparison, site));
        HookAssert.Same("IndexOf", () => c.AsSpan().IndexOf(d, comparison), site => CmpLog.CharsIndexOfComparison(c, d, comparison, site));
        HookAssert.Same("CompareTo", () => c.AsSpan().CompareTo(d, comparison), site => CmpLog.CharsCompareToComparison(c, d, comparison, site));
    }

    private static string? ReadString(FuzzInput input, bool isNull)
    {
        var value = input.ReadString(encoding: LosslessUtf8Encoding.Instance);
        return isNull ? null : value;
    }

    private static string ToChars(byte[] data) => data.Length % 2 == 0 ? new string(MemoryMarshal.Cast<byte, char>(data)) : System.Text.Encoding.Latin1.GetString(data);
}
