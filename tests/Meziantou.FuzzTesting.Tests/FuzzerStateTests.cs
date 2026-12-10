using Meziantou.FuzzTesting.Engine.Fuzzing;
using Meziantou.FuzzTesting.Engine.Mutations;

namespace Meziantou.FuzzTesting.Tests;

public sealed class FuzzerStateTests : IDisposable
{
    private const string Target = "Samples.Targets.FuzzingTargets.SectionSettings";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "fuzz-state-tests", Guid.NewGuid().ToString("N"));

    public FuzzerStateTests()
    {
        Directory.CreateDirectory(_directory);
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string StatePath => Path.Combine(_directory, FuzzerState.FileName);

    [Fact]
    public void Save_ThenLoad_RestoresTheDictionariesAndTheLength()
    {
        var context = new MutationContext(new Random(0));
        context.CmpDictionary.Add("strict"u8);
        context.CmpDictionary.Add([0, 1, 0xFF]);
        context.PersistentAutoDictionary.Add("[tls]"u8);
        context.ManualDictionary.Add("from --dict"u8);
        FuzzerState.Create(Target, currentMaxLength: 321, context).Save(StatePath);
        Assert.False(File.Exists(StatePath + ".tmp"));

        // Readable: the words are in the format of the dictionary files, without the escapes of JSON
        var text = File.ReadAllText(StatePath);
        Assert.Contains("\"[tls]\"", text, StringComparison.Ordinal);
        Assert.Contains(@"""\\x00\\x01\\xFF""", text, StringComparison.Ordinal);

        var state = FuzzerState.Load(StatePath, Target, out var description);
        Assert.NotNull(state);
        Assert.Equal("lim: 321, 2 comparison word(s), 1 auto dictionary word(s)", description);
        Assert.Equal(321, state.CurrentMaxLength);

        var next = new MutationContext(new Random(0));
        state.Apply(next);
        Assert.Equal(["strict"u8.ToArray(), new byte[] { 0, 1, 0xFF }], next.CmpDictionary.Words);
        Assert.Equal(["[tls]"u8.ToArray()], next.PersistentAutoDictionary.Words);

        // The manual dictionary comes from the options of each run
        Assert.Equal(0, next.ManualDictionary.Count);
    }

    [Fact]
    public void Load_NotFound()
    {
        Assert.Null(FuzzerState.Load(StatePath, Target, out var description));
        Assert.Equal("not found", description);
    }

    [Fact]
    public void Load_StateOfAnotherTarget_IsIgnored()
    {
        FuzzerState.Create("Other.Target", 100, new MutationContext(new Random(0))).Save(StatePath);

        Assert.Null(FuzzerState.Load(StatePath, Target, out var description));
        Assert.Equal("ignored: saved by the target Other.Target", description);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"version":2,"target":"Samples.Targets.FuzzingTargets.SectionSettings"}""")]
    [InlineData("""{"version":1,"target":"Samples.Targets.FuzzingTargets.SectionSettings","cmpDictionary":["\\q"]}""")]
    [InlineData("null")]
    public void Load_InvalidFile_IsIgnored(string content)
    {
        File.WriteAllText(StatePath, content);

        Assert.Null(FuzzerState.Load(StatePath, Target, out var description));
        Assert.StartsWith("ignored: ", description, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_NullDictionaries_AreEmpty()
    {
        File.WriteAllText(StatePath, """{"version":1,"target":"Samples.Targets.FuzzingTargets.SectionSettings","currentMaxLength":50,"cmpDictionary":null,"autoDictionary":null}""");

        var state = FuzzerState.Load(StatePath, Target, out var description);
        Assert.NotNull(state);
        Assert.Equal("lim: 50, 0 comparison word(s), 0 auto dictionary word(s)", description);
    }

    [Fact]
    public void Merge_KeepsTheLargestLength_AndTheWordsOfEachWorkerInTurn()
    {
        var states = new[]
        {
            new FuzzerState { Target = Target, CurrentMaxLength = 10, CmpDictionary = ["a", "b", "c"], AutoDictionary = ["x"] },
            new FuzzerState { Target = Target, CurrentMaxLength = 30, CmpDictionary = ["b", "d"], AutoDictionary = [] },
            new FuzzerState { Target = Target, CurrentMaxLength = 20, CmpDictionary = ["e"], AutoDictionary = ["x", "y"] },
        };

        var merged = FuzzerState.Merge(states);

        Assert.Equal(Target, merged.Target);
        Assert.Equal(30, merged.CurrentMaxLength);
        Assert.Equal(["a", "b", "e", "d", "c"], merged.CmpDictionary);
        Assert.Equal(["x", "y"], merged.AutoDictionary);
    }

    [Fact]
    public void Merge_StopsAtTheCapacityOfTheDictionaries()
    {
        var capacity = MutationContext.CmpDictionaryCapacity;
        var states = Enumerable.Range(0, 3)
            .Select(worker => new FuzzerState { Target = Target, CmpDictionary = [.. Enumerable.Range(0, capacity).Select(i => worker + "-" + i)] })
            .ToList();

        var merged = FuzzerState.Merge(states);

        Assert.Equal(capacity, merged.CmpDictionary.Count);

        // Each worker keeps a third of the words
        Assert.Equal(capacity / 3, merged.CmpDictionary.Count(w => w.StartsWith("2-", StringComparison.Ordinal)), tolerance: 1);
    }
}
