namespace Meziantou.FuzzTesting.RaceDetector.Tests;

/// <summary>The rewritten code must do the same thing as the original one.</summary>
public sealed class RandomProgramTests : IDisposable
{
    private const int ProgramCount = 500;

    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("race-programs-");

    public void Dispose() => _directory.Delete(recursive: true);

    /// <summary>The seeds are always the same, so that a failure can be reproduced.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task RandomPrograms_GiveTheSameOutput(int seed)
    {
        var path = Path.Combine(_directory.FullName, "RandomPrograms.dll");
        var generation = await Execution.StartAsync(library: null, variables: [], "GenerateRandomPrograms", path, seed.ToString(CultureInfo.InvariantCulture), ProgramCount.ToString(CultureInfo.InvariantCulture));
        Assert.Equal("", generation.Error);

        var results = await Task.WhenAll(
            Execution.StartAsync(library: null, variables: [], "RandomPrograms", path),
            Execution.StartAsync(library: null, variables: new() { ["DOTNET_JITMinOpts"] = "1" }, "RandomPrograms", path),
            Execution.RunWithAsync(new() { ["MEZIANTOU_RACE_INCLUDE"] = "RandomPrograms" }, "RandomPrograms", path));
        var outputs = results.Select(result => result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries)).ToArray();

        Assert.All(outputs, output => Assert.Equal(ProgramCount, output.Length));
        // The optimizations of .NET 10 can move the check of a null reference after a call, so a few programs have two right results
        Assert.InRange(outputs[0].Zip(outputs[1]).Count(pair => pair.First != pair.Second), 0, ProgramCount / 100);
        Assert.All(outputs[2].Index(), program => Assert.Contains(program.Item, new[] { outputs[0][program.Index], outputs[1][program.Index] }));
        Assert.Empty(results[2].Races);
        Assert.Contains(results[2].OfKind("checked"), module => Path.GetFileName(module.GetProperty("module").GetString()) == "RandomPrograms.dll");
    }
}
