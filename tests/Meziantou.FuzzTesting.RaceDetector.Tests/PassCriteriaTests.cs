namespace Meziantou.FuzzTesting.RaceDetector.Tests;

/// <summary>
/// The pass criteria of docs/race-detector-spec.md. They need many runs, so there are fewer of them by default. The release
/// sets MEZIANTOU_RACE_RELEASE_TESTS to 1, to have the numbers of the specification.
/// </summary>
public sealed class PassCriteriaTests : IDisposable
{
    private static readonly bool s_isRelease = Environment.GetEnvironmentVariable("MEZIANTOU_RACE_RELEASE_TESTS") == "1";

    private readonly Tool _tool = new();

    public void Dispose() => _tool.Dispose();

    [Theory]
    [InlineData("LostUpdate", "Counter.Value")]
    [InlineData("SharedDictionary", "System.Collections.Generic.Dictionary")]
    [InlineData("HiddenByCounter", "Counter.Value")]
    public async Task PlantedRace_IsAlwaysFound(string name, string member)
    {
        var results = await Execution.RunManyAsync(s_isRelease ? 40 : 10, name);

        Assert.All(results, result =>
        {
            Assert.NotEmpty(result.Races);
            Assert.All(result.Races.SelectMany(race => race.Accesses), access => Assert.Contains(member, access.Field, StringComparison.Ordinal));
            Assert.Empty(result.PossibleDeadlocks);
        });
    }

    [Fact]
    public async Task PlantedDeadlock_IsAlwaysFound()
    {
        var results = await Execution.RunManyAsync(s_isRelease ? 40 : 10, "LockOrder");

        Assert.All(results, result =>
        {
            Assert.Empty(result.Races);
            Assert.Single(result.PossibleDeadlocks.Concat(result.Deadlocks));
        });
    }

    /// <summary>Half of the runs have random delays.</summary>
    [Theory]
    [InlineData("LostUpdate", "--lock")]
    [InlineData("SharedDictionary", "--ordered")]
    [InlineData("HiddenByCounter", "--ordered")]
    [InlineData("OrderedByCounter", "")]
    [InlineData("LockOrder", "--ordered")]
    [InlineData("CheckThenAct", "")]
    [InlineData("AwaitAtomicity", "")]
    [InlineData("UseAfterClose", "")]
    [InlineData("OrderedLocks", "AsyncLockOrder")]
    public async Task CorrectProgram_IsAlwaysSilent(string name, string option)
    {
        for (var i = 0; i < (s_isRelease ? 50 : 5); i += 5)
        {
            var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Execution.RunWithAndWithoutDelaysAsync(name, option)));

            Assert.All(results.SelectMany(result => result), result =>
            {
                Assert.Empty(result.Races);
                Assert.Empty(result.PossibleDeadlocks);
                Assert.Empty(result.Deadlocks);
            });
        }
    }

    /// <summary>A single input has the race. It is at another place each time.</summary>
    [Fact]
    public async Task InputOfTheRace_IsAlwaysTheRightOne()
    {
        const int InputCount = 20;
        for (var i = 0; i < (s_isRelease ? 100 : 5); i++)
        {
            var inputs = Enumerable.Range(0, InputCount)
                .Select(index => _tool.WriteFile($"{i}/{index:00}", index == i % InputCount ? "FAST"u8 : "SLOW"u8))
                .ToArray();

            var (exitCode, output) = await _tool.RaceAsync("InputGated", inputs);

            Assert.Equal(1, exitCode);
            Assert.Contains($"Input: {inputs[i % InputCount]} (4 bytes)", output, StringComparison.Ordinal);
            Assert.DoesNotContain(inputs[(i + 1) % InputCount], output, StringComparison.Ordinal);
        }
    }
}
