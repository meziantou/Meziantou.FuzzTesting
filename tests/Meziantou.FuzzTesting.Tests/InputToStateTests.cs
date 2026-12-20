using System.Text;
using Meziantou.FuzzTesting.Engine.Fuzzing;
using Meziantou.FuzzTesting.Engine.Mutations;
using Meziantou.FuzzTesting.Runtime;

namespace Meziantou.FuzzTesting.Tests;

public sealed unsafe class InputToStateTests
{
    private static CmpLogEntry Integer(long operand1, long operand2, int size = 4, CmpKind kind = CmpKind.Equal)
    {
        var entry = new CmpLogEntry { Kind = kind, IntegerSize = (byte)size };
        *(long*)entry.Operand1 = operand1;
        *(long*)entry.Operand2 = operand2;
        entry.Length1 = (byte)size;
        entry.Length2 = (byte)size;
        return entry;
    }

    private static CmpLogEntry Bytes(byte[] operand1, byte[] operand2, CmpKind kind = CmpKind.MemoryEquals, bool isString = false)
    {
        var entry = new CmpLogEntry { Kind = kind, Flags = isString ? CmpLogFlags.String : CmpLogFlags.None };
        operand1.CopyTo(new Span<byte>(entry.Operand1, CmpLogEntry.MaxOperandLength));
        operand2.CopyTo(new Span<byte>(entry.Operand2, CmpLogEntry.MaxOperandLength));
        entry.Length1 = (byte)operand1.Length;
        entry.Length2 = (byte)operand2.Length;
        return entry;
    }

    private static CmpLogEntry String(string operand1, string operand2, CmpKind kind = CmpKind.StringEquals)
        => Bytes(Encoding.UTF8.GetBytes(operand1), Encoding.UTF8.GetBytes(operand2), kind, isString: true);

    private static List<byte[]> Candidates(byte[] input, CmpLogEntry[] comparisons, FuzzInputRead[]? reads = null, int maxSize = 4096, int maxCandidates = 1000)
        => InputToState.GetCandidates(input, comparisons, reads, maxSize, maxCandidates);

    [Fact]
    public void Integer_LittleEndian_IsReplaced()
    {
        byte[] input = [1, 2, 0x39, 0x05, 0, 0, 9];
        var candidates = Candidates(input, [Integer(1337, 4242)]);
        Assert.Contains(candidates, c => c.AsSpan().SequenceEqual(new byte[] { 1, 2, 0x92, 0x10, 0, 0, 9 }));
    }

    [Fact]
    public void Integer_BigEndian_IsReplaced()
    {
        byte[] input = [0, 0, 0x05, 0x39];
        var candidates = Candidates(input, [Integer(1337, 4242)]);
        Assert.Contains(candidates, c => c.AsSpan().SequenceEqual(new byte[] { 0, 0, 0x10, 0x92 }));
    }

    [Fact]
    public void Integer_ReadPastTheEnd_IsWrittenAtReadOffset()
    {
        // ReadInt32 on an empty input returns 0
        var candidates = Candidates([], [Integer(0, unchecked((int)0xDEADBEEF))], [new FuzzInputRead(0, 0, FuzzInputReadKind.Int32)]);
        Assert.Contains(candidates, c => c.AsSpan().SequenceEqual(new byte[] { 0xEF, 0xBE, 0xAD, 0xDE }));
    }

    [Fact]
    public void Integer_ReadLog_WritesTheReadSize()
    {
        // c is a long compared with -42
        byte[] input = [1, 0, 0, 0, 0, 0, 0, 0];
        var candidates = Candidates(input, [Integer(1, -42, size: 8)], [new FuzzInputRead(0, 8, FuzzInputReadKind.Int64)]);
        Assert.Contains(candidates, c => BitConverter.ToInt64(c) == -42);
    }

    [Fact]
    public void Byte_ComparedAsInt32_IsReplaced()
    {
        var candidates = Candidates("AXC"u8.ToArray(), [Integer('X', 'F')]);
        Assert.Contains(candidates, c => c.AsSpan().SequenceEqual("AFC"u8));
    }


    [Fact]
    public void Character_NotAscii_IsEncodedInUtf8()
    {
        // s[1] == 'é': the byte 0xE9 alone is invalid UTF-8, the character is C3 A9
        var candidates = Candidates("ax"u8.ToArray(), [Integer('x', '\u00E9')], [new FuzzInputRead(0, 2, FuzzInputReadKind.RemainingString)]);
        Assert.Contains(candidates, c => new FuzzInput(c).ReadRemainingString() == "a\u00E9");
    }

    [Fact]
    public void Character_MultiByte_IsReplacedWhole()
    {
        var candidates = Candidates("a\u20ACb"u8.ToArray(), [Integer('\u20AC', 'x')], [new FuzzInputRead(0, 5, FuzzInputReadKind.RemainingString)]);
        Assert.Contains(candidates, c => c.AsSpan().SequenceEqual("axb"u8));
    }

    [Fact]
    public void Character_InVariableLengthString_KeepsTheValuesAfterIt()
    {
        // "ax" then the terminator, then an int: the string gets longer, the int is still read
        byte[] input = [(byte)'a', (byte)'x', (byte)'\\', 0, 42, 0, 0, 0];
        var reads = new[] { new FuzzInputRead(0, 4, FuzzInputReadKind.String), new FuzzInputRead(4, 4, FuzzInputReadKind.Int32) };
        var candidates = Candidates(input, [Integer('x', '\u20AC')], reads);
        Assert.Contains(candidates, c =>
        {
            var fuzzInput = new FuzzInput(c);
            return fuzzInput.ReadString() == "a\u20AC" && fuzzInput.ReadInt32() == 42;
        });

        // A backslash is escaped
        candidates = Candidates(input, [Integer('x', '\\')], reads);
        Assert.Contains(candidates, c =>
        {
            var fuzzInput = new FuzzInput(c);
            return fuzzInput.ReadString() == "a\\" && fuzzInput.ReadInt32() == 42;
        });
    }

    [Fact]
    public void Character_Surrogate_OnlyInLosslessString()
    {
        // UTF-8 decodes no bytes to an unpaired surrogate: no candidate for it
        var utf8 = Candidates("ax"u8.ToArray(), [Integer('x', 0xD800)], [new FuzzInputRead(0, 2, FuzzInputReadKind.RemainingString)]);
        Assert.DoesNotContain(utf8, c => c.AsSpan().IndexOf(new byte[] { 0xED, 0xA0, 0x80 }) >= 0);

        var lossless = Candidates("ax"u8.ToArray(), [Integer('x', 0xD800)], [new FuzzInputRead(0, 2, FuzzInputReadKind.RemainingString, Minimum: 1)]);
        Assert.Contains(lossless, c => new FuzzInput(c).ReadRemainingString(LosslessUtf8Encoding.Instance) == "a\uD800");
    }

    [Fact]
    public void Character_HalfOfSurrogatePair_IsNotReplaced()
    {
        // "😀" is one character of 4 bytes: replacing its high surrogate would leave an unpaired low surrogate
        var input = "\U0001F600"u8.ToArray();
        var candidates = Candidates(input, [Integer(0xD83D, 'x')], [new FuzzInputRead(0, input.Length, FuzzInputReadKind.RemainingString, Minimum: 1)]);
        Assert.DoesNotContain(candidates, c => new FuzzInput(c).ReadRemainingString(LosslessUtf8Encoding.Instance).StartsWith('x'));
    }
    [Fact]
    public void AsciiDecimal_IsReplaced()
    {
        var candidates = Candidates("id=123;"u8.ToArray(), [Integer(123, 4567)]);
        Assert.Contains(candidates, c => c.AsSpan().SequenceEqual("id=4567;"u8));
    }

    [Fact]
    public void OrderedComparison_AlsoTriesNeighbors()
    {
        byte[] input = [10];
        var candidates = Candidates(input, [Integer(10, 50, kind: CmpKind.GreaterThan)]);
        Assert.Contains(candidates, c => c.AsSpan().SequenceEqual(new byte[] { 50 }));
        Assert.Contains(candidates, c => c.AsSpan().SequenceEqual(new byte[] { 51 }));
        Assert.Contains(candidates, c => c.AsSpan().SequenceEqual(new byte[] { 49 }));
    }

    [Fact]
    public void EqualOperands_AreSkipped()
    {
        Assert.Empty(Candidates([5], [Integer(5, 5)]));
        Assert.Empty(Candidates("abc"u8.ToArray(), [String("abc", "abc")]));
    }

    [Fact]
    public void IntegerInRange_IsEncodedAsOffsetFromMinimum()
    {
        // ReadInt32InRange(10, 20) read 3 => 13
        var candidates = Candidates([3], [Integer(13, 17)], [new FuzzInputRead(0, 1, FuzzInputReadKind.IntegerInRange, 10, 20)]);
        Assert.Contains(candidates, c => c.AsSpan().SequenceEqual(new byte[] { 7 }));
    }

    [Fact]
    public void String_IsReplaced_WithAndWithoutTerminator()
    {
        var candidates = Candidates("xuserx"u8.ToArray(), [String("user", "admin")]);
        Assert.Contains(candidates, c => c.AsSpan().SequenceEqual("xadminx"u8));
        Assert.Contains(candidates, c => c.AsSpan().SequenceEqual("xadmin\\\0x"u8));
    }

    [Fact]
    public void String_AllOccurrencesAreReplacedTogether()
    {
        var candidates = Candidates("<a1>x</a1>"u8.ToArray(), [String("a1", "item", CmpKind.KeyLookup)]);
        Assert.Contains(candidates, c => c.AsSpan().SequenceEqual("<item>x</a1>"u8));
        Assert.Contains(candidates, c => c.AsSpan().SequenceEqual("<item>x</item>"u8));
    }

    [Fact]
    public void KeyLookup_Integer_OnlyUsesTheKey()
    {
        var candidates = Candidates([10], [Integer(10, 50, kind: CmpKind.KeyLookup)]);
        Assert.Contains(candidates, c => c.AsSpan().SequenceEqual(new byte[] { 50 }));
        Assert.DoesNotContain(candidates, c => c.AsSpan().SequenceEqual(new byte[] { 51 }));
    }

    [Fact]
    public void EmptyOperand_IsInsertedAfterTerminator()
    {
        var reads = new[] { new FuzzInputRead(0, 5, FuzzInputReadKind.String), new FuzzInputRead(5, 0, FuzzInputReadKind.RemainingString) };
        var candidates = Candidates("admin"u8.ToArray(), [String("", "cmd:", CmpKind.StringStartsWith)], reads);
        Assert.Contains(candidates, c => c.AsSpan().SequenceEqual("admin\\\0cmd:"u8));

        var input = new FuzzInput(candidates.First(c => c.AsSpan().SequenceEqual("admin\\\0cmd:"u8)));
        Assert.Equal("admin", input.ReadString(16));
        Assert.Equal("cmd:", input.ReadRemainingString());
    }

    [Fact]
    public void Memory_IsReplaced()
    {
        var candidates = Candidates([1, 2, 3, 4, 5], [Bytes([2, 3], [9, 9, 9])]);
        Assert.Contains(candidates, c => c.AsSpan().SequenceEqual(new byte[] { 1, 9, 9, 9, 4, 5 }));
    }

    [Fact]
    public void Switch_TriesOtherCases()
    {
        var entry = Integer(2, 4, kind: CmpKind.Switch);
        var candidates = Candidates([7, 2], [entry]);
        Assert.Contains(candidates, c => c.AsSpan().SequenceEqual(new byte[] { 7, 0 }));
        Assert.Contains(candidates, c => c.AsSpan().SequenceEqual(new byte[] { 7, 1 }));
        Assert.Contains(candidates, c => c.AsSpan().SequenceEqual(new byte[] { 7, 3 }));
        Assert.DoesNotContain(candidates, c => c.AsSpan().SequenceEqual(new byte[] { 7, 2 }));
    }

    [Fact]
    public void Candidates_AreUnique_AndRespectLimits()
    {
        var input = new byte[64];
        var comparisons = Enumerable.Range(1, 200).Select(i => Integer(0, i * 1000, kind: CmpKind.LessThan)).ToArray();
        var candidates = Candidates(input, comparisons, maxCandidates: 50);
        Assert.Equal(50, candidates.Count);
        Assert.Equal(candidates.Count, candidates.Select(Convert.ToBase64String).Distinct().Count());
        Assert.DoesNotContain(candidates, c => c.AsSpan().SequenceEqual(input));

        var small = Candidates("abc"u8.ToArray(), [String("abc", new string('x', 30))], maxSize: 10);
        Assert.All(small, c => Assert.True(c.Length <= 10));
    }

    [Fact]
    public void CmpDictionary_AddsOperands()
    {
        var dictionary = new WordDictionary(100);
        CmpDictionaryBuilder.Add(dictionary, [Integer(0x46, 0), Integer(1337, 0), String("a", "admin"), Integer(5, 6, kind: CmpKind.Switch)]);
        Assert.Contains(dictionary.Words, w => w.AsSpan().SequenceEqual(new byte[] { 0x46 }));
        Assert.Contains(dictionary.Words, w => w.AsSpan().SequenceEqual(new byte[] { 0x39, 0x05 }));
        Assert.Contains(dictionary.Words, w => w.AsSpan().SequenceEqual(new byte[] { 0x05, 0x39 }));
        Assert.Contains(dictionary.Words, w => w.AsSpan().SequenceEqual("admin"u8));
        Assert.Contains(dictionary.Words, w => w.AsSpan().SequenceEqual("a"u8));
        Assert.DoesNotContain(dictionary.Words, w => w.Length == 1 && w[0] == 0);
        Assert.DoesNotContain(dictionary.Words, w => w.Length == 1 && w[0] is 5 or 6);
    }

    [Fact]
    public void DictionaryOnly_IsIgnoredByInputToState_AndAddedToTheDictionary()
    {
        var entry = String("", "POST", CmpKind.RegexMatch);
        entry.Flags |= CmpLogFlags.DictionaryOnly;
        Assert.Empty(Candidates("GET /"u8.ToArray(), [entry], [new FuzzInputRead(0, 0, FuzzInputReadKind.RemainingString)]));

        var dictionary = new WordDictionary(100);
        CmpDictionaryBuilder.Add(dictionary, [entry]);
        Assert.Contains(dictionary.Words, w => w.AsSpan().SequenceEqual("POST"u8));
    }

    [Fact]
    public void LongStringOperand_IsReplaced()
    {
        var from = new string('a', 60);
        var to = new string('b', 100);
        var candidates = Candidates(Encoding.UTF8.GetBytes("<" + from + ">"), [String(from, to)]);
        Assert.Contains(candidates, c => Encoding.UTF8.GetString(c) == "<" + to + ">");
    }

    [Fact]
    public void CmpDictionary_NegativeValues_UseFullSize()
    {
        var dictionary = new WordDictionary(100);
        CmpDictionaryBuilder.Add(dictionary, [Integer(-42, 0, size: 8)]);
        Assert.Contains(dictionary.Words, w => w.Length == 8 && BitConverter.ToInt64(w) == -42);
    }

    private static List<CmpLogEntry> Comparisons(int count, int capacity = 0)
    {
        var comparisons = new List<CmpLogEntry>(Math.Max(count, capacity));
        for (var i = 0; i < count; i++)
        {
            comparisons.Add(Integer(i, i + 1));
        }

        return comparisons;
    }

    [Fact]
    public void Queue_DropsTheOldestEntriesBeyondTheComparisonBudget()
    {
        // A corpus whose inputs have many comparisons each: the queue keeps a bounded number of comparisons, not 1024 logs
        var queue = new InputToStateQueue<CorpusEntry>(maxLength: 1024, maxComparisons: 100);
        var entries = Enumerable.Range(0, 5).Select(i => new CorpusEntry([(byte)i], [i])).ToArray();
        foreach (var entry in entries)
        {
            queue.Enqueue(entry, Comparisons(40));
        }

        Assert.Equal(2, queue.Count);
        Assert.Equal(80, queue.ComparisonCount);
        Assert.True(queue.TryDequeue(out var first));
        Assert.Same(entries[3], first.Item);
        Assert.Equal(40, queue.ComparisonCount);
        Assert.True(queue.TryDequeue(out var second));
        Assert.Same(entries[4], second.Item);
        Assert.Equal(0, queue.ComparisonCount);
        Assert.False(queue.TryDequeue(out _));
    }

    [Fact]
    public void Queue_DropsTheOldestEntriesBeyondTheLength()
    {
        var queue = new InputToStateQueue<CorpusEntry>(maxLength: 2, maxComparisons: 1000);
        var entries = Enumerable.Range(0, 3).Select(i => new CorpusEntry([(byte)i], [i])).ToArray();
        foreach (var entry in entries)
        {
            queue.Enqueue(entry, Comparisons(1));
        }

        Assert.Equal(2, queue.Count);
        Assert.Equal(2, queue.ComparisonCount);
        Assert.True(queue.TryDequeue(out var first));
        Assert.Same(entries[1], first.Item);
    }

    [Fact]
    public void Queue_KeepsTheComparisonsWithoutTheFreeSpaceOfTheList()
    {
        var queue = new InputToStateQueue<CorpusEntry>(maxLength: 16, maxComparisons: 1000);
        queue.Enqueue(new CorpusEntry([1], [1]), Comparisons(3, capacity: 32768));

        Assert.True(queue.TryDequeue(out var item));
        Assert.Equal(3, item.Comparisons.Count);
        Assert.Equal(3, item.Comparisons.Capacity);
    }

    [Fact]
    public void Queue_TruncatesAnEntryWithMoreComparisonsThanTheBudget()
    {
        var queue = new InputToStateQueue<CorpusEntry>(maxLength: 16, maxComparisons: 10);
        queue.Enqueue(new CorpusEntry([1], [1]), Comparisons(5));
        queue.Enqueue(new CorpusEntry([2], [2]), Comparisons(25));

        Assert.Equal(1, queue.Count);
        Assert.Equal(10, queue.ComparisonCount);
        Assert.True(queue.TryDequeue(out var item));
        Assert.Equal([2], item.Item.Data);
        Assert.Equal(Enumerable.Range(0, 10), item.Comparisons.Select(c => (int)c.Integer1));
    }
}
