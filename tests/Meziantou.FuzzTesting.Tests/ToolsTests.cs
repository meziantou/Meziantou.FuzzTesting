using System.Text;
using Meziantou.FuzzTesting.Engine;
using Meziantou.FuzzTesting.Engine.Tools;
using Samples.Targets;

namespace Meziantou.FuzzTesting.Tests;

public sealed class ToolsTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("fuzz-tools-").FullName;
    private readonly string _targetPath;
    private readonly List<string> _log = [];

    public ToolsTests()
    {
        // Copy the samples alone, so only them are instrumented
        var source = typeof(FuzzingTargets).Assembly.Location;
        var targetDirectory = Path.Combine(_directory, "target");
        Directory.CreateDirectory(targetDirectory);
        _targetPath = Path.Combine(targetDirectory, Path.GetFileName(source));
        File.Copy(source, _targetPath);
        File.Copy(Path.ChangeExtension(source, ".pdb"), Path.ChangeExtension(_targetPath, ".pdb"));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private void Log(string line)
    {
        lock (_log)
        {
            _log.Add(line);
            TestContext.Current.TestOutputHelper?.WriteLine(line);
        }
    }

    private string WriteInputs(string name, params string[] inputs)
    {
        var directory = Path.Combine(_directory, name);
        Directory.CreateDirectory(directory);
        for (var i = 0; i < inputs.Length; i++)
        {
            File.WriteAllText(Path.Combine(directory, "input" + i.ToString(System.Globalization.CultureInfo.InvariantCulture)), inputs[i]);
        }

        return directory;
    }

    [Fact]
    public void Minimize_ShrinksTheInput()
    {
        var input = Path.Combine(_directory, "crash");
        File.WriteAllText(input, "Xyz: this input is longer than needed");
        var result = CrashMinimizer.Run(new CrashMinimizerOptions { TargetAssemblyPath = _targetPath, TargetName = "ThrowIfStartsWithX", InputPath = input, Log = Log }, TestContext.Current.CancellationToken);

        Assert.Equal("X"u8.ToArray(), result.Input);
        Assert.Equal(input + ".min", result.OutputPath);
        Assert.Equal("X"u8.ToArray(), File.ReadAllBytes(result.OutputPath));
        Assert.Equal(CrashKind.Exception, result.Crash.Kind);
        Assert.InRange(result.Executions, 1, 1000);
    }

    [Fact]
    public void Minimize_SimplifiesBytes()
    {
        // MagicBytes needs 4 bytes: the length can't go down, but the 5th byte is removed
        var input = Path.Combine(_directory, "crash");
        File.WriteAllText(input, "FUZZ!");
        var output = Path.Combine(_directory, "minimized");
        var result = CrashMinimizer.Run(new CrashMinimizerOptions { TargetAssemblyPath = _targetPath, TargetName = "MagicBytes", InputPath = input, OutputPath = output, Log = Log }, TestContext.Current.CancellationToken);
        Assert.Equal("FUZZ"u8.ToArray(), result.Input);
        Assert.True(File.Exists(output));
    }

    [Fact]
    public void Minimize_RespectsTheBudget()
    {
        var input = Path.Combine(_directory, "crash");
        File.WriteAllText(input, "X" + new string('a', 200));
        var result = CrashMinimizer.Run(new CrashMinimizerOptions { TargetAssemblyPath = _targetPath, TargetName = "ThrowIfStartsWithX", InputPath = input, MaxExecutions = 3 }, TestContext.Current.CancellationToken);
        Assert.Equal(3, result.Executions);
        Assert.True(result.Input.Length < 201);
    }

    [Fact]
    public void Minimize_InputThatDoesNotCrash_Throws()
    {
        var input = Path.Combine(_directory, "ok");
        File.WriteAllText(input, "abc");
        var exception = Assert.Throws<FuzzerException>(() => CrashMinimizer.Run(new CrashMinimizerOptions { TargetAssemblyPath = _targetPath, TargetName = "ThrowIfStartsWithX", InputPath = input }, TestContext.Current.CancellationToken));
        Assert.Contains("does not crash", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void CorpusMinimizer_KeepsOneInputPerFeature()
    {
        var corpus1 = WriteInputs("corpus1", "abcd", "efgh", "Fxyz", "FUxyz");
        var corpus2 = WriteInputs("corpus2", "", "FUxy", "FUZx", "FUZZ", "Fxyz");
        var output = Path.Combine(_directory, "merged");
        var result = CorpusMinimizer.Run(new CorpusMinimizerOptions { TargetAssemblyPath = _targetPath, TargetName = "MagicBytes", Inputs = [corpus1, corpus2], OutputDirectory = output, Log = Log }, TestContext.Current.CancellationToken);

        Assert.Equal(9, result.InputCount);
        Assert.Equal(1, result.CrashCount);
        var selected = Directory.GetFiles(output).Select(f => Encoding.UTF8.GetString(File.ReadAllBytes(f))).Order(StringComparer.Ordinal).ToArray();

        // "" (length < 4), one of "abcd"/"efgh", "Fxyz", "FUxy" (smaller than "FUxyz"), "FUZx"
        Assert.Equal(5, selected.Length);
        Assert.Equal(result.SelectedFiles.Count, selected.Length);
        Assert.Contains("", selected);
        Assert.Contains("Fxyz", selected);
        Assert.Contains("FUxy", selected);
        Assert.Contains("FUZx", selected);
        Assert.DoesNotContain("FUxyz", selected);
        Assert.DoesNotContain("FUZZ", selected);
        Assert.Single(selected, s => s is "abcd" or "efgh");
        Assert.True(result.SelectedSize < result.InputSize);
    }

    [Fact]
    public void CorpusMinimizer_ParallelJobsSelectTheSameInputs()
    {
        // With duplicates, and inputs that crash ("FUZZ")
        var values = Enumerable.Range(0, 60).Select(i => (i % 6) switch { 0 => "F" + i, 1 => "FU" + i, 2 => "FUZ" + i, 3 => "FUZZ" + (i % 4), 4 => "abcd" + i, _ => "FUxy" }).ToArray();
        var corpus = WriteInputs("corpus", values);
        var sequential = Run(jobs: 1);
        var parallel = Run(jobs: 4);

        Assert.True(sequential.CrashCount > 1);
        Assert.Equal(sequential.CrashCount, parallel.CrashCount);
        Assert.Equal(sequential.InputCount, parallel.InputCount);
        Assert.Equal(sequential.FeatureCount, parallel.FeatureCount);
        Assert.Equal(sequential.SelectedFiles.Select(Path.GetFileName), parallel.SelectedFiles.Select(Path.GetFileName));

        CorpusMinimizerResult Run(int jobs) => CorpusMinimizer.Run(new CorpusMinimizerOptions { TargetAssemblyPath = _targetPath, TargetName = "MagicBytes", Inputs = [corpus], OutputDirectory = Path.Combine(_directory, "merged" + jobs), Jobs = jobs, Log = Log }, TestContext.Current.CancellationToken);
    }

    [Fact]
    public void Coverage_ReportsCoveredBlocksAndLines()
    {
        var inputs = WriteInputs("corpus", "abcd", "Fxyz");
        var output = Path.Combine(_directory, "report");
        var report = CoverageReporter.Run(new CoverageReporterOptions { TargetAssemblyPath = _targetPath, TargetName = "MagicBytes", Inputs = [inputs], OutputDirectory = output, Log = Log }, TestContext.Current.CancellationToken);

        Assert.Equal(2, report.InputCount);
        Assert.Equal(0, report.CrashCount);
        var method = Assert.Single(report.Methods, m => m.Method.EndsWith("FuzzingTargets::MagicBytes", StringComparison.Ordinal));
        Assert.InRange(method.CoveredBlockCount, 2, method.BlockCount - 1);
        Assert.EndsWith("FuzzingTargets.cs", method.Document, StringComparison.Ordinal);

        // Other targets were not run
        Assert.All(report.Methods.Where(m => m.Method.EndsWith("FuzzingTargets::NestedInts", StringComparison.Ordinal)), m => Assert.Equal(0, m.CoveredBlockCount));
        Assert.True(report.CoveredBlockCount < report.BlockCount);

        var lines = report.GetLines().Single(d => d.Key.EndsWith("FuzzingTargets.cs", StringComparison.Ordinal)).Value;
        Assert.Contains(lines.Values, v => v == LineCoverage.Covered);
        Assert.Contains(lines.Values, v => v == LineCoverage.NotCovered);

        var text = File.ReadAllText(Path.Combine(output, "coverage.txt"));
        Assert.Contains("FuzzingTargets::MagicBytes", text, StringComparison.Ordinal);
        Assert.Contains("Inputs: 2", text, StringComparison.Ordinal);
        var html = File.ReadAllText(Path.Combine(output, "coverage.html"));
        Assert.StartsWith("<!DOCTYPE html>", html, StringComparison.Ordinal);
        Assert.Contains("class=\"covered\"", html, StringComparison.Ordinal);
        Assert.Contains("class=\"notcovered\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Coverage_MoreInputs_MoreCoverage()
    {
        var small = CoverageReporter.Run(new CoverageReporterOptions { TargetAssemblyPath = _targetPath, TargetName = "MagicBytes", Inputs = [WriteInputs("small", "abcd")] }, TestContext.Current.CancellationToken);
        var large = CoverageReporter.Run(new CoverageReporterOptions { TargetAssemblyPath = _targetPath, TargetName = "MagicBytes", Inputs = [WriteInputs("large", "abcd", "FUZx", "FUZZ")] }, TestContext.Current.CancellationToken);
        Assert.True(large.CoveredBlockCount > small.CoveredBlockCount, $"{large.CoveredBlockCount} > {small.CoveredBlockCount}");
        Assert.Equal(1, large.CrashCount);
    }

    [Fact]
    public void InputFiles_MissingPath_Throws()
    {
        Assert.Throws<FileNotFoundException>(() => InputFiles.Enumerate([Path.Combine(_directory, "missing")]));
    }

    [Fact]
    public void InputFiles_SkipsReportsAndHiddenFiles()
    {
        var directory = Path.Combine(_directory, "inputs");
        Directory.CreateDirectory(directory);
        foreach (var name in new[] { "b", "a", "exception-1234.txt", ".DS_Store", ".0123.tmp" })
        {
            File.WriteAllText(Path.Combine(directory, name), "x");
        }

        Assert.Equal([Path.Combine(directory, "a"), Path.Combine(directory, "b")], InputFiles.Enumerate([directory]));
    }

    [Fact]
    public void Parallel_FindsCrash_AndSharesTheCorpus()
    {
        var options = new FuzzerOptions
        {
            TargetAssemblyPath = _targetPath,
            TargetName = "FuzzingTargets.MagicBytes",
            OutputDirectory = Path.Combine(_directory, "output"),
            MaxExecutions = 400_000,
            MaxTime = TimeSpan.FromMinutes(3),
            Seed = 1,
            StopOnFirstCrash = true,
            Jobs = 2,
            Log = Log,
        };

        var result = Fuzzer.Run(options, TestContext.Current.CancellationToken);
        Assert.Equal(FuzzerStopReason.Crash, result.StopReason);
        Assert.Equal("Found FUZZ", Assert.Single(result.Crashes).Crash.Message);
        Assert.Equal(2, result.Stats.Workers);
        Assert.Contains(_log, line => line.StartsWith("[0] ", StringComparison.Ordinal));
        Assert.Contains(_log, line => line.StartsWith("[1] ", StringComparison.Ordinal));
        Assert.True(File.Exists(Path.Combine(result.OutputDirectory, "fuzzer-stats.json")));
    }

    [Fact]
    public void Parallel_WorkersLoadTheInputsOfTheOthers()
    {
        var options = new FuzzerOptions
        {
            TargetAssemblyPath = _targetPath,
            TargetName = "FuzzingTargets.Switch",
            OutputDirectory = Path.Combine(_directory, "output"),
            MaxExecutions = 40_000,
            MaxTime = TimeSpan.FromMinutes(3),
            Seed = 1,
            Jobs = 3,
            CorpusSyncInterval = TimeSpan.FromMilliseconds(100),
            Log = Log,
        };

        var result = Fuzzer.Run(options, TestContext.Current.CancellationToken);
        Assert.Equal(FuzzerStopReason.MaxExecutions, result.StopReason);
        Assert.InRange(result.Stats.Executions, 40_000, 41_000);
        Assert.Equal(Directory.GetFiles(result.CorpusDirectory).Length, result.Stats.CorpusCount);
        Assert.Contains(_log, line => line.Contains("MS: SYNC", StringComparison.Ordinal) || line.Contains("REDUCE", StringComparison.Ordinal) || line.Contains("NEW", StringComparison.Ordinal));
        Assert.True(File.Exists(Path.Combine(result.OutputDirectory, "fuzzer-stats-1.json")));
        Assert.True(File.Exists(Path.Combine(result.OutputDirectory, "fuzzer-stats-2.json")));
    }
}
