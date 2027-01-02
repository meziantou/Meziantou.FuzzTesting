namespace Meziantou.FuzzTesting.Engine;

public sealed class AgentProcessOptions
{
    public const int DefaultMemoryLimitMB = 2048;
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    /// <summary>The (instrumented) assembly containing the fuzz target.</summary>
    public required string TargetAssemblyPath { get; init; }

    /// <summary>The name of the fuzz target. Can be omitted when the assembly contains a single target.</summary>
    public string? TargetName { get; init; }

    /// <summary>Path of Meziantou.FuzzTesting.Agent.dll. Defaults to the agent shipped with the engine.</summary>
    public string? AgentPath { get; init; }

    /// <summary>Directory for temporary files (shared memory, runtime configuration). Defaults to a new temporary directory.</summary>
    public string? WorkDirectory { get; init; }

    /// <summary>Maximum input size in bytes.</summary>
    public int MaxInputLength { get; init; } = 1024 * 1024;

    public int CoverageSize { get; init; } = Runtime.FuzzRuntime.DefaultCoverageSize;

    /// <summary>
    /// Records the value profile of the comparisons as extra features: how close the operands of each comparison are
    /// (number of equal bits, length of the common prefix). An input that gets closer to satisfying a comparison is
    /// kept, even without new edges. More corpus inputs and slower executions.
    /// </summary>
    public bool ValueProfile { get; init; }

    /// <summary>Size in bytes of the block trace bitmap (a power of 2), for targets instrumented with <c>TraceBlocks</c>. 0: disabled.</summary>
    public int BlockTraceSize { get; init; }

    /// <summary>Capacity of the symbolic trace in nodes, for targets instrumented with <c>Symbolic</c>. 0: disabled.</summary>
    public int SymbolicNodeCapacity { get; init; }

    /// <summary>Capacity of the symbolic trace in branches.</summary>
    public int SymbolicBranchCapacity { get; init; }

    /// <summary>
    /// Size in bytes of the batch region, to run several inputs in one round trip with <see cref="AgentProcess.RunBatch"/>.
    /// 0: no batches. Each input takes its length plus 4 bytes.
    /// </summary>
    public int BatchCapacity { get; init; }

    /// <summary>Maximum duration of one execution. <see langword="null"/>: the target's setting, or 10 seconds.</summary>
    public TimeSpan? Timeout { get; init; }

    public TimeSpan StartupTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Memory limit of the agent in MB. <see langword="null"/>: the target's setting, or 2048. 0: no limit.</summary>
    public int? MemoryLimitMB { get; init; }

    /// <summary>Maximum memory allocated by one execution in MB. <see langword="null"/>: the target's setting, or the memory limit. 0: no limit.</summary>
    public int? MallocLimitMB { get; init; }

    /// <summary>Stack size of the thread running the target in KB. <see langword="null"/>: the target's setting, or 1024.</summary>
    public int? StackSizeKB { get; init; }

    /// <summary>The agent is restarted when its memory goes over this fraction of the memory limit between executions (leaks).</summary>
    public double RecycleMemoryThreshold { get; init; } = 0.8;

    public IDictionary<string, string?> EnvironmentVariables { get; } = new Dictionary<string, string?>(StringComparer.Ordinal);

    /// <summary>
    /// How long the engine and the agent spin, waiting for each other, before blocking on the pipe. Spinning avoids the
    /// latency of waking up a thread, the main cost of an execution for a fast target, but uses a core per process.
    /// <see langword="null"/>: <see cref="GetDefaultSpinWaitMicroseconds"/> for one agent. 0: always block.
    /// </summary>
    public int? SpinWaitMicroseconds { get; init; }

    /// <summary>Runs the target with the race detector.</summary>
    internal Races.RaceDetectorSession? RaceDetector { get; init; }

    /// <summary>Receives warnings and information messages.</summary>
    public Action<string>? Log { get; init; }

    /// <summary>
    /// The default of <see cref="SpinWaitMicroseconds"/> when <paramref name="agentCount"/> agents run at the same time:
    /// spinning, unless the engines and the agents need more cores than the machine has.
    /// </summary>
    public static int GetDefaultSpinWaitMicroseconds(int agentCount) => agentCount * 2 <= Environment.ProcessorCount ? 200 : 0;
}
