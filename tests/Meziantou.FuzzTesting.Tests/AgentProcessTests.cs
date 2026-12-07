using System.Text;
using Meziantou.FuzzTesting.Core;
using Meziantou.FuzzTesting.Engine;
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

    private static AgentProcess Start(string target, int? memoryLimitMB = null, int? mallocLimitMB = null, TimeSpan? timeout = null, string? assemblyPath = null, double recycleThreshold = 0.8)
    {
        return AgentProcess.Start(new AgentProcessOptions
        {
            TargetAssemblyPath = assemblyPath ?? SamplesPath,
            TargetName = "CrashTargets." + target,
            MemoryLimitMB = memoryLimitMB,
            MallocLimitMB = mallocLimitMB,
            Timeout = timeout,
            RecycleMemoryThreshold = recycleThreshold,
        });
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
        using var agent = Start(nameof(CrashTargets.Leak), memoryLimitMB: 1024, recycleThreshold: 0.1);
        for (var i = 0; i < 1000; i++)
        {
            Assert.Equal(ExecutionStatus.Success, agent.Run([1]).Status);
        }

        Assert.True(agent.RecycleCount >= 1);
        Assert.Contains(agent.Warnings, w => w.Contains("memory leak", StringComparison.Ordinal));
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
        if (agent.MemoryLimitDescription.Contains("Job Object", StringComparison.Ordinal) || agent.MemoryLimitDescription.Contains("cgroup", StringComparison.Ordinal))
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
        var hasHardLimit = agent.MemoryLimitDescription.Contains("Job Object", StringComparison.Ordinal) || agent.MemoryLimitDescription.Contains("cgroup", StringComparison.Ordinal);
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
