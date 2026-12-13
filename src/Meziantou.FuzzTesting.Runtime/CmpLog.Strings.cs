using System.Globalization;

namespace Meziantou.FuzzTesting.Runtime;

// More overloads of the string and span comparisons, and the string comparers
public static partial class CmpLog
{
    public static int StringCompareIgnoreCase(string? a, string? b, bool ignoreCase, int site)
    {
        var result = string.Compare(a, b, ignoreCase);
        String(a, b, site, CmpKind.StringCompare, result == 0, ignoreCase ? StringComparison.CurrentCultureIgnoreCase : StringComparison.CurrentCulture);
        return result;
    }

    public static int StringCompareCultureOptions(string? a, string? b, CultureInfo? culture, CompareOptions options, int site)
    {
        var result = string.Compare(a, b, culture, options);
        String(a, b, site, CmpKind.StringCompare, result == 0, IgnoresCase(options) ? StringComparison.CurrentCultureIgnoreCase : StringComparison.CurrentCulture);
        return result;
    }

    public static int StringIndexOfStart(string a, string b, int startIndex, int site)
    {
        var result = a.IndexOf(b, startIndex);
        String(a, b, site, CmpKind.StringIndexOf, result >= 0, StringComparison.CurrentCulture);
        return result;
    }

    public static int StringLastIndexOf(string a, string b, int site)
    {
        var result = a.LastIndexOf(b);
        String(a, b, site, CmpKind.StringIndexOf, result >= 0, StringComparison.CurrentCulture);
        return result;
    }

    public static int StringLastIndexOfComparison(string a, string b, StringComparison comparison, int site)
    {
        var result = a.LastIndexOf(b, comparison);
        String(a, b, site, CmpKind.StringIndexOf, result >= 0, comparison);
        return result;
    }

    // Spans of chars

    public static bool CharsEndsWith(ReadOnlySpan<char> a, ReadOnlySpan<char> b, int site)
    {
        var result = a.EndsWith(b);
        String(a, b, site, CmpKind.StringEndsWith, result);
        return result;
    }

    public static bool CharsEndsWithSpan(Span<char> a, ReadOnlySpan<char> b, int site) => CharsEndsWith(a, b, site);

    public static bool CharsStartsWithSpan(Span<char> a, ReadOnlySpan<char> b, int site) => CharsStartsWith(a, b, site);

    public static int CharsIndexOf(ReadOnlySpan<char> a, ReadOnlySpan<char> b, int site)
    {
        var result = a.IndexOf(b);
        String(a, b, site, CmpKind.StringIndexOf, result >= 0);
        return result;
    }

    public static int CharsIndexOfSpan(Span<char> a, ReadOnlySpan<char> b, int site) => CharsIndexOf(a, b, site);

    public static int CharsSequenceCompareTo(ReadOnlySpan<char> a, ReadOnlySpan<char> b, int site)
    {
        var result = a.SequenceCompareTo(b);
        String(a, b, site, CmpKind.StringCompare, result == 0);
        return result;
    }

    public static bool CharsEndsWithComparison(ReadOnlySpan<char> a, ReadOnlySpan<char> b, StringComparison comparison, int site)
    {
        var result = a.EndsWith(b, comparison);
        String(a, b, site, CmpKind.StringEndsWith, result, comparison);
        return result;
    }

    public static bool CharsContainsComparison(ReadOnlySpan<char> a, ReadOnlySpan<char> b, StringComparison comparison, int site)
    {
        var result = a.Contains(b, comparison);
        String(a, b, site, CmpKind.StringContains, result, comparison);
        return result;
    }

    public static int CharsIndexOfComparison(ReadOnlySpan<char> a, ReadOnlySpan<char> b, StringComparison comparison, int site)
    {
        var result = a.IndexOf(b, comparison);
        String(a, b, site, CmpKind.StringIndexOf, result >= 0, comparison);
        return result;
    }

    public static int BytesSequenceCompareTo(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b, int site)
    {
        var result = a.SequenceCompareTo(b);
        Memory(a, b, site, CmpKind.MemoryEquals, result == 0);
        return result;
    }

    // Comparers

    public static bool StringComparerEquals(StringComparer comparer, string? x, string? y, int site)
    {
        var result = comparer.Equals(x, y);
        String(x, y, site, CmpKind.StringEquals, result, GetComparison(comparer));
        return result;
    }

    public static int StringComparerCompare(StringComparer comparer, string? x, string? y, int site)
    {
        var result = comparer.Compare(x, y);
        String(x, y, site, CmpKind.StringCompare, result == 0, GetComparison(comparer));
        return result;
    }

    public static bool EqualityComparerInterfaceEquals<T>(IEqualityComparer<T> comparer, T? x, T? y, int site)
    {
        var result = comparer.Equals(x, y);
        if (IsEnabled && (x is string or null) && (y is string or null))
        {
            String(x as string, y as string, site, CmpKind.StringEquals, result, comparer is StringComparer stringComparer ? GetComparison(stringComparer) : StringComparison.Ordinal);
        }

        return result;
    }

    public static bool EqualityComparerEquals<T>(EqualityComparer<T> comparer, T? x, T? y, int site)
    {
        var result = comparer.Equals(x, y);
        if (IsEnabled && (x is string or null) && (y is string or null))
        {
            String(x as string, y as string, site, CmpKind.StringEquals, result);
        }

        return result;
    }

    private static bool IgnoresCase(CompareOptions options) => (options & (CompareOptions.IgnoreCase | CompareOptions.OrdinalIgnoreCase)) != CompareOptions.None;

    private static StringComparison GetComparison(StringComparer comparer)
    {
        if (ReferenceEquals(comparer, StringComparer.OrdinalIgnoreCase) || ReferenceEquals(comparer, StringComparer.InvariantCultureIgnoreCase) || ReferenceEquals(comparer, StringComparer.CurrentCultureIgnoreCase))
            return StringComparison.OrdinalIgnoreCase;

        return StringComparison.Ordinal;
    }

    // Parts of strings

    public static int StringCompareParts(string? strA, int indexA, string? strB, int indexB, int length, int site)
    {
        var result = string.Compare(strA, indexA, strB, indexB, length);
        RecordParts(strA, indexA, strB, indexB, length, result, StringComparison.CurrentCulture, site);
        return result;
    }

    public static int StringComparePartsIgnoreCase(string? strA, int indexA, string? strB, int indexB, int length, bool ignoreCase, int site)
    {
        var result = string.Compare(strA, indexA, strB, indexB, length, ignoreCase);
        RecordParts(strA, indexA, strB, indexB, length, result, ignoreCase ? StringComparison.CurrentCultureIgnoreCase : StringComparison.CurrentCulture, site);
        return result;
    }

    public static int StringComparePartsComparison(string? strA, int indexA, string? strB, int indexB, int length, StringComparison comparisonType, int site)
    {
        var result = string.Compare(strA, indexA, strB, indexB, length, comparisonType);
        RecordParts(strA, indexA, strB, indexB, length, result, comparisonType, site);
        return result;
    }

    public static int StringCompareOrdinalParts(string? strA, int indexA, string? strB, int indexB, int length, int site)
    {
        var result = string.CompareOrdinal(strA, indexA, strB, indexB, length);
        RecordParts(strA, indexA, strB, indexB, length, result, StringComparison.Ordinal, site);
        return result;
    }

    // Called after the original method, that validates the arguments
    private static void RecordParts(string? a, int indexA, string? b, int indexB, int length, int result, StringComparison comparison, int site)
    {
        if (CanRecord(site))
        {
            String(Part(a, indexA, length), Part(b, indexB, length), site, CmpKind.StringCompare, result == 0, comparison);
        }

        static ReadOnlySpan<char> Part(string? value, int index, int length)
        {
            if (value is null || index < 0 || index > value.Length || length < 0)
                return default;

            return value.AsSpan(index, Math.Min(length, value.Length - index));
        }
    }

    public static int StringIndexOfStartComparison(string a, string b, int startIndex, StringComparison comparison, int site)
    {
        var result = a.IndexOf(b, startIndex, comparison);
        String(a, b, site, CmpKind.StringIndexOf, result >= 0, comparison);
        return result;
    }

    public static int StringIndexOfStartCount(string a, string b, int startIndex, int count, int site)
    {
        var result = a.IndexOf(b, startIndex, count);
        String(a, b, site, CmpKind.StringIndexOf, result >= 0, StringComparison.CurrentCulture);
        return result;
    }

    public static int StringIndexOfStartCountComparison(string a, string b, int startIndex, int count, StringComparison comparison, int site)
    {
        var result = a.IndexOf(b, startIndex, count, comparison);
        String(a, b, site, CmpKind.StringIndexOf, result >= 0, comparison);
        return result;
    }

    public static int StringLastIndexOfStart(string a, string b, int startIndex, int site)
    {
        var result = a.LastIndexOf(b, startIndex);
        String(a, b, site, CmpKind.StringIndexOf, result >= 0, StringComparison.CurrentCulture);
        return result;
    }

    public static int StringLastIndexOfStartComparison(string a, string b, int startIndex, StringComparison comparison, int site)
    {
        var result = a.LastIndexOf(b, startIndex, comparison);
        String(a, b, site, CmpKind.StringIndexOf, result >= 0, comparison);
        return result;
    }

    // More spans

    public static int CharsLastIndexOf(ReadOnlySpan<char> a, ReadOnlySpan<char> b, int site)
    {
        var result = a.LastIndexOf(b);
        String(a, b, site, CmpKind.StringIndexOf, result >= 0);
        return result;
    }

    public static int BytesLastIndexOf(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b, int site)
    {
        var result = a.LastIndexOf(b);
        Memory(a, b, site, CmpKind.MemoryIndexOf, result >= 0);
        return result;
    }

    public static int CharsCompareToComparison(ReadOnlySpan<char> a, ReadOnlySpan<char> b, StringComparison comparison, int site)
    {
        var result = a.CompareTo(b, comparison);
        String(a, b, site, CmpKind.StringCompare, result == 0, comparison);
        return result;
    }

    public static bool BytesFixedTimeEquals(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right, int site)
    {
        var result = System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(left, right);
        Memory(left, right, site, CmpKind.MemoryEquals, result);
        return result;
    }
}
