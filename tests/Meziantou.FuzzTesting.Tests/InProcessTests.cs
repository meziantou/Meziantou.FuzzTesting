using Meziantou.FuzzTesting.Core;
using Meziantou.FuzzTesting.Engine;
using Meziantou.FuzzTesting.Engine.Fuzzing;
using Samples.Targets;

namespace Meziantou.FuzzTesting.Tests;

/// <summary>The in-process executor attaches <see cref="Runtime.FuzzRuntime"/> to its coverage map.</summary>
[Collection(RuntimeCollection.Name)]
public sealed class InProcessExecutorTests : IClassFixture<InstrumentedSamples>, IDisposable
{
    private readonly InstrumentedSamples _instrumented;
    private readonly string _workDirectory = Directory.CreateTempSubdirectory("fuzz-in-process-").FullName;

    public InProcessExecutorTests(InstrumentedSamples instrumented)
    {
        _instrumented = instrumented;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_workDirectory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private InProcessExecutor Start(string target) => InProcessExecutor.Start(new AgentProcessOptions
    {
        TargetAssemblyPath = _instrumented.InstrumentedPath,
        TargetName = "CrashTargets." + target,
        WorkDirectory = _workDirectory,
    });

    [Fact]
    public void Run_RecordsCoverage_AndReportsExceptions()
    {
        using var executor = Start(nameof(CrashTargets.ThrowIfStartsWithX));
        Assert.Equal(Environment.ProcessId, executor.ProcessId);
        Assert.Null(executor.RecoveredInput);
        var feedback = new CoverageFeedback(executor.Memory.Coverage.Length);

        Assert.Equal(ExecutionStatus.Success, executor.Run("a"u8).Status);
        var features = executor.TakeCoverageFeatures(feedback).ToArray();
        Assert.NotEmpty(features);

        var crash = executor.Run("Xa"u8);
        Assert.Equal(ExecutionStatus.Crash, crash.Status);
        Assert.Equal(CrashKind.Exception, crash.Crash!.Kind);
        Assert.Equal("System.InvalidOperationException", crash.Crash.ExceptionType);
        Assert.Equal("Input starts with X", crash.Crash.Message);
        Assert.Contains(crash.Crash.Frames, frame => frame.Contains("ThrowIfStartsWithX", StringComparison.Ordinal));

        // The map only has the coverage of the last execution
        executor.Run("a"u8);
        Assert.Equal(features, executor.TakeCoverageFeatures(feedback));
        Assert.Equal(3, executor.ExecutionCount);
    }

    [Fact]
    public void Run_IgnoredException_IsASuccess()
    {
        using var executor = Start(nameof(CrashTargets.IgnoredFormatException));
        var result = executor.Run("not a number"u8);
        Assert.Equal(ExecutionStatus.Success, result.Status);
        Assert.True(result.IgnoredException);
    }

    [Fact]
    public void Run_TraceAssert_IsACrash()
    {
        using var executor = Start(nameof(CrashTargets.TraceAssert));
        var result = executor.Run([1]);
        Assert.Equal(ExecutionStatus.Crash, result.Status);
        Assert.Equal("Meziantou.FuzzTesting.Agent.DebugAssertException", result.Crash!.ExceptionType);
    }

    [Fact]
    public void Run_SwallowedAssert_IsACrash()
    {
        using var executor = Start(nameof(CrashTargets.SwallowedAssert));
        var crash = executor.Run([1]).Crash!;
        Assert.Equal("Meziantou.FuzzTesting.Agent.DebugAssertException", crash.ExceptionType);
        Assert.Contains("Samples.Targets.CrashTargets.SwallowedAssert", crash.Frames);
        Assert.Equal(ExecutionStatus.Success, executor.Run([0]).Status);
    }

    [Fact]
    public void Run_TrackReadsAndCmpLog()
    {
        using var executor = Start(nameof(CrashTargets.ReadSomething));
        executor.Run([1, 2, 3, 4, 5, 6, 7, 8], RunFlags.TrackReads);
        Assert.False(executor.Memory.ReadLog.IsEmpty);
        executor.Run([1, 2, 3, 4, 5, 6, 7, 8]);
        Assert.True(executor.Memory.ReadLog.IsEmpty);
    }

    [Fact]
    public void OnlyOneExecutorAtATime()
    {
        using var executor = Start(nameof(CrashTargets.Ok));
        Assert.Throws<InvalidOperationException>(() => InProcessExecutor.Start(new AgentProcessOptions
        {
            TargetAssemblyPath = _instrumented.InstrumentedPath,
            TargetName = "CrashTargets.Ok",
        }));
    }

    [Fact]
    public unsafe void InputOfAProcessThatDied_IsRecovered()
    {
        // What a process that died during an execution leaves: the input, marked as running
        using (var memory = SharedMemory.Create(Path.Combine(_workDirectory, InProcessExecutor.MemoryFileName), inputCapacity: 1024))
        {
            memory.SetInput("boom"u8);
            memory.Control->RequestSequence = 5;
            memory.Control->ResponseSequence = 4;
        }

        using (var executor = Start(nameof(CrashTargets.Ok)))
        {
            Assert.Equal("boom"u8.ToArray(), executor.RecoveredInput);
            executor.Run("a"u8);
        }

        // The session ended normally: nothing to recover
        Assert.False(File.Exists(Path.Combine(_workDirectory, InProcessExecutor.MemoryFileName)));
        using (var executor = Start(nameof(CrashTargets.Ok)))
        {
            Assert.Null(executor.RecoveredInput);
        }
    }
}

[Collection(RuntimeCollection.Name)]
public sealed class InProcessFuzzerTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("fuzz-in-process-fuzzer-").FullName;
    private readonly string _targetPath;
    private readonly List<string> _log = [];

    public InProcessFuzzerTests()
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

    private FuzzerOptions CreateOptions(string target, long maxExecutions, int jobs = 1) => new()
    {
        TargetAssemblyPath = _targetPath,
        TargetName = target,
        OutputDirectory = Path.Combine(_directory, "output"),
        MaxExecutions = maxExecutions,
        MaxTime = TimeSpan.FromMinutes(3),
        Seed = 1,
        StopOnFirstCrash = true,
        InProcess = true,
        Jobs = jobs,
        Log = line =>
        {
            lock (_log)
            {
                _log.Add(line);
                TestContext.Current.TestOutputHelper?.WriteLine(line);
            }
        },
    };

    [Fact]
    public void MagicBytes_IsFound()
    {
        var result = Fuzzer.Run(CreateOptions("FuzzingTargets.MagicBytes", maxExecutions: 2_000_000), TestContext.Current.CancellationToken);

        Assert.Equal(FuzzerStopReason.Crash, result.StopReason);
        var crash = Assert.Single(result.Crashes);
        Assert.Equal("Found FUZZ", crash.Crash.Message);
        Assert.Equal("FUZZ"u8.ToArray(), crash.Input[..4]);
        Assert.Contains("INFO: Execution: in process", _log);
        Assert.Equal(0, result.Stats.AgentStarts);
    }

    [Fact]
    public unsafe void InputOfAPreviousSessionThatDied_IsReportedAsACrash()
    {
        var workDirectory = Path.Combine(_directory, "output", ".work");
        Directory.CreateDirectory(workDirectory);
        using (var memory = SharedMemory.Create(Path.Combine(workDirectory, InProcessExecutor.MemoryFileName), inputCapacity: 1024))
        {
            memory.SetInput("boom"u8);
            memory.Control->RequestSequence = 1;
        }

        var result = Fuzzer.Run(CreateOptions("CrashTargets.Ok", maxExecutions: 1000), TestContext.Current.CancellationToken);
        Assert.Equal(FuzzerStopReason.Crash, result.StopReason);
        var crash = Assert.Single(result.Crashes);
        Assert.Equal(CrashKind.UnexpectedExit, crash.Crash.Kind);
        Assert.Equal("boom"u8.ToArray(), crash.Input);
        Assert.Contains(_log, line => line.Contains("The previous in-process session ended during an execution", StringComparison.Ordinal));
    }

    [Fact]
    public void ParallelWorkers_AreNotSupported()
    {
        var exception = Assert.Throws<ArgumentException>(() => Fuzzer.Run(CreateOptions("CrashTargets.Ok", maxExecutions: 10, jobs: 2), TestContext.Current.CancellationToken));
        Assert.Contains("parallel workers", exception.Message, StringComparison.Ordinal);
    }
}
