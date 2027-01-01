using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using Meziantou.FuzzTesting.Core;
using Meziantou.FuzzTesting.Engine;
using Meziantou.FuzzTesting.Engine.Fuzzing;
using Samples.Targets;

namespace Meziantou.FuzzTesting.Tests;

public sealed class AgentProcessTests : IClassFixture<InstrumentedSamples>
{
    private static readonly string SamplesPath = typeof(CrashTargets).Assembly.Location;
    private readonly InstrumentedSamples _instrumented;

    public AgentProcessTests(InstrumentedSamples instrumented)
    {
        _instrumented = instrumented;
    }

    private static AgentProcess Start(string target, int? memoryLimitMB = null, int? mallocLimitMB = null, TimeSpan? timeout = null, string? assemblyPath = null, double recycleThreshold = 0.8, Action<string>? log = null)
    {
        return AgentProcess.Start(new AgentProcessOptions
        {
            Log = log,
            TargetAssemblyPath = assemblyPath ?? SamplesPath,
            TargetName = "CrashTargets." + target,
            MemoryLimitMB = memoryLimitMB,
            MallocLimitMB = mallocLimitMB,
            Timeout = timeout,
            RecycleMemoryThreshold = recycleThreshold,
        });
    }

    [Fact]
    public void Pipe_AgentWritesAndClosesBeforeTheConnectionIsAccepted_MessageIsRead()
    {
        // The agent connects, writes its error and exits before the engine accepts the connection: the message must still
        // be read (on macOS, applying buffer sizes to the accepted socket failed once the peer was closed)
        Assert.SkipWhen(OperatingSystem.IsWindows(), "On Windows, the data of a client that closes before the connection is accepted is lost: the agent waits for the engine to read its message instead (see AgentHost.WaitForRead)");
        var pipeName = "mzfz-test-" + Guid.NewGuid().ToString("N")[..10];
        using var server = AgentProcess.CreatePipe(pipeName);
        using (var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut))
        {
            client.Connect(TimeSpan.FromSeconds(10));
            new ProtocolStream(client).WriteString(MessageType.Error, "target not found");
        }

        server.WaitForConnection();
        var message = new ProtocolStream(server).Read();
        Assert.NotNull(message);
        Assert.Equal(MessageType.Error, message.Value.Type);
        Assert.Equal("target not found", message.Value.GetString());
    }

    [Fact]
    public void Start_AgentExitsBeforeConnecting_Throws()
    {
        // The runtime can't start with a 4 KB heap: the agent exits before connecting to the pipe
        var options = new AgentProcessOptions
        {
            TargetAssemblyPath = SamplesPath,
            TargetName = "CrashTargets.Ok",
        };
        options.EnvironmentVariables["DOTNET_GCHeapHardLimit"] = "1000";

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var exception = Assert.Throws<InvalidOperationException>(() => AgentProcess.Start(options));
        Assert.Contains("The agent exited before loading the target", exception.Message, StringComparison.Ordinal);
        Assert.True(stopwatch.Elapsed < options.StartupTimeout / 2, stopwatch.Elapsed.ToString());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(200)]
    [InlineData(1_000_000)]
    public void Run_SpinWait_HandsOverEveryExecution(int spinMicroseconds)
    {
        // Alternate the results sent in the shared memory (success, ignored exception) and on the pipe (exception), with
        // pauses so each side also blocks on the pipe and must be woken up
        using var agent = AgentProcess.Start(new AgentProcessOptions
        {
            TargetAssemblyPath = SamplesPath,
            TargetName = "CrashTargets." + nameof(CrashTargets.ThrowIfStartsWithX),
            SpinWaitMicroseconds = spinMicroseconds,
        });

        for (var i = 0; i < 600; i++)
        {
            var crash = i % 3 == 0;
            var result = agent.Run(crash ? "X"u8 : "a"u8);
            Assert.Equal(crash ? ExecutionStatus.Crash : ExecutionStatus.Success, result.Status);
            if (crash)
            {
                Assert.Equal(CrashKind.Exception, result.Crash!.Kind);
            }

            if (i % 50 == 0)
            {
                Thread.Sleep(2);
            }
        }

        Assert.Equal(1, agent.ProcessStartCount);
        Assert.Equal(600, agent.ExecutionCount);
    }

    [Fact]
    public void Run_SpinWait_AfterRestart()
    {
        // A crash that kills the agent: the next agent starts with fresh sequences
        using var agent = AgentProcess.Start(new AgentProcessOptions
        {
            TargetAssemblyPath = SamplesPath,
            TargetName = "CrashTargets." + nameof(CrashTargets.FailFast),
            SpinWaitMicroseconds = 200,
        });

        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(CrashKind.FailFast, agent.Run([1]).Crash!.Kind);
        }

        Assert.Equal(3, agent.ProcessStartCount);
    }

    [Fact]
    public void Run_Success()
    {
        using var agent = Start(nameof(CrashTargets.Ok));
        Assert.Equal("Ok", agent.TargetInfo.Name);
        Assert.True(agent.TargetInfo.ProcessId > 0);
        var result = agent.Run([1, 2, 3]);
        Assert.Equal(ExecutionStatus.Success, result.Status);
        Assert.Null(result.Crash);
        Assert.Equal(1, agent.ProcessStartCount);
    }

    [Fact]
    public void Run_InstrumentedTarget_RecordsCoverage()
    {
        using var agent = Start(nameof(CrashTargets.ThrowIfStartsWithX), assemblyPath: _instrumented.InstrumentedPath);
        agent.Run("a"u8);
        var first = agent.Memory.Coverage.ToArray();
        Assert.Contains(first, b => b != 0);

        agent.Run("a"u8);
        Assert.Equal(first, agent.Memory.Coverage.ToArray());

        agent.Run(""u8);
        Assert.NotEqual(first, agent.Memory.Coverage.ToArray());
    }

    [Fact]
    public void TakeCoverageFeatures_ClearsTheMap_NextRunHasItsOwnCoverage()
    {
        using var agent = Start(nameof(CrashTargets.ThrowIfStartsWithX), assemblyPath: _instrumented.InstrumentedPath);
        var feedback = new CoverageFeedback(agent.Memory.Coverage.Length);
        agent.Run("a"u8);
        var expectedA = feedback.GetFeatures(agent.Memory.Coverage).ToArray();
        agent.Run(""u8);
        var expectedEmpty = feedback.GetFeatures(agent.Memory.Coverage).ToArray();
        Assert.NotEqual(expectedA, expectedEmpty);

        agent.Run("a"u8);
        Assert.Equal(expectedA, agent.TakeCoverageFeatures(feedback));
        Assert.DoesNotContain(agent.Memory.Coverage.ToArray(), b => b != 0);

        // Run doesn't clear the map again: it must only contain the edges of the new execution
        agent.Run(""u8);
        Assert.Equal(expectedEmpty, agent.TakeCoverageFeatures(feedback));
        agent.Run("a"u8);
        Assert.Equal(expectedA, agent.TakeCoverageFeatures(feedback));
    }

    private static AgentProcess StartBatchAgent(string target, string assemblyPath, TimeSpan? timeout = null) => AgentProcess.Start(new AgentProcessOptions
    {
        TargetAssemblyPath = assemblyPath,
        TargetName = "CrashTargets." + target,
        Timeout = timeout,
        BatchCapacity = 4096,
    });

    private static void SetBatch(AgentProcess agent, params byte[][] inputs)
    {
        agent.Memory.ClearBatch();
        foreach (var input in inputs)
        {
            Assert.True(agent.Memory.TryAddBatchInput(input));
        }
    }

    /// <summary>Runs an input and publishes its features, as the fuzzer does for a new corpus input.</summary>
    private static int[] RunAndPublish(AgentProcess agent, CoverageFeedback feedback, byte[] input)
    {
        Assert.Equal(ExecutionStatus.Success, agent.Run(input).Status);
        var features = agent.TakeCoverageFeatures(feedback).ToArray();
        Assert.NotEmpty(features);
        feedback.Add([.. features]);
        agent.PublishFeatures(features, input.Length);
        return features;
    }

    [Fact]
    public void RunBatch_KnownCoverage_RunsEveryInput_AndClearsTheMap()
    {
        using var agent = StartBatchAgent(nameof(CrashTargets.ThrowIfStartsWithX), _instrumented.InstrumentedPath);
        var feedback = new CoverageFeedback(agent.Memory.Coverage.Length);
        RunAndPublish(agent, feedback, "a"u8.ToArray());
        var executions = agent.ExecutionCount;

        SetBatch(agent, "a"u8.ToArray(), "b"u8.ToArray(), "c"u8.ToArray());
        var result = agent.RunBatch();
        Assert.Equal(2, result.Index);
        Assert.False(result.Interesting);
        Assert.False(result.NeedsProcessing);
        Assert.Equal(ExecutionStatus.Success, result.Result.Status);
        Assert.Equal(executions + 3, agent.ExecutionCount);
        Assert.DoesNotContain(agent.Memory.Coverage.ToArray(), b => b != 0);

        // The map is clean: a single run after the batch only has its own coverage
        agent.Run(""u8);
        var empty = feedback.GetFeatures(agent.Memory.Coverage).ToArray();
        agent.Run(""u8);
        Assert.Equal(empty, agent.TakeCoverageFeatures(feedback));
    }

    [Fact]
    public void RunBatch_StopsAtTheFirstInterestingInput_WithItsCoverage()
    {
        using var agent = StartBatchAgent(nameof(CrashTargets.ThrowIfStartsWithX), _instrumented.InstrumentedPath);
        var feedback = new CoverageFeedback(agent.Memory.Coverage.Length);
        agent.Run(""u8);
        var expected = agent.TakeCoverageFeatures(feedback).ToArray();
        RunAndPublish(agent, feedback, "a"u8.ToArray());

        SetBatch(agent, "b"u8.ToArray(), [], "c"u8.ToArray());
        var result = agent.RunBatch();
        Assert.Equal(1, result.Index);
        Assert.True(result.Interesting);
        Assert.True(result.NeedsProcessing);
        Assert.Equal(expected, agent.TakeCoverageFeatures(feedback));
    }

    [Fact]
    public void RunBatch_SmallerInputWithTheSameCoverage_IsInteresting()
    {
        using var agent = StartBatchAgent(nameof(CrashTargets.ThrowIfStartsWithX), _instrumented.InstrumentedPath);
        var feedback = new CoverageFeedback(agent.Memory.Coverage.Length);
        RunAndPublish(agent, feedback, "aa"u8.ToArray());

        SetBatch(agent, "bb"u8.ToArray(), "ccc"u8.ToArray(), "d"u8.ToArray(), "e"u8.ToArray());
        var result = agent.RunBatch();
        Assert.Equal(2, result.Index);
        Assert.True(result.Interesting);
    }

    [Fact]
    public void RunBatch_Exception_StopsAtTheCrashingInput()
    {
        using var agent = StartBatchAgent(nameof(CrashTargets.ThrowIfStartsWithX), _instrumented.InstrumentedPath);
        var feedback = new CoverageFeedback(agent.Memory.Coverage.Length);
        RunAndPublish(agent, feedback, "a"u8.ToArray());
        var pid = agent.ProcessId;

        SetBatch(agent, "a"u8.ToArray(), "Xyz"u8.ToArray(), "a"u8.ToArray());
        var result = agent.RunBatch(RunFlags.CmpLog);
        Assert.Equal(1, result.Index);
        Assert.False(result.Interesting);
        Assert.True(result.NeedsProcessing);
        Assert.Equal(CrashKind.Exception, result.Result.Crash!.Kind);
        Assert.Equal("Input starts with X", result.Result.Crash.Message);

        // The agent keeps running, and the next execution doesn't see the coverage of the crash
        Assert.Equal(pid, agent.ProcessId);
        agent.Run("a"u8);
        Assert.False(feedback.HasNewFeatures(agent.TakeCoverageFeatures(feedback)));
    }

    [Fact]
    public void RunBatch_Timeout_ReportsTheInputThatHangs()
    {
        // Not instrumented: no coverage, nothing is interesting
        using var agent = StartBatchAgent(nameof(CrashTargets.Hang), SamplesPath, timeout: TimeSpan.FromMilliseconds(500));
        SetBatch(agent, [0], [2], [1], [0]);
        var result = agent.RunBatch();
        Assert.Equal(2, result.Index);
        Assert.Equal(CrashKind.Timeout, result.Result.Crash!.Kind);

        // A new agent runs the next inputs
        SetBatch(agent, [0], [2]);
        result = agent.RunBatch();
        Assert.Equal(1, result.Index);
        Assert.False(result.NeedsProcessing);
        Assert.Equal(2, agent.ProcessStartCount);
    }

    [Fact]
    public void RunBatch_TheTimeoutAppliesToEachInput()
    {
        // Each input takes 150 ms: the batch takes longer than the timeout, but no input does. The timeout is much longer
        // than an input, as the first one can be slow on a busy machine
        using var agent = StartBatchAgent(nameof(CrashTargets.Sleep), SamplesPath, timeout: TimeSpan.FromMilliseconds(1500));
        SetBatch(agent, [150], [150], [150], [150], [150], [150], [150], [150], [150], [150], [150], [150]);
        var result = agent.RunBatch();
        Assert.Equal(11, result.Index);
        Assert.Equal(ExecutionStatus.Success, result.Result.Status);
    }

    [Fact]
    public void RunBatch_ProcessDeath_ReportsTheInputThatKilledIt()
    {
        using var agent = StartBatchAgent(nameof(CrashTargets.FailFastIfOne), SamplesPath);
        SetBatch(agent, [0], [0], [1], [0]);
        var result = agent.RunBatch();
        Assert.Equal(2, result.Index);
        Assert.Equal(CrashKind.FailFast, result.Result.Crash!.Kind);
    }

    [Fact]
    public void Run_Exception_ReportsCrashAndKeepsProcess()
    {
        using var agent = Start(nameof(CrashTargets.ThrowIfStartsWithX));
        var pid = agent.ProcessId;
        var result = agent.Run("Xabc"u8);
        Assert.Equal(ExecutionStatus.Crash, result.Status);
        Assert.Equal(CrashKind.Exception, result.Crash!.Kind);
        Assert.Equal("System.InvalidOperationException", result.Crash.ExceptionType);
        Assert.Equal("Input starts with X", result.Crash.Message);
        Assert.Equal("Samples.Targets.CrashTargets.ThrowIfStartsWithX", result.Crash.Frames[0]);

        Assert.Equal(ExecutionStatus.Success, agent.Run("abc"u8).Status);
        Assert.Equal(pid, agent.ProcessId);

        Assert.Equal(result.Crash.Hash, agent.Run("Xdef"u8).Crash!.Hash);
    }

    [Fact]
    public void Run_IgnoredException()
    {
        using var agent = Start(nameof(CrashTargets.IgnoredFormatException));
        var result = agent.Run("abc"u8);
        Assert.Equal(ExecutionStatus.Success, result.Status);
        Assert.True(result.IgnoredException);
        Assert.False(agent.Run("12"u8).IgnoredException);
    }

    [Fact]
    public void Run_AsyncException()
    {
        using var agent = Start(nameof(CrashTargets.Async));
        Assert.Equal(ExecutionStatus.Success, agent.Run("abcd"u8).Status);
        var result = agent.Run("XXXX"u8);
        Assert.Equal(CrashKind.Exception, result.Crash!.Kind);
        Assert.Equal("async crash", result.Crash.Message);
    }

    [Fact]
    public void Run_TraceAssert_IsAnException()
    {
        using var agent = Start(nameof(CrashTargets.TraceAssert));
        var result = agent.Run([1]);
        Assert.Equal(CrashKind.Exception, result.Crash!.Kind);
        Assert.Equal("Meziantou.FuzzTesting.Agent.DebugAssertException", result.Crash.ExceptionType);
        Assert.Contains("value must be 255", result.Crash.Message, StringComparison.Ordinal);
        Assert.Equal(ExecutionStatus.Success, agent.Run([255]).Status);
    }

    [Theory]
    [InlineData(nameof(CrashTargets.SwallowedAssert))]
    [InlineData(nameof(CrashTargets.SwallowedAssertOnAnotherThread))]
    public void Run_SwallowedAssert_IsACrash(string target)
    {
        using var agent = Start(target);
        Assert.Equal(ExecutionStatus.Success, agent.Run([0]).Status);

        string? hash = null;
        for (var i = 0; i < 5; i++)
        {
            var crash = agent.Run([1]).Crash!;
            Assert.Equal(CrashKind.Exception, crash.Kind);
            Assert.Equal("Meziantou.FuzzTesting.Agent.DebugAssertException", crash.ExceptionType);
            Assert.Contains("value must not be 1 or 2", crash.Message, StringComparison.Ordinal);

            // The stack of the assertion, down to the code of the target
            Assert.Contains("Samples.Targets.CrashTargets.Check", crash.Frames);
            Assert.Contains("Samples.Targets.CrashTargets.TryCheck", crash.Frames);
            Assert.Contains(crash.Frames, frame => frame.Contains(target, StringComparison.Ordinal));
            Assert.DoesNotContain("AgentHost", crash.StackTrace, StringComparison.Ordinal);
            hash ??= crash.Hash;
            Assert.Equal(hash, crash.Hash);

            // Not reported again by the next execution
            Assert.Equal(ExecutionStatus.Success, agent.Run([0]).Status);
        }
    }

    [Fact]
    public void Run_SwallowedAssert_IsReportedInsteadOfTheNextException()
    {
        using var agent = Start(nameof(CrashTargets.SwallowedAssert));
        Assert.Equal("Meziantou.FuzzTesting.Agent.DebugAssertException", agent.Run([2]).Crash!.ExceptionType);
    }

    [Fact]
    public void Run_AssertAfterTheEndOfTheExecution_IsNotReportedByTheNextOne()
    {
        using var agent = Start(nameof(CrashTargets.AssertAfterTheEnd));
        Assert.Equal(ExecutionStatus.Success, agent.Run([1]).Status);
        Assert.Equal(ExecutionStatus.Success, agent.Run([0]).Status);
        Assert.Equal(ExecutionStatus.Success, agent.Run([0]).Status);
    }

    [Fact]
    public void Run_Timeout_KillsAndRestarts()
    {
        using var agent = Start(nameof(CrashTargets.Hang), timeout: TimeSpan.FromMilliseconds(500));
        var pid = agent.ProcessId;
        var result = agent.Run([1]);
        Assert.Equal(CrashKind.Timeout, result.Crash!.Kind);
        Assert.False(agent.IsRunning);

        Assert.Equal(ExecutionStatus.Success, agent.Run([0]).Status);
        Assert.NotEqual(pid, agent.ProcessId);
        Assert.Equal(2, agent.ProcessStartCount);
    }

    [Fact]
    public void Run_StackOverflow()
    {
        using var agent = Start(nameof(CrashTargets.StackOverflow));
        var result = agent.Run([1, 0, 0, 0]);
        Assert.Equal(CrashKind.StackOverflow, result.Crash!.Kind);
        Assert.Contains("Samples.Targets.CrashTargets.Recurse (recursive)", result.Crash.Frames);
        Assert.Contains("Samples.Targets.CrashTargets.StackOverflow", result.Crash.Frames);

        // Another input with the same recursion has the same hash
        var second = agent.Run([2, 0, 0, 0]);
        Assert.Equal(CrashKind.StackOverflow, second.Crash!.Kind);
        Assert.Equal(result.Crash.Hash, second.Crash.Hash);

        Assert.Equal(ExecutionStatus.Crash, agent.Run([3, 0, 0, 0]).Status);
        Assert.Equal(3, agent.ProcessStartCount);
    }

    [Theory]
    [InlineData(256)]
    [InlineData(1024)]
    public void Run_StackOverflow_ExceptionHandlingNeedsMoreStack(int stackSizeKB)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64, "The target needs Windows x64");

        using var agent = AgentProcess.Start(new AgentProcessOptions
        {
            TargetAssemblyPath = SamplesPath,
            TargetName = "CrashTargets." + nameof(CrashTargets.StackOverflowWithLargeHandler),
            StackSizeKB = stackSizeKB,
        });
        var result = agent.Run([1, 0, 0, 0]);
        Assert.Equal(CrashKind.StackOverflow, result.Crash!.Kind);
        Assert.Contains("Samples.Targets.CrashTargets.Recurse (recursive)", result.Crash.Frames);
        Assert.Contains("Samples.Targets.CrashTargets.StackOverflowWithLargeHandler", result.Crash.Frames);
    }

    [Fact]
    public void Run_MutualRecursion_StackOverflow()
    {
        using var agent = Start(nameof(CrashTargets.MutualRecursion));
        var first = agent.Run([1]);
        var second = agent.Run([2]);
        Assert.Equal(CrashKind.StackOverflow, first.Crash!.Kind);
        Assert.Contains("Samples.Targets.CrashTargets.Ping (recursive)", first.Crash.Frames);
        Assert.Contains("Samples.Targets.CrashTargets.Pong (recursive)", first.Crash.Frames);
        Assert.Equal(first.Crash.Hash, second.Crash!.Hash);
    }

    [Fact]
    public void Run_FailFast()
    {
        using var agent = Start(nameof(CrashTargets.FailFast));
        var result = agent.Run([7]);
        Assert.Equal(CrashKind.FailFast, result.Crash!.Kind);
        Assert.Contains("Fuzz failfast 7", result.Crash.Output, StringComparison.Ordinal);
        Assert.Equal(ExecutionStatus.Crash, agent.Run([8]).Status);
    }

    [Fact]
    public void Run_AccessViolation()
    {
        using var agent = Start(nameof(CrashTargets.AccessViolation));
        var result = agent.Run([1]);
        Assert.Equal(CrashKind.AccessViolation, result.Crash!.Kind);
    }

    [Fact]
    public void Run_UnhandledExceptionOnAnotherThread()
    {
        using var agent = Start(nameof(CrashTargets.UnhandledThreadException));
        var result = agent.Run([5]);
        Assert.Equal(CrashKind.UnhandledException, result.Crash!.Kind);
        Assert.Equal("System.InvalidOperationException", result.Crash.ExceptionType);
        Assert.Equal("Thread exception 5", result.Crash.Message);
    }

    [Fact]
    public void Run_EnvironmentExit()
    {
        using var agent = Start(nameof(CrashTargets.EnvironmentExit));
        var result = agent.Run([1]);
        Assert.Equal(CrashKind.UnexpectedExit, result.Crash!.Kind);
        Assert.Equal(42, result.Crash.ExitCode);
    }

    [Fact]
    public void Run_ManagedOutOfMemory()
    {
        using var agent = Start(nameof(CrashTargets.ManagedOutOfMemory), memoryLimitMB: 256);
        using var monitor = new PeakMemoryMonitor(agent);
        var result = agent.Run([1]);
        Assert.Equal(CrashKind.OutOfMemory, result.Crash!.Kind);
        AssertPeakMemory(agent, monitor, 256);

        // The agent exits after an out of memory: the next execution runs in a new process
        Assert.Equal(CrashKind.OutOfMemory, agent.Run([2]).Crash!.Kind);
        Assert.Equal(2, agent.ProcessStartCount);
    }

    [Fact]
    public void Run_UnmanagedOutOfMemory()
    {
        using var agent = Start(nameof(CrashTargets.UnmanagedOutOfMemory), memoryLimitMB: 256);
        using var monitor = new PeakMemoryMonitor(agent);
        var result = agent.Run([1]);
        AssertPeakMemory(agent, monitor, 256);
        Assert.Equal(CrashKind.OutOfMemory, result.Crash!.Kind);
    }

    [Fact]
    public void Run_LargeAllocation()
    {
        using var agent = Start(nameof(CrashTargets.Allocate), memoryLimitMB: 1024, mallocLimitMB: 64);
        Assert.Equal(ExecutionStatus.Success, agent.Run(BitConverter.GetBytes(1024 * 1024)).Status);

        var result = agent.Run(BitConverter.GetBytes(100 * 1024 * 1024));
        Assert.Equal(CrashKind.LargeAllocation, result.Crash!.Kind);
        Assert.True(result.AllocatedBytes > 64 * 1024 * 1024);
    }

    [Fact]
    public void Run_LargeAllocationOnAnotherThread()
    {
        using var agent = Start(nameof(CrashTargets.AllocateAfterAwait), memoryLimitMB: 1024, mallocLimitMB: 64);
        Assert.Equal(ExecutionStatus.Success, agent.Run(BitConverter.GetBytes(1024 * 1024)).Status);

        var result = agent.Run(BitConverter.GetBytes(100 * 1024 * 1024));
        Assert.Equal(CrashKind.LargeAllocation, result.Crash!.Kind);
        Assert.True(result.AllocatedBytes > 64 * 1024 * 1024);
    }

    [Fact]
    public void Run_AllocationOverMemoryLimit_IsOutOfMemory()
    {
        using var agent = Start(nameof(CrashTargets.Allocate), memoryLimitMB: 256, mallocLimitMB: 0);
        var result = agent.Run(BitConverter.GetBytes(500 * 1024 * 1024));
        Assert.Equal(CrashKind.OutOfMemory, result.Crash!.Kind);
    }

    [Fact]
    public void Run_Leak_RecyclesAgent()
    {
        var log = new List<string>();
        using var agent = Start(nameof(CrashTargets.Leak), memoryLimitMB: 1024, recycleThreshold: 0.1, log: line =>
        {
            lock (log)
            {
                log.Add(line);
            }
        });
        for (var i = 0; i < 1000; i++)
        {
            Assert.Equal(ExecutionStatus.Success, agent.Run([1]).Status);
        }

        Assert.True(agent.RecycleCount >= 1);
        Assert.Contains(agent.Warnings, w => w.Contains("memory leak", StringComparison.Ordinal));

        // The warnings are logged when they occur, with the WARNING: prefix
        lock (log)
        {
            Assert.Contains(log, line => line.StartsWith("WARNING: The agent uses ", StringComparison.Ordinal) && line.Contains("memory leak", StringComparison.Ordinal));
            Assert.All(agent.Warnings, warning => Assert.DoesNotContain(warning, log));
        }
    }

    [Fact]
    public void MacOS_TheAgentLimitsItsAddressSpace()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "macOS has no Job Object or cgroup: the agent limits itself");
        var log = new List<string>();
        using var agent = Start(nameof(CrashTargets.Ok), log: line => { lock (log) { log.Add(line); } });
        Assert.StartsWith("address space limit of the agent (RLIMIT_AS), GC heap hard limit, working set polling every ", agent.MemoryLimitDescription, StringComparison.Ordinal);
        Assert.DoesNotContain(agent.Warnings, w => w.Contains("memory limit", StringComparison.OrdinalIgnoreCase));
        lock (log)
        {
            Assert.DoesNotContain(log, line => line.Contains("Hard memory limit", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void TargetAttributeLimits_AreApplied()
    {
        using var agent = Start(nameof(CrashTargets.WithLimits));
        Assert.Equal(300, agent.MemoryLimitMB);
        Assert.Equal(100, agent.MallocLimitMB);
        Assert.Equal(512, agent.StackSizeKB);
        Assert.Equal(TimeSpan.FromMilliseconds(1234), agent.Timeout);

        // The hard limit (when available) is the one of the target, not the default of the first launch
        Assert.DoesNotContain("2048 MB", agent.MemoryLimitDescription, StringComparison.Ordinal);
        if (agent.MemoryLimitDescription.Contains("Job Object", StringComparison.Ordinal) || agent.MemoryLimitDescription.Contains("memory.max", StringComparison.Ordinal))
        {
            Assert.Contains("300 MB", agent.MemoryLimitDescription, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void OptionsOverrideTargetAttributeLimits()
    {
        using var agent = Start(nameof(CrashTargets.WithLimits), memoryLimitMB: 400, timeout: TimeSpan.FromSeconds(3));
        Assert.Equal(400, agent.MemoryLimitMB);
        Assert.Equal(TimeSpan.FromSeconds(3), agent.Timeout);
    }

    [Fact]
    public void TrackReads_FillsReadLog()
    {
        using var agent = Start(nameof(CrashTargets.ReadSomething));
        agent.Run([1, 0, 0, 0, (byte)'a', (byte)'b', (byte)'\\', (byte)'x', (byte)'c'], RunFlags.TrackReads);
        Assert.Equal(
            [
                new FuzzInputRead(0, 4, FuzzInputReadKind.Int32),
                new FuzzInputRead(4, 4, FuzzInputReadKind.String),
                new FuzzInputRead(8, 1, FuzzInputReadKind.Boolean),
            ],
            agent.Memory.ReadLog.ToArray());

        agent.Run([1, 2, 3]);
        Assert.True(agent.Memory.ReadLog.IsEmpty);
    }

    [Fact]
    public void TargetNotFound_Throws()
    {
        var ex = Assert.Throws<FuzzTargetException>(() => Start("DoesNotExist"));
        Assert.Contains("not found", ex.Message, StringComparison.Ordinal);
    }

    private static void AssertPeakMemory(AgentProcess agent, PeakMemoryMonitor monitor, int limitMB)
    {
        // With a hard limit (Job Object, cgroup), the process can't go over the limit; the monitor may still see a few MB more.
        // Without one (e.g. cgroup not writable), only the polling stops the process: it is best effort, and a busy
        // machine delays the polling thread.
        var hasHardLimit = agent.MemoryLimitDescription.Contains("Job Object", StringComparison.Ordinal) || agent.MemoryLimitDescription.Contains("memory.max", StringComparison.Ordinal);
        var marginMB = hasHardLimit ? 64 : 512;
        var peakMB = monitor.PeakWorkingSet / (1024 * 1024);
        Assert.True(peakMB < limitMB + marginMB, $"Peak working set {peakMB} MB, limit {limitMB} MB ({agent.MemoryLimitDescription})");
    }

    /// <summary>Samples the working set of the agent during a test.</summary>
    private sealed class PeakMemoryMonitor : IDisposable
    {
        private readonly Thread _thread;
        private volatile bool _stop;

        public PeakMemoryMonitor(AgentProcess agent)
        {
            var process = System.Diagnostics.Process.GetProcessById(agent.ProcessId);
            _thread = new Thread(() =>
            {
                while (!_stop)
                {
                    try
                    {
                        process.Refresh();
                        if (process.HasExited)
                            return;

                        PeakWorkingSet = Math.Max(PeakWorkingSet, process.WorkingSet64);
                    }
                    catch (InvalidOperationException)
                    {
                        return;
                    }

                    Thread.Sleep(5);
                }
            });
            _thread.Start();
        }

        public long PeakWorkingSet { get; private set; }

        public void Dispose()
        {
            _stop = true;
            _thread.Join();
        }
    }

    [Fact]
    public void InputLongerThanMaximum_IsTruncated()
    {
        using var agent = AgentProcess.Start(new AgentProcessOptions { TargetAssemblyPath = SamplesPath, TargetName = "CrashTargets.Ok", MaxInputLength = 16 });
        Assert.Equal(ExecutionStatus.Success, agent.Run(new byte[100]).Status);
        Assert.Equal(16, agent.Memory.Input.Length);
    }
}
