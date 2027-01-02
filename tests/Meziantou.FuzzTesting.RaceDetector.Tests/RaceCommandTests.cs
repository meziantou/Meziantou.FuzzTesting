using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Meziantou.FuzzTesting.Engine.Races;

namespace Meziantou.FuzzTesting.RaceDetector.Tests;

/// <summary><c>dotnet fuzz race</c>, and <c>dotnet fuzz repro</c> on what it saves.</summary>
public sealed partial class RaceCommandTests : IDisposable
{
    private const int Success = 0;
    private const int Found = 1;
    private const int Error = 2;
    private const string CounterRace = "==race== Samples.Targets.RaceTargets.Counter.Value";

    private readonly Tool _tool = new();

    public void Dispose() => _tool.Dispose();

    /// <summary>A single input out of 1,000 shows the race.</summary>
    [Fact]
    public async Task Race_GivesTheInput_ThenRepro()
    {
        for (var i = 0; i < 999; i++)
        {
            _tool.WriteFile($"inputs/{i}", Encoding.UTF8.GetBytes($"SLOW{i}"));
        }

        var culprit = _tool.WriteFile("inputs/culprit", "FAST, the culprit"u8);

        var (exitCode, output) = await _tool.RaceAsync("InputGated", Path.GetDirectoryName(culprit)!);

        Assert.Equal(Found, exitCode);
        Assert.Contains("Running 1000 input(s)", output, StringComparison.Ordinal);
        Assert.Contains(CounterRace, output, StringComparison.Ordinal);
        Assert.Contains($"Input: {culprit} (17 bytes)", output, StringComparison.Ordinal);
        Assert.Contains("1 race(s), 0 publication(s)", output, StringComparison.Ordinal);
        var saved = Assert.Single(_tool.SavedInputs);
        Assert.StartsWith("race-", Path.GetFileName(saved), StringComparison.Ordinal);
        Assert.Equal("FAST, the culprit"u8, File.ReadAllBytes(saved));
        var report = File.ReadAllText(saved + ".txt");
        Assert.Equal(2, ReportedLine().Count(report.Split("Also between")[0]));

        (exitCode, output) = await _tool.ReproAsync("InputGated", saved);
        Assert.Equal(Found, exitCode);
        Assert.Contains("RACE: " + saved, output, StringComparison.Ordinal);
    }

    [GeneratedRegex(@"at Samples\.Targets\.RaceTargets\.Increment\.Run in .*RaceTargets\.cs:line [0-9]+", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ReportedLine();

    [Fact]
    public async Task Repro_OfAnInputWithoutRace_IsOk()
    {
        var input = _tool.WriteFile("race-0123456789abcdef", "SLOW"u8);

        var (exitCode, output) = await _tool.ReproAsync("InputGated", input);

        Assert.Equal(Success, exitCode);
        Assert.Contains("the race was not seen again in 20 attempts", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("AlwaysLocked")]
    [InlineData("InputGated")] // Its only seed is correct
    public async Task WithoutRace_IsASuccess(string target)
    {
        var (exitCode, output) = await _tool.RaceAsync(target, "--repeat", "20");

        Assert.Equal(Success, exitCode);
        Assert.Contains("Running 1 input(s) with the race detector, 20 times each", output, StringComparison.Ordinal);
        Assert.Contains("0 race(s), 0 publication(s)", output, StringComparison.Ordinal);
        Assert.Empty(_tool.SavedInputs);
    }

    [Fact]
    public async Task RaceBetweenTwoInputs_NamesBoth_ThenRepro()
    {
        var start = _tool.WriteFile("1", "start"u8);
        var between = _tool.WriteFile("2", "nothing"u8);
        var use = _tool.WriteFile("3", "use"u8);

        var (exitCode, output) = await _tool.RaceAsync("WorkLeftRunning", start, between, use);

        Assert.Equal(Found, exitCode);
        Assert.Contains($"Input: {start} (5 bytes), then {use} (3 bytes)", output, StringComparison.Ordinal);
        Assert.Contains($"for the input {start}", output, StringComparison.Ordinal);
        Assert.Contains($"for the input {use}", output, StringComparison.Ordinal);
        var saved = Assert.Single(_tool.SavedInputs);
        Assert.Equal("use"u8, File.ReadAllBytes(saved));

        // The input alone doesn't show it: the report has the other one
        (exitCode, _) = await _tool.ReproAsync("WorkLeftRunning", saved);
        Assert.Equal(Found, exitCode);
    }

    [Theory]
    [InlineData("failfast", "failfast-")]
    [InlineData("overflow", "stackoverflow-")]
    [InlineData("hang", "timeout-")]
    [InlineData("exit", "exit-")]
    public async Task CrashAfterARace_KeepsBoth(string input, string crash)
    {
        // The timeout is multiplied by 10
        var (exitCode, output) = await _tool.RaceAsync("RaceThenCrash", "--timeout", "500ms", _tool.WriteFile("input", Encoding.UTF8.GetBytes(input)));

        Assert.Equal(Found, exitCode);
        Assert.Contains(CounterRace, output, StringComparison.Ordinal);
        Assert.Equal(2, _tool.SavedInputs.Count());
        if (input == "overflow" && OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.X64 && output.Contains("The process exited with code 138", StringComparison.Ordinal))
        {
            // The stack can end inside the detector. .NET then doesn't say that it is an overflow, and the process gets a bus error
            crash = "exit-";
        }

        Assert.Single(_tool.SavedInputs, path => Path.GetFileName(path).StartsWith(crash, StringComparison.Ordinal));
        Assert.Single(_tool.SavedInputs, path => Path.GetFileName(path).StartsWith("race-", StringComparison.Ordinal));
    }

    /// <summary>What the detector needs is not counted against the target.</summary>
    [Theory]
    [InlineData(150, Success)]
    [InlineData(1500, Found)]
    public async Task MemoryLimit_IsTheOneOfTheTarget(int megabytes, int expected)
    {
        var (exitCode, output) = await _tool.RaceAsync("Allocate", "--memory-limit", "256MB", _tool.WriteFile("input", BitConverter.GetBytes(megabytes * 1024 * 1024)));

        Assert.Equal(expected, exitCode);
        Assert.Equal(expected == Found, output.Contains("CRASH", StringComparison.Ordinal));
    }

    /// <summary>The detector allocates objects to look at the values whose type is a parameter.</summary>
    [Fact]
    public async Task AllocationLimit_IgnoresTheDetector()
    {
        var (exitCode, output) = await _tool.RaceAsync("GenericField", _tool.WriteFile("input", "x"u8));

        Assert.Equal(Success, exitCode);
        Assert.DoesNotContain("CRASH", output, StringComparison.Ordinal);
    }

    /// <summary>The race is in an assembly that is not checked by default.</summary>
    [Fact]
    public async Task Include_IsNeededByRepro()
    {
        foreach (var file in new[] { "Samples.Targets.dll", "Samples.Targets.pdb", "Meziantou.FuzzTesting.Abstractions.dll" })
        {
            _tool.WriteFile("package/" + file, File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, file)));
        }

        var assembly = _tool.GetPath(Path.Combine("package", "Samples.Targets.dll"));
        _tool.WriteFile("package/Samples.Targets.deps.json",
            """
            {
              "runtimeTarget": { "name": ".NETCoreApp" },
              "targets": { ".NETCoreApp": { "Samples.Targets/1.0.0": {} } },
              "libraries": { "Samples.Targets/1.0.0": { "type": "package", "serviceable": false, "sha512": "" } }
            }
            """u8);
        string[] target = ["--assembly", assembly, "--target", "InputGated"];

        var (exitCode, output) = await _tool.RunAsync(["race", .. target, "--output", _tool.GetPath("output"), "--include", "Samples.*", "--exclude", "Other", _tool.WriteFile("input", "FAST"u8)]);

        Assert.Equal(Found, exitCode);
        var saved = Assert.Single(_tool.SavedInputs);
        Assert.Contains($"--target InputGated --include \"Samples.*\" --exclude \"Other\" \"{saved}\"", output, StringComparison.Ordinal);

        (exitCode, _) = await _tool.RunAsync(["repro", .. target, "--include", "Samples.*", "--exclude", "Other", saved]);
        Assert.Equal(Found, exitCode);

        (exitCode, output) = await _tool.RunAsync(["repro", .. target, saved]);
        Assert.Equal(Error, exitCode);
        Assert.Contains("nothing was checked", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("*.RaceTargets.Counter.Value", Success)]
    [InlineData("Samples.Targets.RaceTargets.Increment.*  # known", Success)]
    [InlineData("# *", Found)]
    [InlineData("*.Other", Found)]
    public async Task Suppress_HidesTheRaces(string pattern, int expected)
    {
        var file = _tool.WriteFile("suppressions.txt", Encoding.UTF8.GetBytes("# Comment\n\n" + pattern + "\n"));

        var (exitCode, output) = await _tool.RaceAsync("InputGated", "--suppress", file, _tool.WriteFile("input", "FAST"u8));

        Assert.Equal(expected, exitCode);
        Assert.Contains(expected == Success ? "0 race(s), 0 publication(s), 0 deadlock(s), 1 suppressed" : "1 race(s), 0 publication(s)", output, StringComparison.Ordinal);
        Assert.Equal(expected == Success ? 0 : 1, _tool.SavedInputs.Count());
    }

    [Theory]
    [InlineData(false, Success)]
    [InlineData(true, Found)]
    public async Task Publication_IsOnlyAFindingOnDemand(bool option, int expected)
    {
        string[] arguments = [.. option ? ["--publication"] : Array.Empty<string>(), _tool.WriteFile("input", "x"u8)];

        var (exitCode, output) = await _tool.RaceAsync("Publication", arguments);

        Assert.Equal(expected, exitCode);
        Assert.Contains("==publication== Samples.Targets.RaceTargets.s_published", output, StringComparison.Ordinal);
        Assert.Contains("0 race(s), 1 publication(s)", output, StringComparison.Ordinal);
        Assert.Empty(_tool.SavedInputs);
    }

    [Fact]
    public async Task Seed_IsInTheReport_AndUsedByRepro()
    {
        var (exitCode, _) = await _tool.RaceAsync("InputGated", "--delay", "--seed", "42", _tool.WriteFile("input", "FAST"u8));

        Assert.Equal(Found, exitCode);
        var saved = Assert.Single(_tool.SavedInputs);
        Assert.Contains("Seed of the delays: 42", File.ReadAllText(saved + ".txt"), StringComparison.Ordinal);

        (exitCode, var output) = await _tool.ReproAsync("InputGated", saved);
        Assert.Equal(Found, exitCode);
        Assert.Contains("Seed of the delays: 42", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LockOrder_GivesTheInput_ThenRepro()
    {
        var correct = _tool.WriteFile("correct", "SAME"u8);
        var culprit = _tool.WriteFile("culprit", "SWAP!"u8);

        var (exitCode, output) = await _tool.RaceAsync("LockOrder", correct, culprit);

        Assert.Equal(Found, exitCode);
        Assert.Contains("deadlock== Samples.Targets.RaceTargets.Account.Gate", output, StringComparison.Ordinal);
        Assert.Contains($"Input: {culprit} (5 bytes)", output, StringComparison.Ordinal);
        Assert.Contains("0 race(s), 0 publication(s), 1 deadlock(s)", output, StringComparison.Ordinal);
        var saved = Assert.Single(_tool.SavedInputs);
        Assert.StartsWith("deadlock-", Path.GetFileName(saved), StringComparison.Ordinal);

        (exitCode, output) = await _tool.ReproAsync("LockOrder", saved);
        Assert.Equal(Found, exitCode);
        Assert.Contains("DEADLOCK: " + saved, output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NoDeadlocks_OnlyLooksForRaces()
    {
        var input = _tool.WriteFile("culprit", "SWAP"u8);

        var (exitCode, output) = await _tool.RaceAsync("LockOrder", "--no-deadlocks", input);

        Assert.Equal(Success, exitCode);
        Assert.Contains("0 race(s), 0 publication(s), 0 deadlock(s)", output, StringComparison.Ordinal);
    }

    /// <summary>A program that can't end because of its bug must not block the command.</summary>
    [Fact]
    public async Task CommandWhoseThreadsAreBlocked_IsStopped()
    {
        var (exitCode, output) = await _tool.RunAsync("race", "--", "dotnet", Path.Combine(AppContext.BaseDirectory, "RaceDetector.Targets.dll"), "BlockedLocks", "ForEver");

        Assert.Equal(Found, exitCode);
        Assert.Contains("==deadlock== lock 0, lock 1", output, StringComparison.Ordinal); // The locks come from tuples
        Assert.Contains("the command was stopped", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("LostUpdate", Found, "1 race(s), 0 publication(s)")]
    [InlineData("Nothing", Error, "0 race(s), 0 publication(s)")] // The exit code of the command
    [InlineData("Probe", Success, "0 race(s), 0 publication(s)")]
    public async Task Command_IsChecked(string program, int expected, string summary)
    {
        var (exitCode, output) = await _tool.RunAsync("race", "--", "dotnet", Tool.ProgramPath, program);

        Assert.Equal(expected, exitCode);
        Assert.Contains(summary, output, StringComparison.Ordinal);
    }

    /// <summary>A server only ends with Ctrl+C.</summary>
    [Fact]
    public async Task InterruptedCommand_WritesWhatWasFound()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "A test can't send Ctrl+C to a single process on Windows");
        var file = _tool.GetPath("found");

        var (exitCode, output) = await _tool.RunAsync(WaitForFileAsync(file), ["race", "--", "dotnet", Tool.ProgramPath, "LostUpdateThenWait", file]);

        Assert.Equal(Found, exitCode);
        Assert.Contains("==race== RaceDetector.Targets.PlantedBugs.Counter.Value", output, StringComparison.Ordinal);
        Assert.Contains("The command was stopped", output, StringComparison.Ordinal);
        Assert.Contains("1 race(s), 0 publication(s)", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CanceledCommand_GivesWhatWasFound()
    {
        var file = _tool.GetPath("found");
        var options = new RaceRunnerOptions { Detector = new() { LibraryPath = DetectorLibrary.GetPath() } };
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        var run = RaceRunner.RunCommandAsync(options, ["dotnet", Tool.ProgramPath, "LostUpdateThenWait", file], cancellation.Token);
        await WaitForFileAsync(file);
        await cancellation.CancelAsync();
        var result = await run;

        Assert.Single(result.Findings);
        Assert.True(result.HasRaces);
        Assert.Null(result.CommandExitCode);
    }

    /// <summary>It must not say that there is no race.</summary>
    [Fact]
    public async Task CommandCanceledBeforeItsStart_HasNoResult()
    {
        var options = new RaceRunnerOptions { Detector = new() { LibraryPath = DetectorLibrary.GetPath() } };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RaceRunner.RunCommandAsync(options, ["dotnet", Tool.ProgramPath, "LostUpdate"], new CancellationToken(canceled: true)));
    }

    private static async Task WaitForFileAsync(string path)
    {
        while (!File.Exists(path))
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
    }

    /// <summary>Two processes have the same race: it is a single problem.</summary>
    [Fact]
    public async Task ChildProcessesOfACommand_AreChecked()
    {
        var (exitCode, output) = await _tool.RunAsync("race", "--", "dotnet", Tool.ProgramPath, "Children");

        Assert.Equal(Found, exitCode);
        Assert.Contains("==race== RaceDetector.Targets.PlantedBugs.Counter.Value", output, StringComparison.Ordinal);
        Assert.Contains("1 race(s), 0 publication(s)", output, StringComparison.Ordinal);
        var count = CountLine().Match(output);
        Assert.InRange(int.Parse(count.Groups["count"].ValueSpan, CultureInfo.InvariantCulture), 2, int.MaxValue);
    }

    [GeneratedRegex("^Seen: (?<count>[0-9]+) time", RegexOptions.ExplicitCapture | RegexOptions.Multiline, matchTimeoutMilliseconds: 1000)]
    private static partial Regex CountLine();

    /// <summary>It must never say that there is no race when nothing was checked.</summary>
    [Theory]
    [InlineData("DOTNET_EnableDiagnostics", "0", "DOTNET_EnableDiagnostics=0 disables the profilers")]
    [InlineData("DOTNET_EnableDiagnostics_Profiler", "0", "DOTNET_EnableDiagnostics_Profiler=0 disables the profilers")]
    [InlineData("CORECLR_ENABLE_PROFILING", "1", "Another profiler is configured")]
    [InlineData("MEZIANTOU_RACE_LIBRARY", "missing", "was not found")]
    public async Task DetectorThatCannotWork_IsAnError(string variable, string value, string message)
    {
        _tool.Variables[variable] = value;
        if (variable == "CORECLR_ENABLE_PROFILING")
        {
            // The tool itself must start
            _tool.Variables["CORECLR_PROFILER"] = "{00000000-0000-0000-0000-000000000001}";
        }

        foreach (var (exitCode, output) in new[]
        {
            await _tool.RaceAsync("InputGated", _tool.WriteFile("input", "FAST"u8)),
            await _tool.RunAsync("race", "--", "dotnet", Tool.ProgramPath, "LostUpdate"),
        })
        {
            Assert.Equal(Error, exitCode);
            Assert.Contains(message, output, StringComparison.Ordinal);
            Assert.DoesNotContain("0 race(s)", output, StringComparison.Ordinal);
        }
    }

    /// <summary>The folder of an installed tool is often longer than what Windows accepts to load a library.</summary>
    [Fact]
    public async Task LibraryWithALongPath_IsLoaded()
    {
        var library = _tool.Variables["MEZIANTOU_RACE_LIBRARY"];
        var folder = new string('a', 100);
        var path = _tool.WriteFile(Path.Combine(folder, folder, folder, Path.GetFileName(library)), await File.ReadAllBytesAsync(library, TestContext.Current.CancellationToken));
        Assert.True(path.Length > 300, path);
        _tool.Variables["MEZIANTOU_RACE_LIBRARY"] = path;

        var (exitCode, output) = await _tool.RunAsync("race", "--", "dotnet", Tool.ProgramPath, "LostUpdate");

        Assert.Equal(Found, exitCode);
        Assert.Contains("1 race(s), 0 publication(s)", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LibraryThatCannotBeLoaded_IsAnError()
    {
        _tool.Variables["MEZIANTOU_RACE_LIBRARY"] = _tool.WriteFile("library", "not a library"u8);

        var (exitCode, output) = await _tool.RaceAsync("InputGated", _tool.WriteFile("input", "FAST"u8));

        Assert.Equal(Error, exitCode);
        Assert.Contains("The race detector is not active", output, StringComparison.Ordinal);

        (exitCode, output) = await _tool.RunAsync("race", "--", "dotnet", Tool.ProgramPath, "LostUpdate");

        Assert.Equal(Error, exitCode);
        Assert.Contains("The race detector was not loaded by any process", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NoCheckedAssembly_IsAnError()
    {
        var (exitCode, output) = await _tool.RaceAsync("InputGated", "--exclude", "*", _tool.WriteFile("input", "FAST"u8));

        Assert.Equal(Error, exitCode);
        Assert.Contains("nothing was checked", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--seed needs --delay", "--seed", "1")]
    [InlineData("--repeat must be 1 or more", "--repeat", "0")]
    [InlineData("not found", "--suppress", "missing.txt")]
    [InlineData("Input 'missing' not found", "missing")]
    public async Task InvalidOptions_AreErrors(string message, params string[] arguments)
    {
        var (exitCode, output) = await _tool.RaceAsync("InputGated", arguments);

        Assert.Equal(Error, exitCode);
        Assert.Contains(message, output, StringComparison.Ordinal);
    }
}
