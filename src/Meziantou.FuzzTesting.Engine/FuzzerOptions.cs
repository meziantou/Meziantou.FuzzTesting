using Meziantou.FuzzTesting.Instrumentation;
using Meziantou.FuzzTesting.Solver;

namespace Meziantou.FuzzTesting.Engine;

public sealed class FuzzerOptions
{
    public const int DefaultMaxLength = 4096;

    /// <summary>The assembly containing the fuzz target, as built (instrumented by the fuzzer unless <see cref="Instrument"/> is <see langword="false"/>).</summary>
    public required string TargetAssemblyPath { get; init; }

    public string? TargetName { get; init; }

    /// <summary>
    /// Directory of the fuzzing project (see <see cref="FuzzProjectLayout"/>). The inputs of its
    /// <c>Corpus/&lt;Type.Method&gt;</c> and <c>Regressions/&lt;Type.Method&gt;</c> folders are loaded as seeds. Defaults to the
    /// current directory.
    /// </summary>
    public string? ProjectDirectory { get; init; }

    /// <summary>Directory for the corpus, crashes and statistics. Defaults to <c>&lt;project&gt;/.fuzz/&lt;Type.Method&gt;</c>.</summary>
    public string? OutputDirectory { get; init; }

    /// <summary>
    /// Directory of the instrumented assemblies, shared by the targets of the project and reused while the build output
    /// and the instrumentation options don't change. Defaults to <c>&lt;project&gt;/.fuzz/.instrumented</c>, or
    /// <c>&lt;output&gt;/.instrumented</c> when <see cref="OutputDirectory"/> is set and <see cref="ProjectDirectory"/> is not.
    /// </summary>
    public string? InstrumentationCacheDirectory { get; init; }

    /// <summary>Log more details, such as the list of the instrumented assemblies.</summary>
    public bool Verbose { get; init; }

    /// <summary>Directory of the corpus. Defaults to <c>&lt;output&gt;/corpus</c>. Existing files are used as seeds.</summary>
    public string? CorpusDirectory { get; init; }

    /// <summary>Directory where crashes are saved. Defaults to <c>&lt;output&gt;/crashes</c>.</summary>
    public string? CrashDirectory { get; init; }

    /// <summary>Additional directories of initial inputs. They are not modified.</summary>
    public IList<string> SeedDirectories { get; } = [];

    /// <summary>Dictionary files (AFL/libFuzzer format).</summary>
    public IList<string> DictionaryFiles { get; } = [];

    /// <summary>Instrument the directory of <see cref="TargetAssemblyPath"/> before fuzzing.</summary>
    public bool Instrument { get; init; } = true;

    public InstrumentationOptions Instrumentation { get; init; } = new();

    /// <summary>Maximum input length. <see langword="null"/>: the target's setting, or 4096.</summary>
    public int? MaxLength { get; init; }

    /// <summary>Stop after this duration.</summary>
    public TimeSpan? MaxTime { get; init; }

    /// <summary>Stop after this number of executions.</summary>
    public long? MaxExecutions { get; init; }

    /// <summary>Seed of the random generator, for reproducible sessions.</summary>
    public int? Seed { get; init; }

    public TimeSpan? Timeout { get; init; }

    public int? MemoryLimitMB { get; init; }

    public int? MallocLimitMB { get; init; }

    public int? StackSizeKB { get; init; }

    /// <summary>Stop at the first crash (like libFuzzer). Otherwise, keep fuzzing and save each unique crash.</summary>
    public bool StopOnFirstCrash { get; init; }

    /// <summary>Use the comparison operands recorded by the instrumentation (cmp dictionary, input-to-state).</summary>
    public bool UseCmpLog { get; init; } = true;

    /// <summary>Use the string and UTF-8 literals of the instrumented assemblies as a dictionary.</summary>
    public bool UseLiteralDictionary { get; init; }

    /// <summary>Solve the comparisons that always go the same way, to reach branches that mutations don't reach. Requires <see cref="UseCmpLog"/>.</summary>
    public bool UseSolver { get; init; } = true;

    /// <summary>The solver to use: the built-in solver, Z3, or both (Z3 when the built-in solver finds nothing and Z3 is available).</summary>
    public SolverKind Solver { get; init; } = SolverKind.Auto;

    /// <summary>Maximum duration of one solver query.</summary>
    public TimeSpan SolverTimeout { get; init; } = TimeSpan.FromMilliseconds(200);

    /// <summary>
    /// Explore the paths of the corpus inputs with concolic execution: the target is also instrumented to track how
    /// integer values derive from the input, and the solver negates the branches of each path to reach new ones.
    /// Slower than the other stages; requires <see cref="UseSolver"/> and <see cref="Instrument"/>.
    /// </summary>
    public bool Concolic { get; init; }

    /// <summary>
    /// Start concolic execution when the coverage stalls (no new coverage in 200,000 executions, or in 2 minutes), when
    /// <see cref="Concolic"/> is not set. Only the first worker of <see cref="Jobs"/> starts it.
    /// </summary>
    public bool AutoConcolic { get; init; } = true;

    /// <summary>
    /// Use the value profile of the comparisons as feedback (like libFuzzer's <c>-use_value_profile</c>): an input whose
    /// comparison operands are closer (more equal bits, a longer common prefix) or that matches a new value at a
    /// comparison is kept. Finds comparisons that input-to-state can't, at the cost of a larger corpus and slower executions.
    /// </summary>
    public bool ValueProfile { get; init; }

    /// <summary>Maximum number of mutations stacked on an input before it is replaced.</summary>
    public int MutationDepth { get; init; } = 5;

    /// <summary>Interval between status lines when nothing new is found.</summary>
    public TimeSpan StatusInterval { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>Path of Meziantou.FuzzTesting.Agent.dll. Defaults to the agent shipped with the engine.</summary>
    public string? AgentPath { get; init; }

    public IDictionary<string, string?> EnvironmentVariables { get; } = new Dictionary<string, string?>(StringComparer.Ordinal);

    /// <summary>Receives the status lines and messages.</summary>
    public Action<string>? Log { get; init; }

    /// <summary>
    /// Number of workers, each with its own agent and fuzzing loop (like libFuzzer's <c>-jobs</c>/<c>-fork</c>). The
    /// workers share the corpus directory and load the inputs found by the others periodically.
    /// <see cref="MaxExecutions"/> is the total for all the workers.
    /// </summary>
    public int Jobs { get; init; } = 1;

    /// <summary>
    /// How long the engine and the agent spin, waiting for each other, before blocking (see
    /// <see cref="AgentProcessOptions.SpinWaitMicroseconds"/>). <see langword="null"/>: spin when the machine has a core
    /// for each engine and agent (<see cref="Jobs"/> workers, with a second agent for <see cref="Concolic"/>). 0: never spin.
    /// </summary>
    public int? SpinWaitMicroseconds { get; init; }

    /// <summary>
    /// Maximum number of inputs run by the agent in one round trip: the agent stops a batch at the first input that
    /// crashes or may find new coverage. Batches are smaller for slower targets, so a batch runs for about 1 ms.
    /// <see langword="null"/>: <see cref="Fuzzer.DefaultMaxBatchSize"/>. 1: no batches. At most <see cref="Fuzzer.MaxBatchSize"/>.
    /// </summary>
    public int? BatchSize { get; init; }

    /// <summary>
    /// Run the target in the process of the fuzzer instead of an agent process: no round trip per execution, but no
    /// isolation. A crash that ends the process (stack overflow, FailFast, native crash) ends the fuzzer: its input is
    /// saved as a crash the next time the fuzzer starts with the same output directory. A timeout saves the input and
    /// ends the process. The memory limit is not enforced. Not supported with <see cref="Jobs"/> greater than 1.
    /// </summary>
    public bool InProcess { get; init; }

    /// <summary>
    /// Make the run depend only on <see cref="Seed"/> and the target, not on the speed of the machine: the budgets of the
    /// stages count executions instead of time, the batches have a fixed size, the corpus doesn't prefer the faster
    /// inputs, the results of the solvers are waited for, and concolic execution starts only when the coverage stalls (in
    /// executions). Two runs with the same seed and <see cref="MaxExecutions"/> then run the same inputs. Slower: the
    /// solvers don't run while the fuzzer mutates. A solver query that reaches <see cref="SolverTimeout"/>, an execution
    /// that reaches <see cref="Timeout"/> and a target that isn't deterministic still make runs differ. Not supported with
    /// <see cref="Jobs"/> greater than 1.
    /// </summary>
    public bool Deterministic { get; init; }

    /// <summary>Interval between two loads of the inputs found by the other workers.</summary>
    public TimeSpan CorpusSyncInterval { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>The index of the worker when <see cref="Jobs"/> is greater than 1.</summary>
    internal int WorkerIndex { get; init; }

    internal FuzzerOptions CreateWorkerOptions(int index, int seed, long? maxExecutions, Action<string>? log)
    {
        var result = new FuzzerOptions
        {
            TargetAssemblyPath = TargetAssemblyPath,
            TargetName = TargetName,
            OutputDirectory = OutputDirectory,
            ProjectDirectory = ProjectDirectory,
            InstrumentationCacheDirectory = InstrumentationCacheDirectory,
            Verbose = Verbose,
            CorpusDirectory = CorpusDirectory,
            CrashDirectory = CrashDirectory,
            Instrument = Instrument,
            Instrumentation = Instrumentation,
            MaxLength = MaxLength,
            MaxTime = MaxTime,
            MaxExecutions = maxExecutions,
            Seed = seed,
            Timeout = Timeout,
            MemoryLimitMB = MemoryLimitMB,
            MallocLimitMB = MallocLimitMB,
            StackSizeKB = StackSizeKB,
            StopOnFirstCrash = StopOnFirstCrash,
            UseCmpLog = UseCmpLog,
            UseLiteralDictionary = UseLiteralDictionary,
            UseSolver = UseSolver,
            Solver = Solver,
            SolverTimeout = SolverTimeout,
            Concolic = Concolic,
            AutoConcolic = AutoConcolic,
            ValueProfile = ValueProfile,
            MutationDepth = MutationDepth,
            StatusInterval = StatusInterval,
            AgentPath = AgentPath,
            Log = log,
            Jobs = Jobs,
            SpinWaitMicroseconds = SpinWaitMicroseconds,
            BatchSize = BatchSize,
            InProcess = InProcess,
            Deterministic = Deterministic,
            CorpusSyncInterval = CorpusSyncInterval,
            WorkerIndex = index,
        };

        foreach (var directory in SeedDirectories)
            result.SeedDirectories.Add(directory);

        foreach (var file in DictionaryFiles)
            result.DictionaryFiles.Add(file);

        foreach (var (key, value) in EnvironmentVariables)
            result.EnvironmentVariables[key] = value;

        return result;
    }
}
