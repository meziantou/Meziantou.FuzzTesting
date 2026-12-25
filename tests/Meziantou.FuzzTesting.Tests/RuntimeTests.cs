using System.Globalization;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using Meziantou.FuzzTesting.Runtime;

namespace Meziantou.FuzzTesting.Tests;

[Collection(RuntimeCollection.Name)]
public sealed unsafe class RuntimeTests : IDisposable
{
    private const int MapSize = 1 << 16;
    private const int SlotCount = 64;
    private readonly byte* _coverage;
    private readonly byte* _cmpLog;

    public RuntimeTests()
    {
        _coverage = (byte*)NativeMemory.AllocZeroed(MapSize);
        _cmpLog = (byte*)NativeMemory.AllocZeroed((nuint)CmpLogHeader.GetRegionSize(SlotCount));
        CmpLogHeader.Initialize(_cmpLog, SlotCount);
        FuzzRuntime.Attach(_coverage, MapSize, (CmpLogHeader*)_cmpLog);
        FuzzRuntime.ResetCoverage();
    }

    private CmpLogHeader* Header => (CmpLogHeader*)_cmpLog;

    public void Dispose()
    {
        FuzzRuntime.Detach();
        NativeMemory.Free(_coverage);
        NativeMemory.Free(_cmpLog);
    }

    [Fact]
    public void HitTraced_SetsTheBlockBit()
    {
        var trace = (byte*)NativeMemory.AllocZeroed(16);
        try
        {
            FuzzRuntime.AttachBlockTrace(trace, 16);
            Coverage.HitTraced(5);
            Coverage.HitTraced(128 + 9); // Masked to 128 bits: bit 9
            Assert.Equal(1 << 5, trace[0]);
            Assert.Equal(1 << 1, trace[1]);
            Assert.Equal(1, _coverage[5]);
            Assert.Throws<ArgumentOutOfRangeException>(() => FuzzRuntime.AttachBlockTrace(trace, 12));

            // Detaching stops writing to the bitmap
            FuzzRuntime.Detach();
            Coverage.HitTraced(7);
            Assert.Equal(1 << 5, trace[0]);
        }
        finally
        {
            FuzzRuntime.Detach();
            NativeMemory.Free(trace);
        }
    }

    [Fact]
    public void Hit_UsesEdgeHashing()
    {
        Coverage.Hit(0x1234);
        Coverage.Hit(0x5678);
        Coverage.Hit(0x1234);

        Assert.Equal(1, _coverage[0x1234]);
        Assert.Equal(1, _coverage[0x5678 ^ (0x1234 >> 1)]);
        Assert.Equal(1, _coverage[0x1234 ^ (0x5678 >> 1)]);
        Assert.Equal(3, FuzzRuntime.CoverageMapSpan.ToArray().Count(b => b != 0));
    }

    [Fact]
    public void Hit_IndexIsMasked()
    {
        Coverage.Hit(unchecked((int)0xFFFF0001));
        Assert.Equal(1, _coverage[1]);
    }

    [Fact]
    public void Hit_DifferentPathsGiveDifferentMaps()
    {
        Coverage.Hit(1); Coverage.Hit(2); Coverage.Hit(3);
        var first = FuzzRuntime.CoverageMapSpan.ToArray();
        FuzzRuntime.ResetCoverage();
        Coverage.Hit(1); Coverage.Hit(3); Coverage.Hit(2);
        var second = FuzzRuntime.CoverageMapSpan.ToArray();
        Assert.NotEqual(first, second);
    }

    [Fact]
    public void Hit_CountsNeverWrapToZero()
    {
        for (var i = 0; i < 255; i++)
        {
            Coverage.ResetPreviousBlock();
            Coverage.Hit(10);
        }

        Assert.Equal(255, _coverage[10]);
        Coverage.ResetPreviousBlock();
        Coverage.Hit(10);
        Assert.Equal(1, _coverage[10]);
    }

    [Fact]
    public void ResetCoverage_ClearsMapAndPreviousBlock()
    {
        Coverage.Hit(5);
        FuzzRuntime.ResetCoverage();
        Assert.All(FuzzRuntime.CoverageMapSpan.ToArray(), b => Assert.Equal(0, b));
        Coverage.Hit(7);
        Assert.Equal(1, _coverage[7]);
    }

    [Fact]
    public void Detached_HooksDoNothing()
    {
        FuzzRuntime.Detach();
        Assert.False(FuzzRuntime.IsAttached);
        Coverage.Hit(42);
        CmpLog.Compare4(1, 2, 3, (int)CmpKind.Equal);
        Assert.True(CmpLog.StringEquals("a", "a", 1));
        Assert.Equal(0, _coverage[42]);
    }

    [Fact]
    public void Attach_InvalidSize_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => FuzzRuntime.Attach(_coverage, 1000, null));
    }

    [Fact]
    public void CmpLog_Disabled_RecordsNothing()
    {
        CmpLog.Compare4(1, 2, 3, (int)CmpKind.Equal);
        Assert.Empty(CmpLogHeader.ReadEntries(Header));
        Assert.False(CmpLog.IsEnabled);
    }

    [Theory]
    [InlineData(CmpKind.Equal, 1, 1, true)]
    [InlineData(CmpKind.Equal, 1, 2, false)]
    [InlineData(CmpKind.NotEqual, 1, 2, true)]
    [InlineData(CmpKind.LessThan, -1, 2, true)]
    [InlineData(CmpKind.LessThanUnsigned, -1, 2, false)]
    [InlineData(CmpKind.LessThanOrEqual, 2, 2, true)]
    [InlineData(CmpKind.GreaterThan, 3, 2, true)]
    [InlineData(CmpKind.GreaterThanUnsigned, -1, 2, true)]
    [InlineData(CmpKind.GreaterThanOrEqual, 1, 2, false)]
    [InlineData(CmpKind.GreaterThanOrEqualUnsigned, 2, 2, true)]
    [InlineData(CmpKind.LessThanOrEqualUnsigned, 3, 2, false)]
    public void Compare4_RecordsOperandsAndResult(CmpKind kind, int a, int b, bool expected)
    {
        Header->Enabled = 1;
        CmpLog.Compare4(a, b, 17, (int)kind);
        var entry = Assert.Single(CmpLogHeader.ReadEntries(Header));
        Assert.Equal(17, entry.Site);
        Assert.Equal(kind, entry.Kind);
        Assert.Equal(4, entry.IntegerSize);
        Assert.Equal(a, entry.Integer1);
        Assert.Equal(b, entry.Integer2);
        Assert.Equal(expected, entry.Result == 1);
    }

    [Fact]
    public void Chars_LongOperand_IsTruncatedWithoutBeingCopied()
    {
        // The rest of a text, compared with a short prefix: copying it at each comparison makes a linear parser quadratic
        var text = "//é" + new string('a', 100_000);
        Header->Enabled = 1;
        CmpLog.CharsStartsWithComparison(text, "//", StringComparison.Ordinal, 1);
        CmpLogHeader.Reset(Header);

        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var result = CmpLog.CharsStartsWithComparison(text, "//", StringComparison.Ordinal, 1);
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;

        Assert.True(result);
        Assert.InRange(allocated, 0, 1000);
        var entry = Assert.Single(CmpLogHeader.ReadEntries(Header));
        Assert.Equal(CmpLogFlags.String | CmpLogFlags.Operand1Truncated, entry.Flags);
        Assert.Equal(CmpLogEntry.MaxOperandLength, entry.Length1);
        Assert.Equal(System.Text.Encoding.UTF8.GetBytes(text)[..CmpLogEntry.MaxOperandLength], new ReadOnlySpan<byte>(entry.Operand1, entry.Length1).ToArray());
        Assert.Equal("//"u8.ToArray(), new ReadOnlySpan<byte>(entry.Operand2, entry.Length2).ToArray());
    }

    [Fact]
    public void Compare8_And_Native()
    {
        Header->Enabled = 1;
        CmpLog.Compare8(long.MaxValue, -5, 1, (int)CmpKind.GreaterThan);
        CmpLog.CompareNative(1, 2, 2, (int)CmpKind.Equal);
        var entries = CmpLogHeader.ReadEntries(Header);
        Assert.Equal(2, entries.Count);
        Assert.Equal(long.MaxValue, entries[0].Integer1);
        Assert.Equal(-5, entries[0].Integer2);
        Assert.Equal(1, entries[0].Result);
        Assert.Equal(8, entries[1].IntegerSize);
        Assert.Equal(0, entries[1].Result);
    }

    [Fact]
    public void Switch_RecordsValueAndCaseCount()
    {
        Header->Enabled = 1;
        CmpLog.Switch(3, 5, 9);
        var entry = Assert.Single(CmpLogHeader.ReadEntries(Header));
        Assert.Equal(CmpKind.Switch, entry.Kind);
        Assert.Equal(3, entry.Integer1);
        Assert.Equal(5, entry.Integer2);
        Assert.Equal(1, entry.Result);
    }

    [Fact]
    public void CmpLog_SlotKeepsLastHistoryEntries()
    {
        Header->Enabled = 1;
        for (var i = 0; i < 20; i++)
        {
            CmpLog.Compare4(i, 0, 5, (int)CmpKind.Equal);
        }

        var entries = CmpLogHeader.ReadEntries(Header);
        Assert.Equal(CmpLogHeader.DefaultHistoryLength, entries.Count);
        Assert.Equal(Enumerable.Range(12, 8).Order(), entries.Select(e => (int)e.Integer1).Order());
        Assert.Equal(20, CmpLogHeader.GetHits(Header)[5]);
    }

    [Fact]
    public void CmpLog_ReadEntries_ListHasTheExactCapacity()
    {
        // The engine keeps some of these lists: a list grown by doubling would keep up to half of its capacity unused
        Header->Enabled = 1;
        for (var site = 0; site < 40; site++)
        {
            for (var i = 0; i < 20; i++)
            {
                CmpLog.Compare4(i, 0, site, (int)CmpKind.Equal);
            }
        }

        CmpLog.Compare4(1, 2, 40, (int)CmpKind.Equal);
        var entries = CmpLogHeader.ReadEntries(Header);
        Assert.Equal((40 * CmpLogHeader.DefaultHistoryLength) + 1, entries.Count);
        Assert.Equal(entries.Count, entries.Capacity);
    }

    [Fact]
    public void CmpLog_KeyLookup_StopsRecordingWhenTheHistoryOfTheSiteIsFull()
    {
        // A lookup in a loop: only the first calls of the execution do the work (and keep their entries)
        Header->Enabled = 1;
        var dictionary = new Dictionary<string, int>(StringComparer.Ordinal) { ["alpha"] = 1, ["beta"] = 2, ["gamma"] = 3, ["delta"] = 4 };
        for (var i = 0; i < 20; i++)
        {
            Assert.False(CmpLog.DictionaryTryGetValue(dictionary, "key" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), out _, 5));
        }

        var entries = CmpLogHeader.ReadEntries(Header);
        Assert.Equal(CmpLogHeader.DefaultHistoryLength, entries.Count);
        Assert.All(entries, e => Assert.Equal(CmpKind.KeyLookup, e.Kind));
        Assert.Equal(["key0", "key1"], entries.Select(e => System.Text.Encoding.UTF8.GetString(e.GetOperand1())).Distinct().Order(StringComparer.Ordinal));
    }

    [Fact]
    public void CmpLog_Disabled_ParseHooksDoNotAllocate()
    {
        // The arguments of the parse methods must not be captured by a closure allocated at the start of the wrapper
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        CmpLog.DateTimeTryParseExact("2024-01-02", "yyyy-MM-dd", culture, System.Globalization.DateTimeStyles.None, out _, 1);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 100; i++)
        {
            CmpLog.DateTimeTryParseExact("2024-01-02", "yyyy-MM-dd", culture, System.Globalization.DateTimeStyles.None, out _, 1);
            CmpLog.DateTimeTryParseExact("invalid", "yyyy-MM-dd", culture, System.Globalization.DateTimeStyles.None, out _, 1);
        }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void ParseWrappers_InvalidFormat_DoNotThrowFromTheHook()
    {
        // The hooks format sample values with the format of the target: ToString throws for these ones, TryParseExact doesn't
        const string UnclosedQuote = "yyyy'";
        Header->Enabled = 1;
        Assert.False(DateTime.TryParseExact("a", UnclosedQuote, null, DateTimeStyles.None, out _));
        Assert.False(CmpLog.DateTimeTryParseExact("a", UnclosedQuote, null, DateTimeStyles.None, out _, 1));
        Assert.False(DateTimeOffset.TryParseExact("a", UnclosedQuote, null, DateTimeStyles.None, out _));
        Assert.False(CmpLog.DateTimeOffsetTryParseExact("a", UnclosedQuote, null, DateTimeStyles.None, out _, 2));
        Assert.False(DateOnly.TryParseExact("a", "HH:mm", out _));
        Assert.False(CmpLog.DateOnlyTryParseExact("a", "HH:mm", out _, 3));
        Assert.False(TimeOnly.TryParseExact("a", "yyyy", out _));
        Assert.False(CmpLog.TimeOnlyTryParseExact("a", "yyyy", out _, 4));
        Assert.False(TimeSpan.TryParseExact("a", "hh:mm", null, out _));
        Assert.False(CmpLog.TimeSpanTryParseExact("a", "hh:mm", null, out _, 5));
        Assert.False(Guid.TryParseExact("a", "Z", out _));
        Assert.False(CmpLog.GuidTryParseExact("a", "Z", out _, 6));
    }

    [Fact]
    public void CmpLog_SitesMapToSlots()
    {
        Header->Enabled = 1;
        CmpLog.Compare4(1, 1, 3, (int)CmpKind.Equal);
        CmpLog.Compare4(2, 2, 3 + SlotCount, (int)CmpKind.Equal);
        Assert.Equal(2, CmpLogHeader.GetHits(Header)[3]);
        var entries = CmpLogHeader.ReadEntries(Header);
        Assert.Equal([3, 3 + SlotCount], entries.Select(e => e.Site));
    }

    [Fact]
    public void CmpLog_Reset()
    {
        Header->Enabled = 1;
        CmpLog.Compare4(1, 1, 3, (int)CmpKind.Equal);
        CmpLogHeader.Reset(Header);
        Assert.Empty(CmpLogHeader.ReadEntries(Header));
    }

    [Fact]
    public void CmpLog_InitializeRejectsNonPowerOfTwo()
    {
        var region = stackalloc byte[CmpLogHeader.GetRegionSize(3)];
        Assert.Throws<ArgumentOutOfRangeException>(() => CmpLogHeader.Initialize(region, 3));
    }

    [Fact]
    public void StringWrappers_ReturnSameResultsAsOriginal()
    {
        Header->Enabled = 1;
        Assert.True(CmpLog.StringEquals("abc", "abc", 1));
        Assert.True(CmpLog.StringNotEquals("abc", "abd", 1));
        Assert.True(CmpLog.StringEqualsComparison("ABC", "abc", StringComparison.OrdinalIgnoreCase, 1));
        Assert.False(CmpLog.StringInstanceEquals("abc", null, 1));
        Assert.True(CmpLog.StringInstanceEqualsComparison("ABC", "abc", StringComparison.OrdinalIgnoreCase, 1));
        Assert.Equal("cmd:run".StartsWith("cmd:"), CmpLog.StringStartsWith("cmd:run", "cmd:", 1));
        Assert.True(CmpLog.StringStartsWithComparison("CMD:run", "cmd:", StringComparison.OrdinalIgnoreCase, 1));
        Assert.True(CmpLog.StringEndsWith("file.txt", ".txt", 1));
        Assert.True(CmpLog.StringEndsWithComparison("file.TXT", ".txt", StringComparison.OrdinalIgnoreCase, 1));
        Assert.True(CmpLog.StringContains("hello world", "o w", 1));
        Assert.True(CmpLog.StringContainsComparison("HELLO", "ell", StringComparison.OrdinalIgnoreCase, 1));
        Assert.Equal("hello".IndexOf("ll"), CmpLog.StringIndexOf("hello", "ll", 1));
        Assert.Equal(2, CmpLog.StringIndexOfComparison("hello", "ll", StringComparison.Ordinal, 1));
        Assert.Equal(string.Compare("a", "b"), CmpLog.StringCompare("a", "b", 1));
        Assert.Equal(0, CmpLog.StringCompareComparison("A", "a", StringComparison.OrdinalIgnoreCase, 1));
        Assert.Equal(string.CompareOrdinal("a", "b"), CmpLog.StringCompareOrdinal("a", "b", 1));
        Assert.Equal("a".CompareTo("b"), CmpLog.StringCompareTo("a", "b", 1));
        Assert.Throws<NullReferenceException>(() => CmpLog.StringStartsWith(null!, "a", 1));
    }

    [Fact]
    public void SpanWrappers_ReturnSameResultsAsOriginal()
    {
        Header->Enabled = 1;
        byte[] data = [1, 2, 3, 4];
        Assert.True(CmpLog.BytesSequenceEqual(data, [1, 2, 3, 4], 1));
        Assert.False(CmpLog.BytesSequenceEqualSpan(data.AsSpan(), [1, 2], 1));
        Assert.True(CmpLog.BytesStartsWith(data, [1, 2], 1));
        Assert.True(CmpLog.BytesStartsWithSpan(data.AsSpan(), [1, 2], 1));
        Assert.True(CmpLog.BytesEndsWith(data, [3, 4], 1));
        Assert.True(CmpLog.BytesEndsWithSpan(data.AsSpan(), [3, 4], 1));
        Assert.Equal(1, CmpLog.BytesIndexOf(data, [2, 3], 1));
        Assert.Equal(-1, CmpLog.BytesIndexOfSpan(data.AsSpan(), [9], 1));
        Assert.True(CmpLog.EnumerableBytesSequenceEqual(data, new byte[] { 1, 2, 3, 4 }, 1));
        Assert.True(CmpLog.CharsSequenceEqual("abc", "abc", 1));
        Assert.True(CmpLog.CharsSequenceEqualSpan("abc".ToCharArray(), "abc", 1));
        Assert.True(CmpLog.CharsStartsWith("abc", "ab", 1));
        Assert.True(CmpLog.CharsEqualsComparison("ABC", "abc", StringComparison.OrdinalIgnoreCase, 1));
        Assert.True(CmpLog.CharsStartsWithComparison("ABC", "ab", StringComparison.OrdinalIgnoreCase, 1));
    }

    [Fact]
    public void StringCmp_RecordsUtf8Operands()
    {
        Header->Enabled = 1;
        CmpLog.StringEqualsComparison("héllo", "WORLD", StringComparison.OrdinalIgnoreCase, 7);
        var entry = Assert.Single(CmpLogHeader.ReadEntries(Header));
        Assert.Equal(CmpKind.StringEquals, entry.Kind);
        Assert.Equal("héllo"u8.ToArray(), entry.GetOperand1());
        Assert.Equal("WORLD"u8.ToArray(), entry.GetOperand2());
        Assert.Equal(CmpLogFlags.String | CmpLogFlags.IgnoreCase, entry.Flags);
        Assert.Equal(0, entry.Result);
    }


    [Fact]
    public void StringCmp_UnpairedSurrogate_IsEncodedLosslessly()
    {
        // UTF-8 would give U+FFFD: a target that decodes its strings with LosslessUtf8Encoding gets the surrogate
        Header->Enabled = 1;
        CmpLog.StringEquals("a\uD800b\uDFFF", "\U0001F600", 7);
        var entry = Assert.Single(CmpLogHeader.ReadEntries(Header));
        Assert.Equal(new byte[] { (byte)'a', 0xED, 0xA0, 0x80, (byte)'b', 0xED, 0xBF, 0xBF }, entry.GetOperand1());
        Assert.Equal("\U0001F600"u8.ToArray(), entry.GetOperand2());
        Assert.Equal(CmpLogFlags.String, entry.Flags);
    }

    [Fact]
    public void StringCmp_UnpairedSurrogate_IsTruncatedWhole()
    {
        // The surrogate doesn't fit: the operand stops before it
        Header->Enabled = 1;
        var value = new string('x', CmpLogEntry.MaxOperandLength - 2) + "\uD800";
        CmpLog.StringEquals(value, "y", 7);
        var entry = Assert.Single(CmpLogHeader.ReadEntries(Header));
        Assert.Equal(CmpLogEntry.MaxOperandLength - 2, entry.Length1);
        Assert.True(entry.Flags.HasFlag(CmpLogFlags.Operand1Truncated));
    }
    [Fact]
    public void Cmp_LongOperandsAreTruncated()
    {
        Header->Enabled = 1;
        var longValue = new string('x', CmpLogEntry.MaxOperandLength + 10);
        CmpLog.StringEquals(longValue, "short", 7);
        CmpLog.BytesSequenceEqual(new byte[CmpLogEntry.MaxOperandLength + 8], new byte[2], 8);
        var entries = CmpLogHeader.ReadEntries(Header);
        Assert.Equal(CmpLogEntry.MaxOperandLength, entries[0].Length1);
        Assert.True(entries[0].Flags.HasFlag(CmpLogFlags.Operand1Truncated));
        Assert.False(entries[0].Flags.HasFlag(CmpLogFlags.Operand2Truncated));
        Assert.Equal(CmpLogEntry.MaxOperandLength, entries[1].Length1);
        Assert.Equal(2, entries[1].Length2);
        Assert.True(entries[1].Flags.HasFlag(CmpLogFlags.Operand1Truncated));
    }

    [Fact]
    public void Attach_FromFile()
    {
        var path = Path.GetTempFileName();
        try
        {
            var coverageOffset = 256;
            var cmpLogOffset = coverageOffset + MapSize;
            var size = cmpLogOffset + CmpLogHeader.GetRegionSize(SlotCount);
            using (var stream = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
            using (var file = MemoryMappedFile.CreateFromFile(stream, null, size, MemoryMappedFileAccess.ReadWrite, HandleInheritability.None, leaveOpen: false))
            using (var view = file.CreateViewAccessor())
            {
                byte* pointer = null;
                view.SafeMemoryMappedViewHandle.AcquirePointer(ref pointer);
                try
                {
                    var header = (SharedMemoryHeader*)pointer;
                    header->Magic = SharedMemoryHeader.ExpectedMagic;
                    header->Version = SharedMemoryHeader.CurrentVersion;
                    header->TotalSize = size;
                    header->CoverageOffset = coverageOffset;
                    header->CoverageSize = MapSize;
                    header->CmpLogOffset = cmpLogOffset;
                    header->CmpLogSlotCount = SlotCount;
                    CmpLogHeader.Initialize(pointer + cmpLogOffset, SlotCount);

                    FuzzRuntime.Attach(path);
                    Assert.True(FuzzRuntime.IsAttached);
                    Coverage.ResetPreviousBlock();
                    Coverage.Hit(100);
                    Assert.Equal(1, pointer[coverageOffset + 100]);

                    ((CmpLogHeader*)(pointer + cmpLogOffset))->Enabled = 1;
                    CmpLog.Compare4(1, 2, 3, (int)CmpKind.Equal);
                    Assert.Single(CmpLogHeader.ReadEntries((CmpLogHeader*)(pointer + cmpLogOffset)));
                    FuzzRuntime.Detach();
                }
                finally
                {
                    view.SafeMemoryMappedViewHandle.ReleasePointer();
                }
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Attach_InvalidFile_Throws()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, new byte[1024]);
            Assert.Throws<InvalidOperationException>(() => FuzzRuntime.Attach(path));
        }
        finally
        {
            FuzzRuntime.Detach();
            File.Delete(path);
        }
    }
}
