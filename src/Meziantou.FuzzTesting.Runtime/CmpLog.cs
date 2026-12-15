using System.ComponentModel;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Unicode;

namespace Meziantou.FuzzTesting.Runtime;

/// <summary>
/// Comparison hooks called by instrumented code. Integer hooks only record the comparison;
/// the other hooks replace a call to a comparison method: they call the original method and record its operands.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static unsafe partial class CmpLog
{
    /// <summary><see langword="true"/> when comparisons are currently recorded.</summary>
    public static bool IsEnabled => FuzzRuntime.CmpLogTable->Enabled != 0;

    // Integer comparisons

    public static void Compare4(int operand1, int operand2, int site, int kind)
    {
        if (FuzzRuntime.ValueProfileEnabled)
        {
            ValueProfile(site, (uint)operand1 ^ (uint)operand2, operand1 == operand2 ? operand1 : 0);
        }

        var entry = Allocate(site);
        if (entry is null)
            return;

        var cmpKind = (CmpKind)kind;
        SetIntegers(entry, site, cmpKind, operand1, operand2, 4, Evaluate(cmpKind, operand1, operand2, (uint)operand1, (uint)operand2));
    }

    public static void Compare8(long operand1, long operand2, int site, int kind)
    {
        if (FuzzRuntime.ValueProfileEnabled)
        {
            ValueProfile(site, (ulong)operand1 ^ (ulong)operand2, operand1 == operand2 ? (int)operand1 : 0);
        }

        var entry = Allocate(site);
        if (entry is null)
            return;

        var cmpKind = (CmpKind)kind;
        SetIntegers(entry, site, cmpKind, operand1, operand2, 8, Evaluate(cmpKind, operand1, operand2, (ulong)operand1, (ulong)operand2));
    }

    public static void CompareNative(nint operand1, nint operand2, int site, int kind) => Compare8(operand1, operand2, site, kind);

    /// <summary>Records a switch on <paramref name="value"/> with <paramref name="caseCount"/> cases (0 to caseCount - 1).</summary>
    public static void Switch(int value, int caseCount, int site)
    {
        var entry = Allocate(site);
        if (entry is null)
            return;

        SetIntegers(entry, site, CmpKind.Switch, value, caseCount, 4, (uint)value < (uint)caseCount);
    }

    /// <summary>Records a comparison of two byte sequences.</summary>
    public static void Memory(ReadOnlySpan<byte> operand1, ReadOnlySpan<byte> operand2, int site, CmpKind kind, bool result)
    {
        if (FuzzRuntime.ValueProfileEnabled && HasPrefixProfile(kind))
        {
            PrefixProfile(site, operand1.CommonPrefixLength(operand2));
        }

        var entry = Allocate(site);
        if (entry is null)
            return;

        entry->Site = site;
        entry->Kind = kind;
        entry->IntegerSize = 0;
        entry->Result = result ? (byte)1 : (byte)0;
        entry->Flags = CmpLogFlags.None;
        CopyOperand(operand1, entry->Operand1, out entry->Length1, ref entry->Flags, CmpLogFlags.Operand1Truncated);
        CopyOperand(operand2, entry->Operand2, out entry->Length2, ref entry->Flags, CmpLogFlags.Operand2Truncated);
    }

    /// <summary>Records a comparison of two strings (stored as UTF-8).</summary>
    public static void String(string? operand1, string? operand2, int site, CmpKind kind, bool result, StringComparison comparison = StringComparison.Ordinal)
    {
        if (FuzzRuntime.ValueProfileEnabled && HasPrefixProfile(kind))
        {
            PrefixProfile(site, operand1.AsSpan().CommonPrefixLength(operand2));
        }

        var entry = Allocate(site);
        if (entry is null)
            return;

        entry->Site = site;
        entry->Kind = kind;
        entry->IntegerSize = 0;
        entry->Result = result ? (byte)1 : (byte)0;
        entry->Flags = CmpLogFlags.String;
        if (comparison is StringComparison.OrdinalIgnoreCase or StringComparison.CurrentCultureIgnoreCase or StringComparison.InvariantCultureIgnoreCase)
        {
            entry->Flags |= CmpLogFlags.IgnoreCase;
        }

        CopyString(operand1, entry->Operand1, out entry->Length1, ref entry->Flags, CmpLogFlags.Operand1Truncated);
        CopyString(operand2, entry->Operand2, out entry->Length2, ref entry->Flags, CmpLogFlags.Operand2Truncated);
    }

    public static void String(ReadOnlySpan<char> operand1, ReadOnlySpan<char> operand2, int site, CmpKind kind, bool result, StringComparison comparison = StringComparison.Ordinal)
    {
        if (FuzzRuntime.ValueProfileEnabled && HasPrefixProfile(kind))
        {
            PrefixProfile(site, operand1.CommonPrefixLength(operand2));
        }

        if (!IsEnabled)
            return;

        String(operand1.ToString(), operand2.ToString(), site, kind, result, comparison);
    }

    // Wrappers for string methods. The first parameter of instance methods is the instance.

    public static bool StringEquals(string? a, string? b, int site)
    {
        var result = string.Equals(a, b);
        String(a, b, site, CmpKind.StringEquals, result);
        return result;
    }

    public static bool StringNotEquals(string? a, string? b, int site)
    {
        var result = string.Equals(a, b);
        String(a, b, site, CmpKind.StringEquals, result);
        return !result;
    }

    public static bool StringEqualsComparison(string? a, string? b, StringComparison comparison, int site)
    {
        var result = string.Equals(a, b, comparison);
        String(a, b, site, CmpKind.StringEquals, result, comparison);
        return result;
    }

    public static bool StringInstanceEquals(string a, string? b, int site)
    {
        var result = a.Equals(b);
        String(a, b, site, CmpKind.StringEquals, result);
        return result;
    }

    public static bool StringInstanceEqualsComparison(string a, string? b, StringComparison comparison, int site)
    {
        var result = a.Equals(b, comparison);
        String(a, b, site, CmpKind.StringEquals, result, comparison);
        return result;
    }

    public static bool StringStartsWith(string a, string b, int site)
    {
        var result = a.StartsWith(b);
        String(a, b, site, CmpKind.StringStartsWith, result, StringComparison.CurrentCulture);
        return result;
    }

    public static bool StringStartsWithComparison(string a, string b, StringComparison comparison, int site)
    {
        var result = a.StartsWith(b, comparison);
        String(a, b, site, CmpKind.StringStartsWith, result, comparison);
        return result;
    }

    public static bool StringEndsWith(string a, string b, int site)
    {
        var result = a.EndsWith(b);
        String(a, b, site, CmpKind.StringEndsWith, result, StringComparison.CurrentCulture);
        return result;
    }

    public static bool StringEndsWithComparison(string a, string b, StringComparison comparison, int site)
    {
        var result = a.EndsWith(b, comparison);
        String(a, b, site, CmpKind.StringEndsWith, result, comparison);
        return result;
    }

    public static bool StringContains(string a, string b, int site)
    {
        var result = a.Contains(b);
        String(a, b, site, CmpKind.StringContains, result);
        return result;
    }

    public static bool StringContainsComparison(string a, string b, StringComparison comparison, int site)
    {
        var result = a.Contains(b, comparison);
        String(a, b, site, CmpKind.StringContains, result, comparison);
        return result;
    }

    public static int StringIndexOf(string a, string b, int site)
    {
        var result = a.IndexOf(b);
        String(a, b, site, CmpKind.StringIndexOf, result >= 0, StringComparison.CurrentCulture);
        return result;
    }

    public static int StringIndexOfComparison(string a, string b, StringComparison comparison, int site)
    {
        var result = a.IndexOf(b, comparison);
        String(a, b, site, CmpKind.StringIndexOf, result >= 0, comparison);
        return result;
    }

    public static int StringCompare(string? a, string? b, int site)
    {
        var result = string.Compare(a, b);
        String(a, b, site, CmpKind.StringCompare, result == 0, StringComparison.CurrentCulture);
        return result;
    }

    public static int StringCompareComparison(string? a, string? b, StringComparison comparison, int site)
    {
        var result = string.Compare(a, b, comparison);
        String(a, b, site, CmpKind.StringCompare, result == 0, comparison);
        return result;
    }

    public static int StringCompareOrdinal(string? a, string? b, int site)
    {
        var result = string.CompareOrdinal(a, b);
        String(a, b, site, CmpKind.StringCompare, result == 0);
        return result;
    }

    public static int StringCompareTo(string a, string? b, int site)
    {
        var result = a.CompareTo(b);
        String(a, b, site, CmpKind.StringCompare, result == 0, StringComparison.CurrentCulture);
        return result;
    }

    // Wrappers for span methods

    public static bool BytesSequenceEqual(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b, int site)
    {
        var result = a.SequenceEqual(b);
        Memory(a, b, site, CmpKind.MemoryEquals, result);
        return result;
    }

    public static bool BytesSequenceEqualSpan(Span<byte> a, ReadOnlySpan<byte> b, int site) => BytesSequenceEqual(a, b, site);

    public static bool BytesStartsWith(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b, int site)
    {
        var result = a.StartsWith(b);
        Memory(a, b, site, CmpKind.MemoryStartsWith, result);
        return result;
    }

    public static bool BytesStartsWithSpan(Span<byte> a, ReadOnlySpan<byte> b, int site) => BytesStartsWith(a, b, site);

    public static bool BytesEndsWith(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b, int site)
    {
        var result = a.EndsWith(b);
        Memory(a, b, site, CmpKind.MemoryEndsWith, result);
        return result;
    }

    public static bool BytesEndsWithSpan(Span<byte> a, ReadOnlySpan<byte> b, int site) => BytesEndsWith(a, b, site);

    public static int BytesIndexOf(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b, int site)
    {
        var result = a.IndexOf(b);
        Memory(a, b, site, CmpKind.MemoryIndexOf, result >= 0);
        return result;
    }

    public static int BytesIndexOfSpan(Span<byte> a, ReadOnlySpan<byte> b, int site) => BytesIndexOf(a, b, site);

    public static bool EnumerableBytesSequenceEqual(IEnumerable<byte> a, IEnumerable<byte> b, int site)
    {
        var result = Enumerable.SequenceEqual(a, b);
        if (a is byte[] arrayA && b is byte[] arrayB)
        {
            Memory(arrayA, arrayB, site, CmpKind.MemoryEquals, result);
        }

        return result;
    }

    public static bool CharsSequenceEqual(ReadOnlySpan<char> a, ReadOnlySpan<char> b, int site)
    {
        var result = a.SequenceEqual(b);
        String(a, b, site, CmpKind.StringEquals, result);
        return result;
    }

    public static bool CharsSequenceEqualSpan(Span<char> a, ReadOnlySpan<char> b, int site) => CharsSequenceEqual(a, b, site);

    public static bool CharsStartsWith(ReadOnlySpan<char> a, ReadOnlySpan<char> b, int site)
    {
        var result = a.StartsWith(b);
        String(a, b, site, CmpKind.StringStartsWith, result);
        return result;
    }

    public static bool CharsEqualsComparison(ReadOnlySpan<char> a, ReadOnlySpan<char> b, StringComparison comparison, int site)
    {
        var result = a.Equals(b, comparison);
        String(a, b, site, CmpKind.StringEquals, result, comparison);
        return result;
    }

    public static bool CharsStartsWithComparison(ReadOnlySpan<char> a, ReadOnlySpan<char> b, StringComparison comparison, int site)
    {
        var result = a.StartsWith(b, comparison);
        String(a, b, site, CmpKind.StringStartsWith, result, comparison);
        return result;
    }

    /// <summary>
    /// Whether the cmp log is enabled and the history of <paramref name="site"/> is not full yet in this execution. The
    /// recorders that do more than copy the operands (lookups, parsing, regexes, JSON) skip their work otherwise: a site
    /// called in a loop would spend it on entries that overwrite each other, in every sampled execution.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool CanRecord(int site) => CanRecordSite(site);

    /// <summary>See <see cref="CanRecord"/>; for the wrappers of Meziantou.FuzzTesting.Runtime.Json.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool CanRecordSite(int site)
    {
        var header = FuzzRuntime.CmpLogTable;
        if (header->Enabled == 0)
            return false;

        var hits = (int*)(header + 1);
        return (uint)Volatile.Read(ref hits[site & (header->SlotCount - 1)]) < (uint)header->HistoryLength;
    }

    /// <summary>
    /// Value profile of an integer comparison (like libFuzzer's <c>-use_value_profile</c>): a feature for the number of
    /// different bits of the operands at this site, so an input that gets closer to satisfying the comparison is kept.
    /// When the operands are equal, a feature for the low bits of the value too: a site that matches a value it never
    /// matched before (the next keyword of a sequence, the next state) is new coverage, even if the same code runs.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ValueProfile(int site, ulong difference, int equalValue)
    {
        // 8 slots for the distance (the number of different bits: 0, 1, 2, 3, 4-5, 6-8, 9-16, 17+), 8 for the equal values
        var group = Coverage.Mix((uint)site) & ~(ValueProfileSlotsPerSite - 1);
        var distance = BitOperations.PopCount(difference);
        var bucket = distance switch
        {
            <= 3 => distance,
            <= 5 => 4,
            <= 8 => 5,
            <= 16 => 6,
            _ => 7,
        };
        Coverage.SetExtraFeature(group | (uint)bucket);
        if (difference == 0)
        {
            Coverage.SetExtraFeature(group | 8u | ((uint)equalValue & 7));
        }
    }

    /// <summary>Value profile of a string or memory comparison: a feature for the length of the common prefix of the operands at this site (up to 15).</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void PrefixProfile(int site, int prefixLength)
    {
        Coverage.SetExtraFeature((Coverage.Mix((uint)site) & ~(ValueProfileSlotsPerSite - 1)) | (uint)Math.Min(prefixLength, (int)ValueProfileSlotsPerSite - 1));
    }

    /// <summary>The number of extra features a comparison site can set: a parser has thousands of sites, they can't fill the extra features.</summary>
    private const uint ValueProfileSlotsPerSite = 16;

    /// <summary>The comparisons whose operands are compared from their start: the length of the common prefix measures how close they are.</summary>
    private static bool HasPrefixProfile(CmpKind kind) => kind is CmpKind.StringEquals or CmpKind.StringStartsWith or CmpKind.StringCompare or CmpKind.MemoryEquals or CmpKind.MemoryStartsWith;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static CmpLogEntry* Allocate(int site)
    {
        var header = FuzzRuntime.CmpLogTable;
        if (header->Enabled == 0)
            return null;

        var slot = site & (header->SlotCount - 1);
        var hits = (int*)(header + 1);
        var hit = (uint)(Interlocked.Increment(ref hits[slot]) - 1);
        var entries = (CmpLogEntry*)(hits + header->SlotCount);
        return entries + (slot * header->HistoryLength) + (hit % (uint)header->HistoryLength);
    }

    private static void SetIntegers(CmpLogEntry* entry, int site, CmpKind kind, long operand1, long operand2, byte size, bool result)
    {
        entry->Site = site;
        entry->Kind = kind;
        entry->IntegerSize = size;
        entry->Result = result ? (byte)1 : (byte)0;
        entry->Flags = CmpLogFlags.None;
        entry->Length1 = size;
        entry->Length2 = size;
        *(long*)entry->Operand1 = operand1;
        *(long*)entry->Operand2 = operand2;
    }

    private static bool Evaluate(CmpKind kind, long a, long b, ulong ua, ulong ub)
    {
        return kind switch
        {
            CmpKind.Equal => a == b,
            CmpKind.NotEqual => a != b,
            CmpKind.LessThan => a < b,
            CmpKind.LessThanOrEqual => a <= b,
            CmpKind.GreaterThan => a > b,
            CmpKind.GreaterThanOrEqual => a >= b,
            CmpKind.LessThanUnsigned => ua < ub,
            CmpKind.LessThanOrEqualUnsigned => ua <= ub,
            CmpKind.GreaterThanUnsigned => ua > ub,
            CmpKind.GreaterThanOrEqualUnsigned => ua >= ub,
            _ => false,
        };
    }

    private static void CopyOperand(ReadOnlySpan<byte> operand, byte* destination, out byte length, ref CmpLogFlags flags, CmpLogFlags truncatedFlag)
    {
        var count = Math.Min(operand.Length, CmpLogEntry.MaxOperandLength);
        operand[..count].CopyTo(new Span<byte>(destination, CmpLogEntry.MaxOperandLength));
        length = (byte)count;
        if (count < operand.Length)
        {
            flags |= truncatedFlag;
        }
    }

    private static void CopyString(string? operand, byte* destination, out byte length, ref CmpLogFlags flags, CmpLogFlags truncatedFlag)
    {
        if (operand is null)
        {
            length = 0;
            return;
        }

        // UTF-8, except that an unpaired surrogate is three bytes (WTF-8), like LosslessUtf8Encoding: a target that decodes
        // its strings with it gets the surrogate, instead of U+FFFD
        var output = new Span<byte>(destination, CmpLogEntry.MaxOperandLength);
        var chars = operand.AsSpan();
        var written = 0;
        while (true)
        {
            var status = Utf8.FromUtf16(chars, output[written..], out var charsRead, out var bytesWritten, replaceInvalidSequences: false, isFinalBlock: true);
            written += bytesWritten;
            if (status == System.Buffers.OperationStatus.DestinationTooSmall)
            {
                flags |= truncatedFlag;
                break;
            }

            if (status != System.Buffers.OperationStatus.InvalidData)
                break;

            if (output.Length - written < 3)
            {
                flags |= truncatedFlag;
                break;
            }

            var surrogate = chars[charsRead];
            output[written] = 0xED;
            output[written + 1] = (byte)(0x80 | ((surrogate >> 6) & 0x3F));
            output[written + 2] = (byte)(0x80 | (surrogate & 0x3F));
            written += 3;
            chars = chars[(charsRead + 1)..];
        }

        length = (byte)written;
    }
}
