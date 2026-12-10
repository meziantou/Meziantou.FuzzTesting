using Meziantou.FuzzTesting.Engine;
using Meziantou.FuzzTesting.Engine.Fuzzing;
using Meziantou.FuzzTesting.Engine.Mutations;

namespace Meziantou.FuzzTesting.Tests;

public sealed class CoverageFeedbackTests
{
    [Theory]
    [InlineData(0, -1)]
    [InlineData(1, 0)]
    [InlineData(2, 1)]
    [InlineData(3, 2)]
    [InlineData(4, 3)]
    [InlineData(7, 3)]
    [InlineData(8, 4)]
    [InlineData(15, 4)]
    [InlineData(16, 5)]
    [InlineData(31, 5)]
    [InlineData(32, 6)]
    [InlineData(127, 6)]
    [InlineData(128, 7)]
    [InlineData(255, 7)]
    public void GetBucket(byte hitCount, int expected) => Assert.Equal(expected, CoverageFeedback.GetBucket(hitCount));

    [Fact]
    public void GetFeatures_ReturnsSortedEdgeBuckets()
    {
        var feedback = new CoverageFeedback(256);
        var map = new byte[256];
        map[3] = 1;
        map[100] = 5;
        map[255] = 200;
        Assert.Equal([(3 << 3) | 0, (100 << 3) | 3, (255 << 3) | 7], feedback.GetFeatures(map));
    }

    [Fact]
    public void GetFeatures_LargeMap_FindsAllEdges()
    {
        var feedback = new CoverageFeedback(65536);
        var map = new byte[65536];
        var expected = new List<int>();
        for (var i = 7; i < map.Length; i += 997)
        {
            map[i] = 1;
            expected.Add(i << 3);
        }

        Assert.Equal(expected, feedback.GetFeatures(map));
    }

    [Theory]
    [InlineData(1000, 0.01)]
    [InlineData(1000, 0.5)]
    [InlineData(65536, 0.001)]
    [InlineData(65536, 1)]
    [InlineData(63, 0.5)]
    public void GetFeaturesAndClear_MatchesGetFeatures_AndClearsTheMap(int size, double density)
    {
        var random = new Random(42);
        var map = new byte[size];
        for (var i = 0; i < map.Length; i++)
        {
            if (random.NextDouble() < density)
            {
                map[i] = (byte)random.Next(1, 256);
            }
        }

        var expected = new List<int>();
        for (var i = 0; i < map.Length; i++)
        {
            if (map[i] != 0)
            {
                expected.Add((i << 3) | CoverageFeedback.GetBucket(map[i]));
            }
        }

        var feedback = new CoverageFeedback(size);
        Assert.Equal(expected, feedback.GetFeatures(map));
        Assert.Equal(expected, feedback.GetFeaturesAndClear(map));
        Assert.All(map, b => Assert.Equal(0, b));
        Assert.Empty(feedback.GetFeaturesAndClear(map));
    }

    [Fact]
    public void Add_TracksNewFeatures()
    {
        var feedback = new CoverageFeedback(64);
        var map = new byte[64];
        map[1] = 1;
        var features = feedback.GetFeatures(map);
        Assert.True(feedback.HasNewFeatures(features));
        Assert.Equal(1, feedback.Add(features));
        Assert.False(feedback.HasNewFeatures(features));
        Assert.Equal(0, feedback.Add(features));

        // Same edge, new bucket: new feature but not a new edge
        map[1] = 2;
        features = feedback.GetFeatures(map);
        Assert.True(feedback.HasNewFeatures(features));
        feedback.Add(features);
        Assert.Equal(1, feedback.EdgeCount);
        Assert.Equal(2, feedback.FeatureCount);
        Assert.Equal([1], feedback.GetCoveredEdges());
    }
}

public sealed class CorpusTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("fuzz-corpus-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Add_WritesFileNamedBySha1()
    {
        var corpus = new Corpus(_directory);
        var entry = corpus.Add([1, 2, 3], [8], TimeSpan.FromMilliseconds(1));
        Assert.Equal(CorpusEntry.ComputeId([1, 2, 3]), entry.Id);
        Assert.Equal([1, 2, 3], File.ReadAllBytes(Path.Combine(_directory, entry.Id)));
        Assert.True(corpus.Contains([1, 2, 3]));
        Assert.Equal(3, corpus.TotalSize);
        Assert.Equal(3, corpus.MaxEntrySize);

        // Written to a temporary file first, then renamed: nothing else is left in the directory
        Assert.Equal(entry.Id, Path.GetFileName(Assert.Single(Directory.GetFiles(_directory))));
    }

    [Fact]
    public void Add_FileAlreadyWrittenByAnotherWorker_IsKept()
    {
        var id = CorpusEntry.ComputeId([1, 2, 3]);
        var path = Path.Combine(_directory, id);
        File.WriteAllBytes(path, [1, 2, 3]);
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            new Corpus(_directory).Add([1, 2, 3], [8], TimeSpan.FromMilliseconds(1));
        }

        Assert.Equal(id, Path.GetFileName(Assert.Single(Directory.GetFiles(_directory))));
        Assert.Equal([1, 2, 3], File.ReadAllBytes(path));
    }

    [Fact]
    public void Add_Duplicate_ReturnsExistingEntry()
    {
        var corpus = new Corpus(directory: null);
        var first = corpus.Add([1], [8], TimeSpan.Zero);
        var second = corpus.Add([1], [8], TimeSpan.Zero);
        Assert.Same(first, second);
        Assert.Equal(1, corpus.Count);
    }

    [Fact]
    public void SmallerInput_TakesOwnership()
    {
        var corpus = new Corpus(_directory);
        var large = corpus.Add([1, 2, 3, 4], [8, 16], TimeSpan.Zero);
        Assert.Equal(2, large.OwnedFeatureCount);

        Assert.True(corpus.IsSmallerThanOwner([8], 2));
        Assert.False(corpus.IsSmallerThanOwner([8], 4));
        Assert.True(corpus.IsSmallerThanOwner([24], 100));

        var small = corpus.Add([1, 2], [8, 16], TimeSpan.Zero);
        Assert.Equal(0, large.OwnedFeatureCount);
        Assert.Equal(2, small.OwnedFeatureCount);
        Assert.True(small.IsFavored);

        // The larger entry owns nothing anymore: it is replaced, like libFuzzer's REDUCE
        Assert.Equal([small], corpus.Entries);
        Assert.Equal(1, corpus.Count);
        Assert.Equal(2, corpus.TotalSize);
        Assert.False(File.Exists(Path.Combine(_directory, large.Id)));
        Assert.True(File.Exists(Path.Combine(_directory, small.Id)));
        Assert.Equal(2, corpus.MaxEntrySize);
        Assert.False(corpus.Contains([1, 2, 3, 4]));
        Assert.Equal(0, corpus.Reduce());
    }

    [Fact]
    public void SmallerInput_KeepsEntriesThatStillOwnFeatures()
    {
        var corpus = new Corpus(_directory);
        var large = corpus.Add([1, 2, 3, 4], [8, 16], TimeSpan.Zero);
        var small = corpus.Add([1, 2], [8], TimeSpan.Zero);

        Assert.Equal(1, large.OwnedFeatureCount);
        Assert.Equal(1, small.OwnedFeatureCount);
        Assert.Equal([large, small], corpus.Entries);
        Assert.True(File.Exists(Path.Combine(_directory, large.Id)));
        Assert.Equal(4, corpus.MaxEntrySize);
    }

    [Fact]
    public void Choose_PrefersFavoredEntries()
    {
        var corpus = new Corpus(directory: null) { UniformShare = 0 };
        var favored = corpus.Add([1], [8, 16, 24, 32], TimeSpan.Zero);
        corpus.Add([1, 2, 3, 4, 5, 6, 7, 8], [8], TimeSpan.Zero); // Owns nothing
        var random = new Random(0);
        var count = 0;
        for (var i = 0; i < 1000; i++)
        {
            if (corpus.Choose(random) == favored)
                count++;
        }

        Assert.True(count > 700, $"Favored entry chosen {count} times");
    }

    [Fact]
    public void Choose_IgnoresTheWeights_ForTheUniformShare()
    {
        // With half of the choices uniform, an entry the weights neglect is still chosen about a quarter of the time out of
        // two entries
        Assert.Equal(0, Corpus.DefaultUniformShare);
        var corpus = new Corpus(directory: null) { UniformShare = 0.5 };
        var favored = corpus.Add([1], [8, 16, 24, 32], TimeSpan.Zero);
        var neglected = corpus.Add([1, 2, 3, 4, 5, 6, 7, 8], [8], TimeSpan.Zero); // Owns nothing
        var random = new Random(0);
        for (var i = 0; i < 10_000; i++)
        {
            corpus.Choose(random);
        }

        Assert.InRange(neglected.TimesChosen, 2_000, 3_500);
        Assert.Equal(10_000, favored.TimesChosen + neglected.TimesChosen);
    }

    [Fact]
    public void Choose_Empty_Throws()
    {
        Assert.Throws<InvalidOperationException>(() => new Corpus(directory: null).Choose(new Random()));
    }

    [Fact]
    public void UpdateRarity_UsesTheRarestEdgeOfEachEntry()
    {
        var corpus = new Corpus(directory: null);
        var common = corpus.Add([1], [10 << 3, 20 << 3], TimeSpan.FromMilliseconds(1));
        var rare = corpus.Add([2], [10 << 3, 30 << 3], TimeSpan.FromMilliseconds(1));
        var hits = new uint[64];
        hits[10] = 1000;
        hits[20] = 500;
        hits[30] = 3;

        corpus.UpdateRarity(hits);
        Assert.Equal(500u, common.RarestEdgeHits);
        Assert.Equal(3u, rare.RarestEdgeHits);
    }

    [Fact]
    public void EntriesReachingRareEdges_AreChosenMoreOften()
    {
        var corpus = new Corpus(directory: null) { UniformShare = 0 };
        var common = corpus.Add([1], [10 << 3, 20 << 3], TimeSpan.FromMilliseconds(1));
        var rare = corpus.Add([2], [10 << 3, 30 << 3], TimeSpan.FromMilliseconds(1));
        var hits = new uint[64];
        hits[10] = 100_000;
        hits[20] = 50_000;
        hits[30] = 10;
        corpus.UpdateRarity(hits);

        var random = new Random(42);
        for (var i = 0; i < 10_000; i++)
        {
            corpus.Choose(random);
        }

        Assert.True(rare.TimesChosen > 3 * common.TimesChosen, $"rare: {rare.TimesChosen}, common: {common.TimesChosen}");
    }

    [Theory]
    [InlineData(100u, 100d, 1d)]
    [InlineData(24u, 99d, 2d)]
    [InlineData(0u, 1_000_000d, 8d)]
    [InlineData(1_000_000u, 10d, 0.25d)]
    [InlineData(5u, 0d, 1d)]
    public void RarityFactor(uint rarestEdgeHits, double median, double expected)
    {
        Assert.Equal(expected, Corpus.GetRarityFactor(rarestEdgeHits, median), precision: 6);
    }
}

public sealed class CrashStoreTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("fuzz-crashes-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static CrashInfo CreateCrash(string hash) => new()
    {
        Kind = CrashKind.Exception,
        Hash = hash,
        ExceptionType = "System.InvalidOperationException",
        Message = "boom",
        StackTrace = "   at Foo.Bar()",
        Frames = ["Foo.Bar"],
    };

    [Fact]
    public void Add_SavesInputAndReport()
    {
        var store = new CrashStore(_directory);
        var record = store.Add([0x41, 0x42], CreateCrash("abc"));
        Assert.NotNull(record);
        Assert.Equal("exception-abc", record.Name);
        Assert.Equal([0x41, 0x42], File.ReadAllBytes(record.InputPath));
        var report = File.ReadAllText(record.ReportPath!);
        Assert.Contains("Kind: exception", report, StringComparison.Ordinal);
        Assert.Contains("System.InvalidOperationException", report, StringComparison.Ordinal);
        Assert.Contains("Input (hex): 4142", report, StringComparison.Ordinal);
        Assert.Contains("Foo.Bar", report, StringComparison.Ordinal);
    }

    [Fact]
    public void Add_Duplicate_ReturnsNull()
    {
        var store = new CrashStore(_directory);
        Assert.NotNull(store.Add([1], CreateCrash("abc")));
        Assert.Null(store.Add([2], CreateCrash("abc")));
        Assert.NotNull(store.Add([3], CreateCrash("def")));
        Assert.Equal(2, store.Crashes.Count);
        Assert.Equal(3, store.TotalCount);
        Assert.Equal([1], File.ReadAllBytes(Path.Combine(_directory, "exception-abc")));
    }

    [Fact]
    public void Add_KnownFromPreviousSession_IsReportedOnceAndKeepsTheFiles()
    {
        var first = new CrashStore(_directory).Add([1], CreateCrash("abc"))!;
        Assert.False(first.IsFromPreviousRun);
        var report = File.ReadAllText(first.ReportPath!);

        var store = new CrashStore(_directory);
        var record = store.Add([2], CreateCrash("abc"));
        Assert.NotNull(record);
        Assert.True(record.IsFromPreviousRun);
        Assert.Equal(first.InputPath, record.InputPath);
        Assert.Equal([2], record.Input);
        Assert.Single(store.Crashes);

        // The files of the previous run are kept
        Assert.Equal([1], File.ReadAllBytes(first.InputPath));
        Assert.Equal(report, File.ReadAllText(first.ReportPath!));

        // Reported once per session
        Assert.Null(store.Add([3], CreateCrash("abc")));
        Assert.Equal(2, store.TotalCount);
    }

    [Fact]
    public void Add_KnownInput_IsNotSavedAndIsTheOwnerOfItsHash()
    {
        var store = new CrashStore(_directory);
        var knownPath = Path.Combine(_directory, "..", "Regressions-input");
        var record = store.Add([1], CreateCrash("abc"), knownInputPath: knownPath);
        Assert.NotNull(record);
        Assert.True(record.IsKnown);
        Assert.Equal(knownPath, record.InputPath);
        Assert.Null(record.ReportPath);
        Assert.Empty(Directory.EnumerateFiles(_directory));

        // The same crash found by fuzzing is the known one
        Assert.Null(store.Add([2], CreateCrash("abc")));
        var other = store.Add([3], CreateCrash("def"));
        Assert.NotNull(other);
        Assert.False(other.IsKnown);
        Assert.Equal(2, store.Crashes.Count);
    }
}

public sealed class WordDictionaryTests
{
    [Fact]
    public void Parse_AflFormat()
    {
        var words = WordDictionary.Parse("""
            # comment
            kw1="foo"
            "bar"

            kw2="a\"b\\c\x41\x00"
            """);
        Assert.Equal(3, words.Count);
        Assert.Equal("foo"u8.ToArray(), words[0]);
        Assert.Equal("bar"u8.ToArray(), words[1]);
        Assert.Equal(new byte[] { (byte)'a', (byte)'"', (byte)'b', (byte)'\\', (byte)'c', 0x41, 0x00 }, words[2]);
    }

    [Fact]
    public void Parse_Utf8()
    {
        Assert.Equal("é"u8.ToArray(), Assert.Single(WordDictionary.Parse("\"é\"")));
    }

    [Fact]
    public void Parse_Utf8_OutsideTheBmp()
    {
        // A surrogate pair in UTF-16: one 4-byte character in UTF-8
        Assert.Equal(new byte[] { 0xF0, 0x9F, 0x98, 0x80, (byte)'a' }, Assert.Single(WordDictionary.Parse("\"\U0001F600a\"")));
    }

    [Theory]
    [InlineData("foo")]
    [InlineData("\"foo")]
    [InlineData("\"")]
    [InlineData("\"\\q\"")]
    [InlineData("\"\\x4\"")]
    [InlineData("\"abc\\\"")]
    public void Parse_Invalid_Throws(string content)
    {
        Assert.Throws<FormatException>(() => WordDictionary.Parse(content));
    }

    [Fact]
    public void Escape_PrintableAsciiAsIs_OtherBytesEscaped()
    {
        Assert.Equal("a b\\\"\\\\c\\x0A\\xFF\\x00~", WordDictionary.Escape("a b\"\\c\n"u8.ToArray().Concat(new byte[] { 0xFF, 0, (byte)'~' }).ToArray()));
    }

    [Fact]
    public void ParseWord_ReadsWhatEscapeWrites()
    {
        var all = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
        Assert.Equal(all, WordDictionary.ParseWord(WordDictionary.Escape(all)));
        Assert.Equal("é"u8.ToArray(), WordDictionary.ParseWord(WordDictionary.Escape("é"u8)));

        // The same format as the entries of a dictionary file
        Assert.Equal(all, Assert.Single(WordDictionary.Parse("\"" + WordDictionary.Escape(all) + "\"")));
    }

    [Fact]
    public void ParseWord_Invalid_Throws()
    {
        var ex = Assert.Throws<FormatException>(() => WordDictionary.ParseWord("a\\q"));
        Assert.Contains("in 'a\\q'", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Add_RejectsDuplicatesEmptyAndLongWords()
    {
        var dictionary = new WordDictionary(10);
        Assert.True(dictionary.Add("a"u8));
        Assert.False(dictionary.Add("a"u8));
        Assert.False(dictionary.Add([]));
        Assert.False(dictionary.Add(new byte[WordDictionary.MaxWordLength + 1]));
        Assert.Equal(1, dictionary.Count);
    }

    [Fact]
    public void Add_WhenFull_ReplacesOldWords()
    {
        var dictionary = new WordDictionary(2);
        dictionary.Add("a"u8);
        dictionary.Add("b"u8);
        dictionary.Add("c"u8);
        Assert.Equal(2, dictionary.Count);
        Assert.Contains(dictionary.Words, w => w.AsSpan().SequenceEqual("c"u8));

        // The replaced word can be added again
        Assert.True(dictionary.Add("a"u8));
    }
}
