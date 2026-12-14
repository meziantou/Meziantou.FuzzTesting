using Meziantou.FuzzTesting.Cli;

namespace Meziantou.FuzzTesting.IntegrationTests;

public sealed class CliTests : IDisposable
{
    private readonly TestDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    private static async Task<(int ExitCode, string Output, string Error)> RunAsync(params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var exitCode = await new CliApplication(output, error).RunAsync(args, TestContext.Current.CancellationToken);
        TestContext.Current.TestOutputHelper?.WriteLine(output.ToString());
        TestContext.Current.TestOutputHelper?.WriteLine(error.ToString());
        return (exitCode, output.ToString(), error.ToString());
    }

    [Fact]
    public async Task List_Assembly()
    {
        var (exitCode, output, _) = await RunAsync("list", "--assembly", _directory.SamplesPath);
        Assert.Equal(CliApplication.ExitSuccess, exitCode);
        Assert.Contains("Samples.Targets.FuzzingTargets.MagicBytes(ReadOnlySpan<byte>)", output, StringComparison.Ordinal);
        Assert.Contains("Samples.Targets.FuzzingTargets.NestedInts(int, int, long)", output, StringComparison.Ordinal);
        Assert.Contains("Samples.Targets.CrashTargets.Ok(FuzzInput)", output, StringComparison.Ordinal);

        // The targets of a provider
        Assert.Contains("Samples.Targets.ProviderTargets.provided-header(ReadOnlySpan<byte>)", output, StringComparison.Ordinal);

        Assert.Contains("typed-record: Samples.Targets.TypedTargets.ReadRecord(bool, byte, string)", output, StringComparison.Ordinal);

        // The code that computes its seeds throws, but doesn't run
        Assert.Contains("throwing-seed-source: Samples.Targets.TypedTargets.ThrowingSeedSource(string)", output, StringComparison.Ordinal);

        // Its value provider writes to the standard output when it is created: the list is still valid
        Assert.Contains("Samples.Targets.CrashTargets.NoisyProvider(int)", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_FindsCrash_ThenRepro()
    {
        var outputDirectory = _directory.GetPath("output");
        var (exitCode, output, _) = await RunAsync("run", "--assembly", _directory.SamplesPath, "--target", "MagicBytes", "--output", outputDirectory, "--runs", "2000000", "--seed", "1");
        Assert.Equal(CliApplication.ExitCrash, exitCode);
        Assert.Contains("NEW", output, StringComparison.Ordinal);
        Assert.Contains("Reproduce with: dotnet fuzz repro --assembly", output, StringComparison.Ordinal);

        Assert.Contains("==exception== System.InvalidOperationException Found FUZZ", output, StringComparison.Ordinal);

        var crash = Assert.Single(Directory.GetFiles(Path.Combine(outputDirectory, "crashes"), "exception-*"), f => !f.EndsWith(".txt", StringComparison.Ordinal));
        AssertNoFuzzerFrames(File.ReadAllText(crash + ".txt"));
        (exitCode, output, _) = await RunAsync("repro", "--assembly", _directory.SamplesPath, "--target", "MagicBytes", crash);
        Assert.Equal(CliApplication.ExitCrash, exitCode);
        Assert.Contains("Found FUZZ", output, StringComparison.Ordinal);
        Assert.Contains("==exception== System.InvalidOperationException Found FUZZ", output, StringComparison.Ordinal);
        Assert.Contains("at Samples.Targets.FuzzingTargets.MagicBytes(", output, StringComparison.Ordinal);
        AssertNoFuzzerFrames(output);
        Assert.Contains("1 crash(es)", output, StringComparison.Ordinal);

        // The corpus doesn't crash
        (exitCode, output, _) = await RunAsync("repro", "--assembly", _directory.SamplesPath, "--target", "MagicBytes", Path.Combine(outputDirectory, "corpus"));
        Assert.Equal(CliApplication.ExitSuccess, exitCode);
        Assert.Contains("0 crash(es)", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PrivateTypedTarget_WithSeedSourceAndDictionary_Run_ThenRepro()
    {
        var outputDirectory = _directory.GetPath("output");
        var (exitCode, output, _) = await RunAsync("run", "--assembly", _directory.SamplesPath, "--target", "typed-record", "--output", outputDirectory, "--runs", "2000000", "--seed", "1");
        Assert.Equal(CliApplication.ExitCrash, exitCode);
        Assert.Contains("==exception== System.InvalidOperationException Unpaired surrogate", output, StringComparison.Ordinal);

        var crash = Assert.Single(Directory.GetFiles(Path.Combine(outputDirectory, "crashes"), "exception-*"), f => !f.EndsWith(".txt", StringComparison.Ordinal));
        AssertNoFuzzerFrames(File.ReadAllText(crash + ".txt"));
        (exitCode, output, _) = await RunAsync("repro", "--assembly", _directory.SamplesPath, "--target", "TypedTargets.ReadRecord", crash);
        Assert.Equal(CliApplication.ExitCrash, exitCode);
        Assert.Contains("at Samples.Targets.TypedTargets.ReadRecord(", output, StringComparison.Ordinal);
        AssertNoFuzzerFrames(output);
    }

    [Fact]
    public async Task ThrowingSeedSource_IsAnError()
    {
        var (exitCode, _, error) = await RunAsync("run", "--assembly", _directory.SamplesPath, "--target", "throwing-seed-source", "--output", _directory.GetPath("output"), "--runs", "10");
        Assert.Equal(CliApplication.ExitError, exitCode);
        Assert.Contains("The member 'Samples.Targets.TypedTargets.GetThrowingSeeds' of [FuzzSeedSource] on fuzz target 'Samples.Targets.TypedTargets.ThrowingSeedSource' threw: System.InvalidOperationException: Cannot compute the seeds", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_InProcess_FindsCrash()
    {
        // The only test of this process running a target in process (the coverage hooks are global)
        var (exitCode, output, _) = await RunAsync("run", "--assembly", _directory.SamplesPath, "--target", "MagicBytes", "--output", _directory.GetPath("output"), "--runs", "2000000", "--seed", "1", "--in-process");
        Assert.Equal(CliApplication.ExitCrash, exitCode);
        Assert.Contains("INFO: Execution: in process", output, StringComparison.Ordinal);
        Assert.Contains("Found FUZZ", output, StringComparison.Ordinal);
        var report = Assert.Single(Directory.GetFiles(Path.Combine(_directory.GetPath("output"), "crashes"), "exception-*.txt"));
        AssertNoFuzzerFrames(File.ReadAllText(report));
    }

    [Fact]
    public async Task Run_BatchSize()
    {
        var (exitCode, output, _) = await RunAsync("run", "--assembly", _directory.SamplesPath, "--target", "MagicBytes", "--output", _directory.GetPath("output"), "--runs", "2000000", "--seed", "1", "--batch-size", "8");
        Assert.Equal(CliApplication.ExitCrash, exitCode);
        Assert.Contains("INFO: Execution: agent process, batches of up to 8 inputs", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--in-process -j 2", "--in-process can't be used with --jobs")]
    [InlineData("--in-process -j 0", "--in-process can't be used with --jobs")]
    [InlineData("--jobs=-1", "--jobs must be 0 (one worker per core) or more")]
    [InlineData("--batch-size 0", "--batch-size must be between 1 and 4096")]
    [InlineData("--batch-size 5000", "--batch-size must be between 1 and 4096")]
    public async Task Run_InvalidExecutionOptions(string arguments, string expectedError)
    {
        var (exitCode, _, error) = await RunAsync(["run", "--assembly", _directory.SamplesPath, "--target", "MagicBytes", .. arguments.Split(' ')]);
        Assert.Equal(CliApplication.ExitError, exitCode);
        Assert.Contains(expectedError, error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_Jobs_FindsCrash()
    {
        var (exitCode, output, _) = await RunAsync("run", "--assembly", _directory.SamplesPath, "--target", "MagicBytes", "--output", _directory.GetPath("output"), "--runs", "2000000", "--seed", "1", "-j", "2");
        Assert.Equal(CliApplication.ExitCrash, exitCode);
        Assert.Contains("[1] ", output, StringComparison.Ordinal);
        Assert.Contains("2 workers", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_JobsZero_UsesOneWorkerPerCore()
    {
        var (exitCode, output, _) = await RunAsync("run", "--assembly", _directory.SamplesPath, "--target", "MagicBytes", "--output", _directory.GetPath("output"), "--runs", "2000000", "--seed", "1", "-j", "0");
        Assert.Equal(CliApplication.ExitCrash, exitCode);
        if (Environment.ProcessorCount > 1)
        {
            Assert.Contains($"INFO: {Environment.ProcessorCount} workers:", output, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Minimize_Crash()
    {
        var input = _directory.GetPath("crash");
        File.WriteAllText(input, "X with extra bytes");
        var (exitCode, output, _) = await RunAsync("minimize", "--assembly", _directory.SamplesPath, "--target", "ThrowIfStartsWithX", input);
        Assert.Equal(CliApplication.ExitSuccess, exitCode);
        Assert.Contains("Minimized input: ", output, StringComparison.Ordinal);
        Assert.Equal("X", File.ReadAllText(input + ".min"));

        // An input that does not crash
        File.WriteAllText(input, "abc");
        (exitCode, _, var error) = await RunAsync("minimize", "--assembly", _directory.SamplesPath, "--target", "ThrowIfStartsWithX", input);
        Assert.Equal(CliApplication.ExitError, exitCode);
        Assert.Contains("does not crash", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cmin_And_Coverage()
    {
        var corpus = _directory.GetPath("corpus");
        Directory.CreateDirectory(corpus);
        File.WriteAllText(Path.Combine(corpus, "a"), "abcd");
        File.WriteAllText(Path.Combine(corpus, "b"), "efgh");
        File.WriteAllText(Path.Combine(corpus, "c"), "Fxyz");
        var minimized = _directory.GetPath("minimized");
        var (exitCode, output, _) = await RunAsync("cmin", "--assembly", _directory.SamplesPath, "--target", "MagicBytes", "--output", minimized, corpus);
        Assert.Equal(CliApplication.ExitSuccess, exitCode);
        Assert.Contains("Selected 2 of 3 inputs", output, StringComparison.Ordinal);
        Assert.Equal(2, Directory.GetFiles(minimized).Length);

        (exitCode, _, var error) = await RunAsync("cmin", "--assembly", _directory.SamplesPath, "--target", "MagicBytes", "--output", corpus, corpus);
        Assert.Equal(CliApplication.ExitError, exitCode);
        Assert.Contains("must not be one of the inputs", error, StringComparison.Ordinal);

        // An option followed by the inputs: the inputs are not values of the option
        var report = _directory.GetPath("report");
        (exitCode, output, _) = await RunAsync("coverage", "--assembly", _directory.SamplesPath, "--target", "MagicBytes", "--output", report, "--exclude", "Missing.Assembly", minimized);
        Assert.Equal(CliApplication.ExitSuccess, exitCode);
        Assert.Contains("FuzzingTargets::MagicBytes", output, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(report, "coverage.html")));
    }

    [Fact]
    public async Task Promote_CopiesTheCrashIntoTheRegressionsOfTheProject()
    {
        var project = _directory.GetPath("project");
        Directory.CreateDirectory(project);
        var crash = _directory.GetPath("exception-0123456789abcdef");
        File.WriteAllText(crash, "FUZZ and more");

        var (exitCode, output, error) = await RunAsync("promote", "--project", project, "--target", "FuzzingTargets.MagicBytes", crash);
        Assert.True(exitCode == CliApplication.ExitSuccess, error);
        var destination = Path.Combine(project, "Regressions", "FuzzingTargets.MagicBytes", "exception-0123456789abcdef");
        Assert.Equal("FUZZ and more", File.ReadAllText(destination));
        Assert.Contains("Promoted: " + destination, output, StringComparison.Ordinal);
        Assert.Contains("dotnet fuzz repro --target FuzzingTargets.MagicBytes --dir", output, StringComparison.Ordinal);

        // The regression fails until the bug is fixed
        (exitCode, output, _) = await RunAsync("repro", "--assembly", _directory.SamplesPath, "--target", "MagicBytes", "--dir", Path.GetDirectoryName(destination)!);
        Assert.Equal(CliApplication.ExitCrash, exitCode);
        Assert.Contains("Executed 1 input(s), 1 crash(es)", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_KnownCrashes_IgnoreKnownCrashes_ExitsWithSuccess()
    {
        // Without --project, the regressions are in the current directory. The target is not used by other CLI tests.
        var regressions = Path.GetFullPath(Path.Combine("Regressions", "CrashTargets.TraceAssert"));
        Directory.CreateDirectory(regressions);
        try
        {
            File.WriteAllBytes(Path.Combine(regressions, "exception-0123456789abcdef"), [0]);
            var crashes = _directory.GetPath("crashes");
            string[] arguments = ["run", "--assembly", _directory.SamplesPath, "--target", "CrashTargets.TraceAssert", "--output", _directory.GetPath("output"), "--crashes", crashes, "--runs", "200", "--seed", "1"];

            // The known crash fails the run, like any crash
            var (exitCode, output, _) = await RunAsync(arguments);
            Assert.Equal(CliApplication.ExitCrash, exitCode);
            Assert.Contains("Crash: " + Path.Combine(regressions, "exception-0123456789abcdef") + " (known, from Regressions/)", output, StringComparison.Ordinal);
            Assert.Empty(Directory.EnumerateFiles(crashes));

            // ... unless the run must fail only on new crashes
            (exitCode, output, _) = await RunAsync([.. arguments, "--ignore-known-crashes"]);
            Assert.Equal(CliApplication.ExitSuccess, exitCode);
            Assert.Contains("INFO: Only known crashes of Regressions/ (--ignore-known-crashes): exit code 0", output, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(regressions, recursive: true);
        }
    }

    [Fact]
    public async Task Promote_MethodName_FindsTheTypeOfTheTarget()
    {
        // Without --project, the regressions are in the current directory. The target is not used by other tests.
        var crash = _directory.GetPath("exception-0123456789abcdef");
        File.WriteAllText(crash, "x");
        var regressions = Path.GetFullPath(Path.Combine("Regressions", "CrashTargets.IgnoredFormatException"));
        try
        {
            var (exitCode, output, error) = await RunAsync("promote", "--assembly", _directory.SamplesPath, "--target", "IgnoredFormatException", crash);
            Assert.True(exitCode == CliApplication.ExitSuccess, error);
            Assert.Contains("Promoted: " + Path.Combine(regressions, "exception-0123456789abcdef"), output, StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(regressions, "exception-0123456789abcdef")));
        }
        finally
        {
            if (Directory.Exists(regressions))
            {
                Directory.Delete(regressions, recursive: true);
            }
        }

        // The type can't be found for an unknown or ambiguous name
        var (code, _, message) = await RunAsync("promote", "--assembly", _directory.SamplesPath, "--target", "DoesNotExist", crash);
        Assert.Equal(CliApplication.ExitError, code);
        Assert.Contains("Fuzz target 'DoesNotExist' not found, or ambiguous", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Promote_Minimize()
    {
        var crash = _directory.GetPath("exception-0123456789abcdef");
        File.WriteAllText(crash, "X with extra bytes");
        var regressions = _directory.GetPath("regressions");

        var (exitCode, output, error) = await RunAsync("promote", "--assembly", _directory.SamplesPath, "--target", "ThrowIfStartsWithX", "--minimize", "-o", regressions, crash);
        Assert.True(exitCode == CliApplication.ExitSuccess, error);
        Assert.Contains("Minimized input: 1 bytes", output, StringComparison.Ordinal);
        Assert.Equal("X", File.ReadAllText(Path.Combine(regressions, "exception-0123456789abcdef")));
    }

    [Fact]
    public async Task Promote_Errors()
    {
        var crash = _directory.GetPath("exception-0123456789abcdef");
        File.WriteAllText(crash, "FUZZ");

        var (exitCode, _, error) = await RunAsync("promote", "-o", _directory.GetPath("regressions"), crash);
        Assert.Equal(CliApplication.ExitError, exitCode);
        Assert.Contains("--target is required", error, StringComparison.Ordinal);

        (exitCode, _, error) = await RunAsync("promote", "--target", "MagicBytes", _directory.GetPath("missing"));
        Assert.Equal(CliApplication.ExitError, exitCode);
        Assert.Contains("not found", error, StringComparison.Ordinal);

        (exitCode, _, error) = await RunAsync("promote", "--target", "MagicBytes", "-o", _directory.Path, crash);
        Assert.Equal(CliApplication.ExitError, exitCode);
        Assert.Contains("already in the regressions directory", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Repro_Directory()
    {
        var regressions = _directory.GetPath("Regressions", "MagicBytes");
        Directory.CreateDirectory(regressions);
        File.WriteAllText(Path.Combine(regressions, "exception-1"), "FUZ");
        File.WriteAllText(Path.Combine(regressions, "exception-2"), "abcd");
        File.WriteAllText(Path.Combine(regressions, "exception-1.txt"), "FUZZ: the description of the crash is not an input");
        Directory.CreateDirectory(Path.Combine(regressions, "nested"));
        File.WriteAllText(Path.Combine(regressions, "nested", "input"), "xyz");

        var (exitCode, output, _) = await RunAsync("repro", "--assembly", _directory.SamplesPath, "--target", "MagicBytes", "--dir", regressions);
        Assert.Equal(CliApplication.ExitSuccess, exitCode);
        Assert.Contains("Executed 3 input(s), 0 crash(es)", output, StringComparison.Ordinal);

        // Reintroduce a crashing input
        File.WriteAllText(Path.Combine(regressions, "exception-3"), "FUZZ");
        (exitCode, output, _) = await RunAsync("repro", "--assembly", _directory.SamplesPath, "--target", "MagicBytes", "--dir", regressions);
        Assert.Equal(CliApplication.ExitCrash, exitCode);
        Assert.Contains("CRASH: " + Path.Combine(regressions, "exception-3"), output, StringComparison.Ordinal);
        Assert.Contains("Executed 4 input(s), 1 crash(es)", output, StringComparison.Ordinal);

        (exitCode, _, var error) = await RunAsync("repro", "--assembly", _directory.SamplesPath, "--target", "MagicBytes");
        Assert.Equal(CliApplication.ExitError, exitCode);
        Assert.Contains("Specify the inputs to run", error, StringComparison.Ordinal);

        (exitCode, _, error) = await RunAsync("repro", "--assembly", _directory.SamplesPath, "--target", "MagicBytes", "--dir", _directory.GetPath("missing"));
        Assert.Equal(CliApplication.ExitError, exitCode);
        Assert.Contains("not found", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_MaxRuns_NoCrash()
    {
        var (exitCode, output, _) = await RunAsync("run", "--assembly", _directory.SamplesPath, "--target", "CrashTargets.Ok", "--output", _directory.GetPath("output"), "--runs", "500", "--max-len", "64", "--timeout", "2s", "--memory-limit", "1GB", "--malloc-limit", "128MB", "--stack-size", "512KB");
        Assert.Equal(CliApplication.ExitSuccess, exitCode);
        Assert.Contains("DONE", output, StringComparison.Ordinal);
        Assert.Contains("Max length: 64, timeout: 2000ms, memory limit: 1024MB", output, StringComparison.Ordinal);
        Assert.Contains("malloc limit: 128MB, stack: 512KB", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_Repro_Cmin_PrintWarningsOnce()
    {
        // e.g. "Hard memory limit not available" on macOS: printed once, with the WARNING: prefix
        var outputDirectory = _directory.GetPath("output");
        var (exitCode, output, _) = await RunAsync("run", "--assembly", _directory.SamplesPath, "--target", "CrashTargets.Ok", "--output", outputDirectory, "--runs", "200", "--concolic");
        Assert.Equal(CliApplication.ExitSuccess, exitCode);
        AssertWarnings(output);

        (exitCode, output, _) = await RunAsync("repro", "--assembly", _directory.SamplesPath, "--target", "CrashTargets.Ok", Path.Combine(outputDirectory, "corpus"));
        Assert.Equal(CliApplication.ExitSuccess, exitCode);
        AssertWarnings(output);

        (exitCode, output, _) = await RunAsync("cmin", "--assembly", _directory.SamplesPath, "--target", "CrashTargets.Ok", "--output", _directory.GetPath("minimized"), Path.Combine(outputDirectory, "corpus"));
        Assert.Equal(CliApplication.ExitSuccess, exitCode);
        AssertWarnings(output);

        static void AssertWarnings(string output)
        {
            var lines = output.Split('\n').Select(line => line.TrimEnd('\r')).ToList();
            Assert.DoesNotContain(lines, line => line.StartsWith("Hard memory limit", StringComparison.Ordinal) || line.StartsWith("Cannot apply the memory limit", StringComparison.Ordinal));
            var warnings = lines.Where(line => line.StartsWith("WARNING: ", StringComparison.Ordinal)).ToList();
            Assert.Equal(warnings.Distinct(StringComparer.Ordinal).Count(), warnings.Count);
        }
    }

    [Fact]
    public async Task Run_KeepGoing_SavesCrashesAndContinues()
    {
        var (exitCode, output, _) = await RunAsync("run", "--assembly", _directory.SamplesPath, "--target", "ThrowIfStartsWithX", "--output", _directory.GetPath("output"), "--runs", "20000", "--keep-going");
        Assert.Equal(CliApplication.ExitCrash, exitCode);
        Assert.Contains("Stopped: MaxExecutions", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_Project_BuildsAndFuzzes()
    {
        var project = Path.Combine(TestDirectory.RepositoryRoot, "samples", "Samples.Targets");
        var (exitCode, output, error) = await RunAsync("run", "--project", project, "--framework", "net" + Environment.Version.Major + ".0", "--target", "CrashTargets.Ok", "--output", _directory.GetPath("output"), "--runs", "100");
        Assert.True(exitCode == CliApplication.ExitSuccess, error);
        Assert.Contains("INFO: Building", output, StringComparison.Ordinal);
        Assert.Contains("Samples.Targets.CrashTargets.Ok", output, StringComparison.Ordinal);

        // The instrumented assemblies are shared by the targets of the project, in its working folder
        Assert.True(Directory.Exists(Path.Combine(project, ".fuzz", ".instrumented")));
        Assert.False(Directory.Exists(_directory.GetPath("output", ".instrumented")));
    }

    [Fact]
    public async Task Run_Solver_FindsArithmetic()
    {
        var (exitCode, output, _) = await RunAsync("run", "--assembly", _directory.SamplesPath, "--target", "FuzzingTargets.Arithmetic", "--output", _directory.GetPath("output"), "--runs", "30000", "--seed", "1", "--solver", "BuiltIn", "--deterministic");
        Assert.Equal(CliApplication.ExitCrash, exitCode);
        Assert.Contains("INFO: Solver: built-in", output, StringComparison.Ordinal);
        Assert.Contains("MS: SOLVE", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_NoSolver_DoesNotFindArithmetic()
    {
        var (exitCode, output, _) = await RunAsync("run", "--assembly", _directory.SamplesPath, "--target", "FuzzingTargets.Arithmetic", "--output", _directory.GetPath("output"), "--runs", "30000", "--seed", "1", "--no-solver");
        Assert.Equal(CliApplication.ExitSuccess, exitCode);
        Assert.Contains("INFO: Solver: disabled", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_Concolic_FindsCoupledEquations()
    {
        var (exitCode, output, _) = await RunAsync("run", "--assembly", _directory.SamplesPath, "--target", "FuzzingTargets.CoupledEquations", "--output", _directory.GetPath("output"), "--runs", "20000", "--seed", "1", "--concolic", "--deterministic");
        Assert.Equal(CliApplication.ExitCrash, exitCode);
        Assert.Contains("INFO: Concolic execution: enabled", output, StringComparison.Ordinal);
        Assert.Contains("Found the coupled equations solution", output, StringComparison.Ordinal);
        Assert.Matches(@"INFO: Concolic: [1-9]\d* trace\(s\)", output);
    }

    [Fact]
    public async Task Run_Concolic_NoSolver_Warns()
    {
        var (exitCode, output, _) = await RunAsync("run", "--assembly", _directory.SamplesPath, "--target", "FuzzingTargets.CoupledEquations", "--output", _directory.GetPath("output"), "--runs", "100", "--concolic", "--no-solver");
        Assert.Equal(CliApplication.ExitSuccess, exitCode);
        Assert.Contains("WARNING: concolic execution is disabled: it requires the solver", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_Z3NotAvailable_Fails()
    {
        Assert.SkipWhen(Meziantou.FuzzTesting.Solver.Z3Solver.IsAvailable(out _), "Z3 is available");
        var (exitCode, _, error) = await RunAsync("run", "--assembly", _directory.SamplesPath, "--target", "FuzzingTargets.Arithmetic", "--output", _directory.GetPath("output"), "--runs", "10", "--solver", "z3");
        Assert.Equal(CliApplication.ExitError, exitCode);
        Assert.Contains("Z3 is not available", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_UnknownTarget_Fails()
    {
        var (exitCode, output, error) = await RunAsync("run", "--assembly", _directory.SamplesPath, "--target", "DoesNotExist", "--output", _directory.GetPath("output"));
        Assert.Equal(CliApplication.ExitError, exitCode);
        Assert.Contains("'DoesNotExist' not found", error, StringComparison.Ordinal);

        // Reported before instrumenting
        Assert.DoesNotContain("Instrumented", output, StringComparison.Ordinal);
        Assert.False(Directory.Exists(_directory.GetPath("output")));
    }

    [Theory]
    [InlineData("cmin", "--output", "minimized")]
    [InlineData("coverage", "--output", "report")]
    public async Task Tools_UnknownTarget_FailBeforeInstrumenting(string command, string option, string value)
    {
        var (exitCode, output, error) = await RunAsync(command, "--assembly", _directory.SamplesPath, "--target", "DoesNotExist", option, _directory.GetPath(value), _directory.Path);
        Assert.Equal(CliApplication.ExitError, exitCode);
        Assert.Contains("'DoesNotExist' not found", error, StringComparison.Ordinal);
        Assert.DoesNotContain("Instrumented", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_InstrumentedAssemblies_SummaryAndVerboseList()
    {
        var outputDirectory = _directory.GetPath("output");
        var (exitCode, output, _) = await RunAsync("run", "--assembly", _directory.SamplesPath, "--target", "CrashTargets.Ok", "--output", outputDirectory, "--runs", "10", "-v");
        Assert.Equal(CliApplication.ExitSuccess, exitCode);
        Assert.Contains("INFO: Instrumented 1 assemblies (0 from cache, ", output, StringComparison.Ordinal);
        Assert.Contains("INFO:   Samples.Targets.dll", output, StringComparison.Ordinal);
        Assert.Contains("INFO: Instrumented assemblies: " + Path.Combine(outputDirectory, ".instrumented"), output, StringComparison.Ordinal);

        // Same build and options: from the cache, and the list only with -v
        (exitCode, output, _) = await RunAsync("run", "--assembly", _directory.SamplesPath, "--target", "CrashTargets.Ok", "--output", outputDirectory, "--runs", "10");
        Assert.Equal(CliApplication.ExitSuccess, exitCode);
        Assert.Contains("INFO: Instrumented 1 assemblies (1 from cache, ", output, StringComparison.Ordinal);
        Assert.DoesNotContain("INFO:   ", output, StringComparison.Ordinal);
        Assert.Single(Directory.GetDirectories(Path.Combine(outputDirectory, ".instrumented")));
    }

    [Fact]
    public async Task Run_SeveralTargetsWithoutName_Fails()
    {
        var (exitCode, _, error) = await RunAsync("run", "--assembly", _directory.SamplesPath, "--output", _directory.GetPath("output"));
        Assert.Equal(CliApplication.ExitError, exitCode);
        Assert.Contains("several fuzz targets", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_ProjectAndAssembly_Fails()
    {
        var (exitCode, _, error) = await RunAsync("run", "--assembly", _directory.SamplesPath, "--project", ".");
        Assert.Equal(CliApplication.ExitError, exitCode);
        Assert.Contains("can't be used together", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_MissingAssembly_Fails()
    {
        var (exitCode, _, error) = await RunAsync("run", "--assembly", _directory.GetPath("missing.dll"));
        Assert.Equal(CliApplication.ExitError, exitCode);
        Assert.Contains("not found", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_UnexpectedError_IsAnErrorNotACrash()
    {
        // The output directory can't be created: an IOException that no command expects
        var output = _directory.GetPath("output-file");
        await File.WriteAllTextAsync(output, "not a directory", TestContext.Current.CancellationToken);
        var (exitCode, _, error) = await RunAsync("run", "--assembly", _directory.SamplesPath, "--target", "MagicBytes", "--output", output, "--runs", "10");
        Assert.Equal(CliApplication.ExitError, exitCode);
        Assert.Contains("error:", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_NoProjectInDirectory_Fails()
    {
        var (exitCode, _, error) = await RunAsync("list", "--project", _directory.Path);
        Assert.Equal(CliApplication.ExitError, exitCode);
        Assert.Contains("No project file found", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("run", "--timeout", "abc")]
    [InlineData("run", "--memory-limit", "12XB")]
    [InlineData("run", "--unknown")]
    [InlineData("run", "--solver", "magic")]
    [InlineData("cmin", "corpus")]
    [InlineData("minimize")]
    [InlineData("unknown-command")]
    [InlineData("repro")]
    public async Task InvalidArguments_ReturnError(params string[] args)
    {
        var (exitCode, _, error) = await RunAsync(args);
        Assert.Equal(CliApplication.ExitError, exitCode);
        Assert.Contains("error:", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Repro_MissingInput_Fails()
    {
        var (exitCode, _, error) = await RunAsync("repro", "--assembly", _directory.SamplesPath, "--target", "MagicBytes", _directory.GetPath("missing"));
        Assert.Equal(CliApplication.ExitError, exitCode);
        Assert.Contains("not found", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Repro_ProcessCrash_PrintsStack()
    {
        var input = _directory.GetPath("input");
        File.WriteAllBytes(input, [1]);
        var (exitCode, output, _) = await RunAsync("repro", "--assembly", _directory.SamplesPath, "--target", "CrashTargets.StackOverflow", input);
        Assert.Equal(CliApplication.ExitCrash, exitCode);
        Assert.Contains("==stackoverflow==", output, StringComparison.Ordinal);
        Assert.Contains("Recurse", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Help_Succeeds()
    {
        var (exitCode, output, _) = await RunAsync("--help");
        Assert.Equal(CliApplication.ExitSuccess, exitCode);
        Assert.Contains("run", output, StringComparison.Ordinal);
        Assert.Contains("repro", output, StringComparison.Ordinal);
    }

    private static void AssertNoFuzzerFrames(string text)
    {
        Assert.DoesNotContain("FuzzTarget_", text, StringComparison.Ordinal);
        Assert.DoesNotContain("FuzzTargetInvoker", text, StringComparison.Ordinal);
        Assert.DoesNotContain("AgentHost", text, StringComparison.Ordinal);
        Assert.DoesNotContain("InProcessExecutor", text, StringComparison.Ordinal);
    }
}
