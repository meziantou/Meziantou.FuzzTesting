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

    /// <summary>Size in bytes of the block trace bitmap (a power of 2), for targets instrumented with <c>TraceBlocks</c>. 0: disabled.</summary>
    public int BlockTraceSize { get; init; }

    /// <summary>Capacity of the symbolic trace in nodes, for targets instrumented with <c>Symbolic</c>. 0: disabled.</summary>
    public int SymbolicNodeCapacity { get; init; }

    /// <summary>Capacity of the symbolic trace in branches.</summary>
    public int SymbolicBranchCapacity { get; init; }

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

    /// <summary>Receives warnings and information messages.</summary>
    public Action<string>? Log { get; init; }
}
