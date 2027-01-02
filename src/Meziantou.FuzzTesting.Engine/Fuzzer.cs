using System.Diagnostics;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Meziantou.FuzzTesting.Core;
using Meziantou.FuzzTesting.Engine.Fuzzing;
using Meziantou.FuzzTesting.Engine.Mutations;
using Meziantou.FuzzTesting.Engine.Tools;
using Meziantou.FuzzTesting.Instrumentation;
using Meziantou.FuzzTesting.Runtime;
using Meziantou.FuzzTesting.Solver;

namespace Meziantou.FuzzTesting.Engine;

/// <summary>
/// Coverage-guided fuzzer: picks an input from the corpus, applies a few random mutations, runs the result in the
/// agent and keeps the inputs that hit new features (edge + hit-count bucket), like libFuzzer.
/// </summary>
public sealed class Fuzzer : IDisposable
{
    private const int LenControl = 100;

    // The rarity of the corpus entries (see Corpus.UpdateRarity) is updated once per this number of executions
    private const int RarityUpdateInterval = 1 << 15;
    private const int CmpLogSampleInterval = 64;
    private const int MaxInputToStateCandidates = 1024;

    // Input-to-state gets at most this share of the executions, so the mutations and the solver keep running
    private const double InputToStateBudget = 0.25;

    // The entries waiting for input-to-state: the oldest are dropped beyond this number, or beyond this number of
    // comparisons in all (about 17 MB, see InputToStateQueue). The queues of the mutants have the same comparison limit.
    private const int MaxInputToStateQueueLength = 1024;
    private const int MaxInputToStateQueueComparisons = 1 << 16;

    // A comparison (site and operands) is used by input-to-state for at most this number of entries: the inputs found by
    // input-to-state have the same comparisons as their parent, and would otherwise give the same candidates forever
    private const int MaxInputToStateComparisonUses = 4;

    // The uses are forgotten beyond this number of comparisons (about 50 MB): a target that compares hashes or counters
    // has new operands in each entry, and the table would grow for the whole run. The comparisons can then be used again.
    private const int MaxTrackedInputToStateComparisons = 1 << 20;

    // Input-to-state also runs on some of the mutated inputs whose comparisons are sampled, even when they find no new
    // coverage: a value that the coverage doesn't see (a key that is not found, a field compared at the end) is replaced
    // in the mutant, which may already have the other parts of the condition. At most this number of candidates per
    // mutant, and this number of mutants waiting (the oldest are dropped).
    private const int MaxMutantInputToStateCandidates = 32;
    private const int MaxMutantInputToStateQueueLength = 64;

    // Input-to-state on the mutants and the chained replacements get at most this share of the duration of the run. Its
    // candidates run in batches, but those that run again with the comparison log run one at a time: on a fast target, they
    // are slower than a batch of mutations by an order of magnitude, and a share of the executions doesn't limit their cost.
    private static readonly double MutantInputToStateTimeBudget = double.TryParse(Environment.GetEnvironmentVariable("MEZIANTOU_FUZZ_MUTANT_I2S_TIME"), System.Globalization.CultureInfo.InvariantCulture, out var budget) ? budget : 0.15;

    // The time budgets (input-to-state on mutants, AutoConcolic) allow at least this duration: a short run doesn't depend
    // on the load of the machine
    private static readonly TimeSpan MinimumTimeBudget = TimeSpan.FromSeconds(2);

    // FuzzerOptions.Deterministic: the budgets of the stages count executions, as if the target ran this number of times
    // per second (for the minimum budgets), and a concolic trace (an execution of the target instrumented for symbolic
    // execution, then its solving) counts as this number of executions
    private const double DeterministicExecutionsPerSecond = 10_000;
    private const long DeterministicConcolicTraceCost = 100;

    // After input-to-state on a corpus entry, this number of its candidates that found nothing run again with the
    // comparison log, and are queued as mutants: a second replacement can then satisfy a check that depends on the first
    // one, like a checksum over a field the first replacement changed (the repair of RedQueen)
    private const int SecondOrderInputToStateCandidates = 8;

    // The candidates of a second replacement are replaced again, up to this depth, with fewer candidates: a checksum
    // repaired, then a magic value written in the payload, then the checksum repaired again
    private const int MaxInputToStateDepth = 3;
    private const int HigherOrderInputToStateCandidates = 4;

    // Input-to-state can't replace an operand that is not in the input: a value that keeps its default because the input
    // doesn't set it (a key of another section of a file), but that another corpus entry sets. For the failed comparisons
    // of a new text entry whose operands are not in the input (at most this number, see QueueSpliceInputToState), the
    // entry is joined with this number of other entries (each one before and after it); input-to-state runs on the joined
    // inputs where the comparison has other operands. A comparison that is not solved is tried again later (the corpus has other entries
    // then), after this number of executions, doubled at each attempt, up to this number of attempts. It runs when the
    // queue of input-to-state is empty, within this share of the time and of the executions.
    private const int MaxSpliceComparisonsPerEntry = 2;
    private const int SpliceDonors = 32;
    private const int MaxSpliceAttemptsPerSite = 8;
    private const long SpliceRetryExecutions = 20_000;
    private const int MaxInsertionPositions = 32;
    private const int MaxInsertionsPerSplice = 256;
    private const int MaxSpliceQueueLength = 64;
    private const double SpliceBudget = 0.05;
    private const long MinimumSpliceExecutions = 2_000; // The first splices of a run (the seeds) are not delayed
    private static readonly TimeSpan MinimumSpliceTime = TimeSpan.FromMilliseconds(100);
    private static readonly bool SpliceInputToState = Environment.GetEnvironmentVariable("MEZIANTOU_FUZZ_SPLICE_I2S") != "off";
    private const long SolverCheckInterval = 1_000;

    // AutoConcolic: the coverage stalls when no new edge was found for as many executions (or as long) as it took to find
    // the last one, between these bounds. The mutations of a small target find its edges in a few thousand executions:
    // waiting 200,000 executions after them only delays the solver. With a maximum duration, concolic execution also
    // starts at this share of the run, when the coverage still grows slowly (new hit counts), so a short run uses it too.
    private const long AutoConcolicMinimumStallExecutions = 20_000;
    private const long AutoConcolicMaximumStallExecutions = 200_000;
    private const long AutoConcolicMinimumTimeStallExecutions = 1_000;
    private static readonly TimeSpan AutoConcolicMinimumStallTime = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan AutoConcolicMaximumStallTime = TimeSpan.FromMinutes(2);
    private const double AutoConcolicMaxTimeShare = 0.25;

    // Concolic execution started by AutoConcolic gets at most this share of the time of the fuzzing loop (the symbolic
    // runs and the solutions; the solver runs on another thread), counted from its start
    private const double AutoConcolicTimeBudget = 0.1;
    private const string InputToStateStage = "I2S";
    private const string SolverStage = "SOLVE";
    private const string ConcolicStage = "CONCOLIC";
    private const int SymbolicNodeCapacity = 256 * 1024;
    private const int SymbolicBranchCapacity = 16 * 1024;

    /// <summary>The maximum number of inputs of a batch when <see cref="FuzzerOptions.BatchSize"/> is not set.</summary>
    public const int DefaultMaxBatchSize = 64;

    /// <summary>The largest value of <see cref="FuzzerOptions.BatchSize"/>.</summary>
    public const int MaxBatchSize = 4096;

    // A batch runs for about this long: longer delays the reactions of the fuzzer (status, stop), shorter adds round trips
    private static readonly double BatchTargetTicks = Stopwatch.Frequency / 1000d;

    private readonly FuzzerOptions _options;
    private readonly Action<string> _log;
    private readonly Random _random;
    private readonly int _seed;
    private readonly string _outputDirectory;
    private readonly string _corpusDirectory;
    private readonly string _crashDirectory;
    private readonly string _statsPath;
    private readonly string _statePath;
    private readonly IFuzzExecutor _agent;
#pragma warning disable CA2213 // Same instance as _agent, which is disposed
    private readonly AgentProcess? _batchAgent;
#pragma warning restore CA2213
    private readonly int _maxBatchSize;
    private readonly List<BatchItem> _batchItems = [];
    private double _averageExecutionTicks;
    private readonly Corpus _corpus;
    private readonly CrashStore _crashes;
    private readonly CoverageFeedback _feedback;
    private readonly MutationDispatcher _dispatcher;
    private readonly Stopwatch _stopwatch = new();
    private readonly FuzzerStats _stats = new();
    private readonly int _maxLength;
    private readonly byte[] _buffer;
    private int _currentMaxLength;
    private long _executions;
    private long _lastRarityUpdate;

    // The executions that hit each edge, when the agent has no batch region to count them (see SharedMemory.EdgeHits)
    private uint[]? _localEdgeHits;
    private long _lastNewCoverageExecution;
    private long _lastLengthIncreaseExecution;
    private TimeSpan _lastNewCoverageTime;
    private TimeSpan _lastStatusTime;
    private long _nextPulse = 1;
    private long _peakMemoryMB;
    private FuzzerStopReason? _stopReason;
    private CancellationToken _cancellationToken;
    private readonly InputToStateQueue<CorpusEntry> _inputToStateQueue = new(MaxInputToStateQueueLength, MaxInputToStateQueueComparisons);
    private readonly InputToStateQueue<(CorpusEntry Parent, byte[] Data, int Depth)> _mutantInputToStateQueue = new(MaxMutantInputToStateQueueLength, MaxInputToStateQueueComparisons);
    private readonly Dictionary<int, int> _spliceAttempts = [];
    private readonly Dictionary<int, (CorpusEntry Entry, List<CmpLogEntry> Comparisons, long NextExecution)> _spliceRetries = [];
    private readonly Queue<(CorpusEntry Entry, List<CmpLogEntry> Comparisons, List<int> Sites)> _spliceQueue = new();
    private long _nextSpliceRetryCheck;
    private long _spliceCost;
    private long _runStartClock;

    // The candidates of a second replacement (depth 1 and more) wait in their own queue, run before the sampled mutants:
    // these come much more often, and would push them out of the queue before they run
    private readonly InputToStateQueue<(CorpusEntry Parent, byte[] Data, int Depth)> _chainedInputToStateQueue = new(MaxMutantInputToStateQueueLength, MaxInputToStateQueueComparisons);

    // The duration of input-to-state on the mutants, the second replacements and the chained ones (Stopwatch ticks)
    private long _mutantInputToStateCost;

    // Experiment switch of the benchmark (bench/README.md): input-to-state only on the new corpus entries
    private static readonly bool MutantInputToState = Environment.GetEnvironmentVariable("MEZIANTOU_FUZZ_MUTANT_I2S") != "off";
    private readonly Dictionary<ulong, int> _inputToStateComparisonUses = [];
    private string? _stage;
    private readonly IConstraintSolver? _solver;
    private readonly string? _solverWarning;
    private readonly BranchSolver? _branchSolver;
    private PendingSolve? _pendingSolve;
    private long _nextSolverCheck;
    private ConcolicExplorer? _concolicExplorer;

    // AutoConcolic: what is needed to start concolic execution when the coverage stalls
    private (string TargetPath, AgentProcessOptions AgentOptions)? _autoConcolic;
    private AgentProcessOptions? _concolicAgentOptions;
    private AgentProcess? _concolicAgent;
    private readonly Queue<CorpusEntry> _concolicQueue = new();

    // The inputs to trace again once the queue is empty, for the outcomes that only looked covered (see ConcolicExplorer.GetTargets)
    private readonly Queue<(CorpusEntry Entry, List<(int Site, int Outcome, int Occurrence)> Outcomes)> _concolicSkippedQueue = new();
    private PendingConcolic? _pendingConcolic;

    // AutoConcolic: when concolic execution started, and the time the fuzzing loop spent on it (Stopwatch ticks)
    private long? _concolicStartClock;
    private long _concolicCost;
    private readonly string? _concolicWarning;
    private InstrumentedTarget? _instrumentedTarget;
    private InstrumentedTarget? _concolicTarget;
    private readonly Dictionary<int, BranchBlocks> _concolicBranches = []; // By site (see BranchOutcomeMap)
    private readonly HashSet<string> _knownCorpusFiles = new(StringComparer.Ordinal);
    private TimeSpan _lastCorpusSync;
    private long _stageNewInputs;
    private RunningSeed? _runningSeed;

    private Fuzzer(FuzzerOptions options)
    {
        _options = options;
        _log = options.Log ?? (_ => { });
        _seed = options.Seed ?? Random.Shared.Next();
        _random = new Random(_seed);

        var targetPath = Path.GetFullPath(options.TargetAssemblyPath);
        if (!File.Exists(targetPath))
            throw new FileNotFoundException("The target assembly does not exist", targetPath);

        if (options.UseSolver && (options.UseCmpLog || options.Concolic))
        {
            _solver = ConstraintSolvers.Create(options.Solver, out _solverWarning, options.Deterministic);
            if (options.UseCmpLog)
            {
                _branchSolver = new BranchSolver();
            }
        }

        // The targets are listed to report a wrong target name before instrumenting, and to name the default output after
        // the target (Type.Method) from any name
        var target = options.Instrument || options.OutputDirectory is null ? FuzzTargetLister.Resolve(targetPath, options.TargetName, options.AgentPath) : null;
        _outputDirectory = Path.GetFullPath(options.OutputDirectory ?? FuzzProjectLayout.GetWorkingDirectory(options.ProjectDirectory ?? "", FuzzProjectLayout.GetTargetFolderName(target!.FullName)));
        _corpusDirectory = Path.GetFullPath(options.CorpusDirectory ?? Path.Combine(_outputDirectory, "corpus"));
        _crashDirectory = Path.GetFullPath(options.CrashDirectory ?? Path.Combine(_outputDirectory, "crashes"));
        _statsPath = Path.Combine(_outputDirectory, options.WorkerIndex == 0 ? "fuzzer-stats.json" : string.Create(CultureInfo.InvariantCulture, $"fuzzer-stats-{options.WorkerIndex}.json"));
        _statePath = Path.Combine(_outputDirectory, FuzzerState.FileName);
        Directory.CreateDirectory(_outputDirectory);
        if (options.OutputDirectory is null)
        {
            FuzzProjectLayout.IgnoreWorkingDirectory(Path.GetDirectoryName(_outputDirectory)!);
        }

        var originalTargetPath = targetPath;
        if (options.Instrument)
        {
            targetPath = InstrumentTarget(targetPath);
        }

        _maxBatchSize = options.InProcess ? 1 : Math.Clamp(options.BatchSize ?? DefaultMaxBatchSize, 1, MaxBatchSize);
        var maxInputLength = Math.Max(options.MaxLength ?? 0, 1024 * 1024);
        var agentOptions = new AgentProcessOptions
        {
            TargetAssemblyPath = targetPath,
            TargetName = options.TargetName,
            AgentPath = options.AgentPath,
            WorkDirectory = Path.Combine(_outputDirectory, options.WorkerIndex == 0 ? ".work" : string.Create(CultureInfo.InvariantCulture, $".work-{options.WorkerIndex}")),
            MaxInputLength = maxInputLength,
            // Each input of a batch takes its length plus 4 bytes: the largest input always fits
            BatchCapacity = _maxBatchSize > 1 ? maxInputLength + ((_maxBatchSize + 1) * sizeof(int)) : 0,
            Timeout = options.Timeout,
            MemoryLimitMB = options.MemoryLimitMB,
            MallocLimitMB = options.MallocLimitMB,
            StackSizeKB = options.StackSizeKB,
            SpinWaitMicroseconds = options.SpinWaitMicroseconds ?? AgentProcessOptions.GetDefaultSpinWaitMicroseconds(Math.Max(1, options.Jobs) * (options.Concolic ? 2 : 1)),
            ValueProfile = options.ValueProfile,
            Log = options.Log,
        };

        foreach (var (key, value) in options.EnvironmentVariables)
        {
            agentOptions.EnvironmentVariables[key] = value;
        }

        if (options.Concolic)
        {
            if (_solver is null)
            {
                _concolicWarning = "concolic execution is disabled: it requires the solver";
            }
            else if (!options.Instrument)
            {
                _concolicWarning = "concolic execution is disabled: it requires the fuzzer to instrument the target";
            }
            else
            {
                _concolicAgentOptions = CreateConcolicAgentOptions(originalTargetPath, agentOptions);
                _concolicExplorer = CreateConcolicExplorer();
            }
        }
        else if (options.AutoConcolic && _solver is not null && options.Instrument && options.WorkerIndex == 0)
        {
            _autoConcolic = (originalTargetPath, agentOptions);
        }

        if (options.InProcess)
        {
            if (options.Jobs > 1)
                throw new ArgumentException("In-process fuzzing doesn't support parallel workers: the coverage hooks are global to the process.", nameof(options));

            var inProcess = InProcessExecutor.Start(agentOptions);
            inProcess.FatalCrash = OnFatalCrash;
            _agent = inProcess;
        }
        else
        {
            _batchAgent = AgentProcess.Start(agentOptions);
            _agent = _batchAgent;
            if (agentOptions.BatchCapacity == 0 || _agent.TargetInfo.CustomMutator is not null)
            {
                // The custom mutations run one at a time
                _batchAgent = null;
            }
        }

        try
        {
            // The warnings of the agent (_agent.Warnings) are already logged by the agent
            var targetMaxLength = _agent.TargetInfo.MaxLength > 0 ? _agent.TargetInfo.MaxLength : FuzzerOptions.DefaultMaxLength;
            _maxLength = Math.Clamp(options.MaxLength ?? targetMaxLength, 1, _agent.Memory.InputCapacity);
            _buffer = new byte[_maxLength];

            _corpus = new Corpus(_corpusDirectory, writeInBackground: true);
            _crashes = new CrashStore(_crashDirectory);
            _feedback = new CoverageFeedback(_agent.Memory.Coverage.Length, _agent.Memory.EdgeMapSize);

            var context = new MutationContext(_random) { Corpus = _corpus };
            foreach (var file in options.DictionaryFiles)
            {
                foreach (var word in WordDictionary.Parse(File.ReadAllText(file)))
                {
                    context.ManualDictionary.Add(word);
                }
            }

            foreach (var word in _agent.TargetInfo.Dictionary)
            {
                context.ManualDictionary.Add(word);
            }

            if (_instrumentedTarget is not null && _options.UseLiteralDictionary)
            {
                LoadLiterals(context.LiteralDictionary, _instrumentedTarget);
            }

            _dispatcher = new MutationDispatcher(context, Mutators.ForFuzzing) { Adaptive = Environment.GetEnvironmentVariable("MEZIANTOU_FUZZ_MUTATORS") != "uniform" };
        }
        catch
        {
            _agent.Dispose();
            throw;
        }
    }

    public FuzzTargetInfo TargetInfo => _agent.TargetInfo;

    public Corpus Corpus => _corpus;

    public CoverageFeedback Coverage => _feedback;

    public CrashStore Crashes => _crashes;

    public long Executions => _executions;

    /// <summary>Runs a fuzzing session until a stop condition is reached.</summary>
    public static FuzzerResult Run(FuzzerOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.InProcess && options.Jobs > 1)
            throw new ArgumentException("In-process fuzzing doesn't support parallel workers: the coverage hooks are global to the process.", nameof(options));

        if (options.Deterministic && options.Jobs != 1)
            throw new ArgumentException("A deterministic run doesn't support parallel workers: they share the corpus as they go.", nameof(options));

        if (options.Jobs > 1)
            return ParallelFuzzer.Run(options, cancellationToken);

        using var fuzzer = Create(options);
        return fuzzer.Run(cancellationToken);
    }

    /// <summary>Instruments the target and starts the agent.</summary>
    public static Fuzzer Create(FuzzerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new Fuzzer(options);
    }

    public FuzzerResult Run(CancellationToken cancellationToken = default)
    {
        if (_agent is not InProcessExecutor inProcess)
            return RunCore(cancellationToken);

        // The target runs on the thread of the loop: give it the stack size of the target, like the agent does
        FuzzerResult? result = null;
        ExceptionDispatchInfo? exception = null;
        var thread = TargetThread.Create(() =>
        {
            try
            {
                result = RunCore(cancellationToken);
            }
            catch (Exception ex)
            {
                exception = ExceptionDispatchInfo.Capture(ex);
            }
        }, inProcess.StackSizeKB);

        thread.Start();
        thread.Join();
        exception?.Throw();
        return result!;
    }

    private FuzzerResult RunCore(CancellationToken cancellationToken)
    {
        _cancellationToken = cancellationToken;
        _stopwatch.Start();
        _runStartClock = GetClock();
        _stats.StartTime = DateTimeOffset.UtcNow;
        _stats.Seed = _seed;
        _stats.Target = _agent.TargetInfo.FullName;
        _log(string.Create(CultureInfo.InvariantCulture, $"INFO: Target: {_agent.TargetInfo.FullName} (runtime {_agent.TargetInfo.RuntimeVersion})"));
        _log(string.Create(CultureInfo.InvariantCulture, $"INFO: Seed: {_seed}"));
        _log(string.Create(CultureInfo.InvariantCulture, $"INFO: Max length: {_maxLength}, timeout: {_agent.Timeout.TotalMilliseconds}ms, memory limit: {_agent.MemoryLimitMB}MB ({_agent.MemoryLimitDescription}), malloc limit: {_agent.MallocLimitMB}MB, stack: {_agent.StackSizeKB}KB"));
        _log("INFO: Corpus: " + _corpusDirectory);
        if (_solverWarning is not null)
        {
            _log("INFO: " + _solverWarning);
        }

        _log("INFO: Solver: " + (_solver?.Name ?? "disabled"));
        _log(_agent is InProcessExecutor ? "INFO: Execution: in process" : _batchAgent is null ? "INFO: Execution: agent process" : string.Create(CultureInfo.InvariantCulture, $"INFO: Execution: agent process, batches of up to {_maxBatchSize} inputs"));
        if (TargetInfo.CustomMutator is not null)
        {
            _log(string.Create(CultureInfo.InvariantCulture, $"INFO: Custom mutator: {TargetInfo.CustomMutator} ({TargetInfo.CustomMutatorProbability:P0} of the mutations{(TargetInfo.CustomCrossOver ? ", with cross-over" : "")})"));
        }
        if (_concolicWarning is not null)
        {
            _log("WARNING: " + _concolicWarning);
        }
        else if (_concolicExplorer is not null)
        {
            _log("INFO: Concolic execution: enabled");
        }

        if (_agent is InProcessExecutor { RecoveredInput: { } recovered })
        {
            _log("INFO: The previous in-process session ended during an execution: its input is saved as a crash. Run it out of process (repro, or fuzz without --in-process) to see the error.");
            HandleCrash(recovered, CrashAnalyzer.FromException(CrashKind.UnexpectedExit, exceptionType: null, "The process ended during this input (in-process session: stack overflow, FailFast, native crash, or the process was killed)", stackTrace: null));
        }

        // What the previous runs learned besides the corpus: the dictionaries before the seeds run, and the length once the
        // largest corpus input is known
        var state = FuzzerState.Load(_statePath, _agent.TargetInfo.FullName, out var stateDescription);
        _log("INFO: State: " + _statePath + " (" + stateDescription + ")");
        state?.Apply(_dispatcher.Context);

        LoadSeeds();
        _currentMaxLength = Math.Clamp(Math.Max(Math.Max(4, _corpus.MaxEntrySize), state?.CurrentMaxLength ?? 0), 1, _maxLength);
        PrintStatus("INITED");
        if (_feedback.EdgeCount == 0 && _crashes.TotalCount < _executions)
        {
            _log("WARNING: no coverage was recorded. Is the target assembly instrumented? Mutations are random.");
        }

        while (!ShouldStop())
        {
            FuzzOne();
            UpdateLengthControl();

            if (_executions - _lastRarityUpdate >= RarityUpdateInterval)
            {
                _lastRarityUpdate = _executions;
                _corpus.UpdateRarity(EdgeHits);
            }

            if (_options.Jobs > 1 && _stopwatch.Elapsed - _lastCorpusSync >= _options.CorpusSyncInterval)
            {
                SyncCorpus();
            }

            if (_stopwatch.Elapsed - _lastStatusTime >= _options.StatusInterval)
            {
                PrintStatus("pulse");
            }
        }

        PrintStatus("DONE");
        if (_branchSolver is not null)
        {
            LogSolverSummary();
            if (_options.Verbose && _dispatcher is not null)
            {
                var weights = _dispatcher.GetProbabilities().OrderByDescending(m => m.Probability).Select(m => string.Create(CultureInfo.InvariantCulture, $"{m.Name} {m.Probability:P0}"));
                _log("INFO: Mutators: " + string.Join(", ", weights));
            }
        }

        if (_concolicExplorer is not null)
        {
            _log(string.Create(CultureInfo.InvariantCulture, $"INFO: Concolic: {_stats.ConcolicTraces} trace(s), {_stats.ConcolicTargets} branch(es) targeted, {_stats.ConcolicSolved} solved, {_stats.ConcolicNewInputs} new input(s), {_concolicExplorer.CoveredOutcomeCount} covered outcome(s) skipped"));
        }

        var stopReason = _stopReason ?? FuzzerStopReason.Canceled;
        var knownCrashCount = _crashes.Crashes.Count(c => c.IsKnown);
        _log("INFO: Stopped: " + stopReason + ", " + _crashes.Crashes.Count.ToString(CultureInfo.InvariantCulture) + " unique crash(es)" + (knownCrashCount > 0 ? string.Create(CultureInfo.InvariantCulture, $" ({knownCrashCount} known, from Regressions/)") : ""));
        _corpus.Flush();
        WriteStats();

        // The workers of -j share the file: ParallelFuzzer saves their merged state
        if (_options.Jobs <= 1)
        {
            SaveState(GetState(), _statePath, _log);
        }

        return new FuzzerResult
        {
            StopReason = stopReason,
            Stats = _stats,
            Crashes = [.. _crashes.Crashes],
            OutputDirectory = _outputDirectory,
            CorpusDirectory = _corpusDirectory,
            CrashDirectory = _crashDirectory,
        };
    }

    public void Dispose()
    {
        _agent.Dispose();
        _concolicAgent?.Dispose();
        _instrumentedTarget?.Dispose();
        _concolicTarget?.Dispose();
    }

    private string InstrumentTarget(string targetPath)
    {
        _instrumentedTarget = TargetInstrumentation.Instrument(targetPath, GetInstrumentationCacheDirectory(), _options.Instrumentation, _options.Verbose, _log, _options.AgentPath, _options.InProcess);
        return _instrumentedTarget.TargetPath;
    }

    /// <summary>The instrumented assemblies are shared by the targets of the project (see <see cref="FuzzerOptions.InstrumentationCacheDirectory"/>).</summary>
    private string GetInstrumentationCacheDirectory()
    {
        var directory = _options.InstrumentationCacheDirectory is { } value ? Path.GetFullPath(value)
            : _options.OutputDirectory is not null && _options.ProjectDirectory is null ? Path.Combine(_outputDirectory, InstrumentationCache.FolderName)
            : InstrumentationCache.GetProjectDirectory(_options.ProjectDirectory ?? "");
        if (_options.WorkerIndex == 0)
        {
            InstrumentationCache.DeleteLegacyDirectories(_outputDirectory);
        }

        return directory;
    }

    /// <summary>
    /// Runs the work of the solver on a dedicated thread. On the thread pool, it may not start for a long time when the
    /// threads of the pool are blocked, e.g. by parallel fuzzers or tests waiting for their agent.
    /// </summary>
    private static Task<T> RunInBackground<T>(Func<T> function) => Task.Factory.StartNew(function, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    /// <summary>
    /// Reads a seed file. Returns <see langword="null"/> if it can't be read. A file of the corpus may be being written by
    /// another worker: it is forgotten, so SYNC loads it later.
    /// </summary>
    private byte[]? TryReadSeed(SeedFile seed)
    {
        try
        {
            return File.ReadAllBytes(seed.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SkipSeed(seed, ex);
            return null;
        }
    }

    /// <summary>Returns the length of a seed file, or <see langword="null"/> if it can't be read (see <see cref="TryReadSeed"/>).</summary>
    private long? TryGetSeedLength(SeedFile seed)
    {
        try
        {
            return new FileInfo(seed.Path).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SkipSeed(seed, ex);
            return null;
        }
    }

    private void SkipSeed(SeedFile seed, Exception exception)
    {
        if (seed.IsCorpus)
        {
            _knownCorpusFiles.Remove(Path.GetFileName(seed.Path));
        }
        else
        {
            _log("WARNING: Can't read the seed '" + seed.Path + "': " + exception.Message);
        }
    }

    private void LoadSeeds()
    {
        // Only the first worker reports the seed directories: they are the same for all the workers
        var report = _options.WorkerIndex == 0;
        var files = new List<SeedFile>();
        var projectDirectory = Path.GetFullPath(_options.ProjectDirectory ?? Environment.CurrentDirectory);
        AddFiles(_corpusDirectory, isCorpus: true, "working corpus");
        foreach (var directory in _options.SeedDirectories)
        {
            AddFiles(directory, isCorpus: false, "--seeds");
        }

        // The committed inputs of the project: seeds and regressions (a regression that crashes again doesn't stop the
        // run: it is a known crash, see HandleCrash)
        var folderName = FuzzProjectLayout.GetTargetFolderName(TargetInfo.FullName);
        AddProjectFiles(FuzzProjectLayout.GetCorpusDirectory(projectDirectory, folderName), isRegression: false);
        AddProjectFiles(FuzzProjectLayout.GetRegressionsDirectory(projectDirectory, folderName), isRegression: true);
        if (report)
        {
            if (TargetInfo.Seeds.Length > 0)
            {
                _log(string.Create(CultureInfo.InvariantCulture, $"INFO: Seeds: seeds of the target ([FuzzSeed], [FuzzSeedSource] or FuzzTargetDefinition.Seeds, {TargetInfo.Seeds.Length} input(s))"));
            }

            CheckProjectLayout(projectDirectory, folderName);
        }

        // The regressions first: their crashes are known (see HandleCrash), so another seed (e.g. an input of the working
        // corpus) with the same crash is a duplicate of the known crash, not a new one. Then the smallest first, so the
        // smallest inputs own the features. The files are read one at a time: the seed directories may be large.
        var seeds = files
            .DistinctBy(file => file.Path, StringComparer.Ordinal)
            .Select(file => (Name: Path.GetFileName(file.Path), Length: TryGetSeedLength(file) ?? -1, File: (SeedFile?)file, Data: (byte[]?)null))
            .Where(seed => seed.Length >= 0)
            .Concat(TargetInfo.Seeds.Select((data, index) => (Name: TargetInfo.SeedNames[index], Length: (long)data.Length, File: (SeedFile?)null, Data: (byte[]?)data)))
            .OrderBy(seed => seed.File is { IsRegression: true } ? 0 : 1)
            .ThenBy(seed => seed.Length)
            .ThenBy(seed => seed.Name, StringComparer.Ordinal)
            .ToList();

        _log(string.Create(CultureInfo.InvariantCulture, $"INFO: Loading {seeds.Count} seed input(s)"));
        foreach (var seed in seeds)
        {
            if (ShouldStop())
                break;

            var data = seed.Data ?? TryReadSeed(seed.File!);
            if (data is null)
                continue;

            if (data.Length > _maxLength)
            {
                data = data[.._maxLength];
            }

            _runningSeed = new RunningSeed(seed.File is null ? seed.Name : FuzzProjectLayout.GetDisplayPath(projectDirectory, seed.File.Path), data, seed.File is { IsRegression: true } ? seed.File.Path : null);
            RunAndProcess(data, parent: null, isSeed: true);
        }

        _runningSeed = null;
        if (_corpus.Count == 0 && !ShouldStop())
        {
            // Start from the empty input, even if it hits nothing interesting
            var outcome = RunAndProcess([], parent: null, isSeed: true);
            if (_corpus.Count == 0)
            {
                var features = outcome is null ? [] : _feedback.GetFeatures(_agent.Memory.Coverage);
                _corpus.Add([], features, TimeSpan.Zero);
                _agent.PublishFeatures(CollectionsMarshal.AsSpan(features), 0);
            }
        }

        void AddFiles(string directory, bool isCorpus, string description)
        {
            if (!Directory.Exists(directory))
            {
                ReportDirectory(directory, description, count: -1);
                return;
            }

            var count = 0;
            foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            {
                var name = Path.GetFileName(file);
                if (name.StartsWith('.'))
                    continue;

                if (isCorpus)
                {
                    _knownCorpusFiles.Add(name);
                }

                files.Add(new SeedFile(file, isCorpus));
                count++;
            }

            ReportDirectory(directory, description, count);
        }

        void AddProjectFiles(string directory, bool isRegression)
        {
            var count = files.Count;
            files.AddRange(FuzzProjectLayout.EnumerateInputFiles(directory).Select(path => new SeedFile(path, IsCorpus: false, isRegression)));
            ReportDirectory(directory, description: null, Directory.Exists(directory) ? files.Count - count : -1);
        }

        void ReportDirectory(string directory, string? description, int count)
        {
            if (!report)
                return;

            var details = count < 0 ? "not found" : count.ToString(CultureInfo.InvariantCulture) + " input(s)";
            if (description is not null)
            {
                details = description + ", " + details;
            }

            _log("INFO: Seeds: " + FuzzProjectLayout.GetDisplayPath(projectDirectory, directory) + " (" + details + ")");
        }
    }

    /// <summary>
    /// Warns about the folders of the project that are ignored (<c>Corpus/</c> or <c>Regressions/</c> subfolders that
    /// match no target, likely a naming mistake), and about the targets sharing their folders with this one.
    /// The targets are listed by an agent process: only when the folders of the project are used.
    /// </summary>
    private void CheckProjectLayout(string projectDirectory, string folderName)
    {
        if (_options.OutputDirectory is not null &&
            !Directory.Exists(Path.Combine(projectDirectory, FuzzProjectLayout.CorpusFolderName)) &&
            !Directory.Exists(Path.Combine(projectDirectory, FuzzProjectLayout.RegressionsFolderName)))
        {
            return;
        }

        IReadOnlyList<FuzzTargetInfo> targets;
        try
        {
            targets = FuzzTargetLister.List(_options.TargetAssemblyPath, _options.AgentPath);
        }
        catch (Exception ex) when (ex is FuzzTargetException or IOException or UnauthorizedAccessException)
        {
            return;
        }

        foreach (var warning in FuzzProjectLayout.GetLayoutWarnings(projectDirectory, targets, folderName))
        {
            _log("WARNING: " + warning);
        }
    }

    /// <summary>
    /// A seed input file. <paramref name="IsCorpus"/>: the file is in the corpus directory, shared with the other workers.
    /// <paramref name="IsRegression"/>: the file is in the <c>Regressions/</c> folder of the project, a known crash.
    /// </summary>
    private sealed record SeedFile(string Path, bool IsCorpus, bool IsRegression = false);

    /// <summary>The seed being run, to name it when it crashes.</summary>
    private sealed record RunningSeed(string Name, byte[] Data, string? RegressionPath);

    private void FuzzOne()
    {
        if (_stats.InputToStateExecutions <= _executions * InputToStateBudget && _inputToStateQueue.TryDequeue(out var queued))
        {
            RunInputToState(queued.Item, queued.Comparisons);
            return;
        }

        if ((_chainedInputToStateQueue.Count > 0 || _mutantInputToStateQueue.Count > 0) && _stats.InputToStateExecutions <= _executions * InputToStateBudget && HasMutantInputToStateBudget())
        {
            var (pending, comparisons) = _chainedInputToStateQueue.TryDequeue(out var chained) ? chained : _mutantInputToStateQueue.TryDequeue(out var mutant) ? mutant : default;
            var start = GetClock();
            RunInputToState(pending.Parent, pending.Data, readLog: null, comparisons, MaxMutantInputToStateCandidates, pending.Depth);
            _mutantInputToStateCost += GetClock() - start;
            return;
        }

        if (_inputToStateQueue.Count == 0 && (_spliceQueue.Count > 0 || (_spliceRetries.Count > 0 && _executions >= _nextSpliceRetryCheck)) && HasSpliceBudget() && RunNextSplice())
            return;

        if (_autoConcolic is not null && GetAutoConcolicStartReason() is { } reason)
        {
            StartAutoConcolic(reason);
        }

        if (_concolicExplorer is not null && RunConcolic())
            return;

        if (_branchSolver is not null && RunSolver())
            return;

        if (_batchAgent is not null && FuzzBatch(_batchAgent))
            return;

        var parent = _corpus.Choose(_random);
        var size = Math.Min(parent.Data.Length, _maxLength);
        parent.Data.AsSpan(0, size).CopyTo(_buffer);
        _dispatcher.StartSequence(parent.ReadLog);

        var maxSize = Math.Max(_currentMaxLength, size);
        var customMutatorProbability = TargetInfo.CustomMutator is null ? 0 : TargetInfo.CustomMutatorProbability;
        for (var depth = 0; depth < _options.MutationDepth; depth++)
        {
            bool? outcome;
            if (customMutatorProbability > 0 && _random.NextDouble() < customMutatorProbability)
            {
                outcome = RunCustomMutation(ref size, maxSize, parent);
            }
            else
            {
                size = _dispatcher.Mutate(_buffer, size, maxSize);
                outcome = RunAndProcess(_buffer.AsSpan(0, size), parent, isSeed: false);
            }

            if (outcome is null || ShouldStop())
                break;

            // Stop stacking mutations once the input is interesting
            if (outcome.Value)
                break;
        }
    }

    /// <summary>
    /// Runs an input and updates the corpus. Returns <see langword="null"/> for a crash, <see langword="true"/>
    /// if the input was added to the corpus.
    /// </summary>
    private bool? RunAndProcess(ReadOnlySpan<byte> data, CorpusEntry? parent, bool isSeed, List<CmpLogEntry>? comparisons = null)
    {
        // Sample the comparisons of some executions to fill the cmp dictionary
        var sampleCmpLog = _options.UseCmpLog && !isSeed && _executions % CmpLogSampleInterval == 0;
        var start = _batchAgent is null ? 0 : Stopwatch.GetTimestamp();
        var result = _agent.Run(data, sampleCmpLog || comparisons is not null ? RunFlags.CmpLog : RunFlags.None);
        if (_batchAgent is not null && !result.IsCrash)
        {
            UpdateAverageExecutionTime(Stopwatch.GetTimestamp() - start, executions: 1);
        }

        return ProcessResult(data, result, parent, isSeed, comparisons, sampleCmpLog);
    }

    /// <summary>
    /// Mutates <c>_buffer[..size]</c> with the custom mutator of the target and runs the result, in the agent (the
    /// mutator is code of the target). <paramref name="size"/> is the size of the mutated input. Same result as
    /// <see cref="RunAndProcess"/>.
    /// </summary>
    /// <exception cref="FuzzerException">The custom mutator failed.</exception>
    private bool? RunCustomMutation(ref int size, int maxSize, CorpusEntry parent)
    {
        // Like libFuzzer, the cross-over of the mutator is used for some of the mutations
        var crossOver = TargetInfo.CustomCrossOver && _corpus.Count >= 2 && _random.Next(4) == 0;
        var other = crossOver ? _corpus.Entries[_random.Next(_corpus.Count)].Data : [];
        var sampleCmpLog = _options.UseCmpLog && _executions % CmpLogSampleInterval == 0;
        var result = _agent.RunMutated(_buffer.AsSpan(0, size), maxSize, _random.Next(), other, crossOver, sampleCmpLog ? RunFlags.CmpLog : RunFlags.None);
        if (result.Status == ExecutionStatus.MutatorError)
            throw new FuzzerException("The custom mutator '" + TargetInfo.CustomMutator + "' failed: " + result.MutatorError);

        var mutated = _agent.Memory.Input;
        _dispatcher.Record(crossOver ? "CustomCrossOver" : "Custom", sizeChanged: mutated.Length != size);
        mutated.CopyTo(_buffer);
        size = mutated.Length;
        return ProcessResult(_buffer.AsSpan(0, size), result, parent, isSeed: false, comparisons: null, sampleCmpLog);
    }

    /// <summary>
    /// Runs a batch of mutated inputs in one round trip (see <see cref="AgentProcess.RunBatch"/>): mutation chains, like
    /// <see cref="FuzzOne"/> builds. The agent stops at the first input that crashes or may be interesting, which is
    /// processed like any other execution. Returns <see langword="false"/> when a batch is not worth it (slow target).
    /// </summary>
    private bool FuzzBatch(AgentProcess agent)
    {
        var batchSize = GetBatchSize();
        if (batchSize <= 1)
            return false;

        var memory = agent.Memory;
        memory.ClearBatch();
        _batchItems.Clear();
        var full = false;
        while (!full && _batchItems.Count < batchSize)
        {
            var parent = _corpus.Choose(_random);
            var size = Math.Min(parent.Data.Length, _maxLength);
            parent.Data.AsSpan(0, size).CopyTo(_buffer);
            _dispatcher.StartSequence(parent.ReadLog);
            var maxSize = Math.Max(_currentMaxLength, size);
            var chainStart = _batchItems.Count;
            for (var depth = 0; depth < _options.MutationDepth && _batchItems.Count < batchSize; depth++)
            {
                size = _dispatcher.Mutate(_buffer, size, maxSize);
                if (!memory.TryAddBatchInput(_buffer.AsSpan(0, size)))
                {
                    full = true;
                    break;
                }

                // Not depth + 1: a mutation that applies to nothing (an input of the maximum length) isn't in the sequence
                _batchItems.Add(new BatchItem(parent, Sequence: [], _dispatcher.Sequence.Count, _dispatcher.Context.LastDictionaryWord));
            }

            // The sequence of the input at each depth is a prefix of the sequence of the chain
            var sequence = _dispatcher.Sequence.ToArray();
            for (var i = chainStart; i < _batchItems.Count; i++)
            {
                _batchItems[i] = _batchItems[i] with { Sequence = sequence };
            }
        }

        if (_batchItems.Count == 0)
            return false;

        var batch = ExecuteBatch(agent, _batchItems.Count, _batchItems[0].Parent);
        if (!batch.NeedsProcessing)
            return true;

        var item = _batchItems[batch.Index];
        _dispatcher.RestoreSequence(item.Sequence.AsSpan(0, item.SequenceLength));
        _dispatcher.Context.LastDictionaryWord = item.DictionaryWord;
        ProcessResult(memory.GetBatchInput(batch.Index), batch.Result, item.Parent, isSeed: false, comparisons: null, sampleCmpLog: false);
        return true;
    }

    /// <summary>
    /// The number of inputs of a batch: as many as run in <see cref="BatchTargetTicks"/>, at most the executions left.
    /// 1 when a batch is not worth it (slow target, or the execution time is not known yet). Always the maximum with
    /// <see cref="FuzzerOptions.Deterministic"/>: the inputs of a batch are generated before it runs.
    /// </summary>
    private int GetBatchSize()
    {
        var batchSize = _options.Deterministic ? _maxBatchSize : (int)Math.Clamp(_averageExecutionTicks > 0 ? BatchTargetTicks / _averageExecutionTicks : 1, 1, _maxBatchSize);
        if (_options.MaxExecutions is { } maxExecutions)
        {
            batchSize = (int)Math.Clamp(maxExecutions - _executions, 1, batchSize);
        }

        return batchSize;
    }

    /// <summary>
    /// Runs the <paramref name="count"/> inputs of the batch region, samples their comparisons like
    /// <see cref="RunAndProcess"/> and counts the executions. The input at the returned index still has to be processed
    /// (<see cref="ProcessResult"/>, which counts it) when <see cref="BatchResult.NeedsProcessing"/> is set.
    /// </summary>
    private BatchResult ExecuteBatch(AgentProcess agent, int count, CorpusEntry? firstInputParent = null)
    {
        // Sample the comparisons once per CmpLogSampleInterval executions (on the first input)
        var sampleCmpLog = _options.UseCmpLog && _executions / CmpLogSampleInterval != (_executions + count) / CmpLogSampleInterval;
        var start = Stopwatch.GetTimestamp();
        var batch = agent.RunBatch(sampleCmpLog ? RunFlags.CmpLog : RunFlags.None);
        if (!batch.Result.IsCrash)
        {
            UpdateAverageExecutionTime(Stopwatch.GetTimestamp() - start, batch.Index + 1);
        }

        if (sampleCmpLog && !(batch.Index == 0 && batch.Result.IsCrash))
        {
            var log = ReadCmpLog();
            _branchSolver?.Observe(log, entry: null);
            CmpDictionaryBuilder.Add(_dispatcher.Context.CmpDictionary, log);

            // The comparisons are those of the first input: when it found nothing, it is a mutant for input-to-state
            if (batch.Index > 0 || !batch.NeedsProcessing)
            {
                EnqueueMutantInputToState(firstInputParent, agent.Memory.GetBatchInput(0), log);
            }
        }

        // The inputs before the index ran without finding anything
        _executions += batch.Index;
        if (!batch.NeedsProcessing)
        {
            _executions++;
        }

        return batch;
    }

    private void UpdateAverageExecutionTime(long ticks, int executions)
    {
        var value = (double)ticks / executions;
        _averageExecutionTicks = _averageExecutionTicks == 0 ? value : (_averageExecutionTicks * 0.9) + (value * 0.1);
    }

    /// <summary>An input of a batch: where it comes from, to process it like an input of <see cref="FuzzOne"/>.</summary>
    private readonly record struct BatchItem(CorpusEntry Parent, string[] Sequence, int SequenceLength, byte[]? DictionaryWord);

    /// <summary>A crash the in-process executor can't recover from (timeout, unhandled exception): the process ends after it.</summary>
    private void OnFatalCrash(ReadOnlyMemory<byte> input, CrashInfo crash)
    {
        HandleCrash(input.Span, crash);
        _corpus.Flush();
        WriteStats();
    }

    private bool? ProcessResult(ReadOnlySpan<byte> data, ExecutionResult result, CorpusEntry? parent, bool isSeed, List<CmpLogEntry>? comparisons, bool sampleCmpLog)
    {
        _executions++;
        if (result.IsCrash)
        {
            HandleCrash(data, result.Crash!);
            return null;
        }

        List<CmpLogEntry>? sampledLog = null;
        if (sampleCmpLog || comparisons is not null)
        {
            var log = ReadCmpLog();
            sampledLog = sampleCmpLog ? log : null;
            comparisons?.AddRange(log);
            _branchSolver?.Observe(log, entry: null);
            if (sampleCmpLog)
            {
                CmpDictionaryBuilder.Add(_dispatcher.Context.CmpDictionary, log);
            }
        }

        var features = _agent.TakeCoverageFeatures(_feedback);
        CountEdgeHits(features);
        var isNew = _feedback.HasNewFeatures(features);
        if ((!isNew && !_corpus.IsSmallerThanOwner(features, data.Length)) || (!isNew && _corpus.Contains(data)))
        {
            EnqueueMutantInputToState(parent, data, sampledLog);
            return false;
        }

        var edgeFeatureCount = _feedback.FeatureCount;
        var newFeatureCount = _feedback.Add(features);
        _agent.PublishFeatures(CollectionsMarshal.AsSpan(features), data.Length);
        var entry = _corpus.Add(data.ToArray(), features, _options.Deterministic ? TimeSpan.Zero : result.Duration);
        Corpus.UpdateRarity(entry, EdgeHits);
        _knownCorpusFiles.Add(entry.Id);
        if (isNew)
        {
            // Only the edges are new coverage for the length control and the stall detection: the value profile finds
            // extra features for a long time without reaching new code
            if (_feedback.FeatureCount > edgeFeatureCount)
            {
                _lastNewCoverageExecution = _executions;
                _lastNewCoverageTime = _stopwatch.Elapsed;
            }

            if (parent is not null)
            {
                parent.NewInputsFound++;
                _corpus.InvalidateWeights();
            }

            if (!isSeed && _stage is null)
            {
                _dispatcher.RecordSuccess();
                var word = _dispatcher.Context.LastDictionaryWord;
                if (word is not null)
                {
                    _dispatcher.Context.PersistentAutoDictionary.Add(word);
                }
            }
        }

        if (_stage == InputToStateStage)
        {
            _stageNewInputs++;
        }

        OnNewEntry(entry, isNew);
        if (!isSeed)
        {
            PrintStatus(isNew ? "NEW" : "REDUCE", newFeatureCount, data.Length);
        }

        return true;
    }

    /// <summary>
    /// Records the read log and the comparisons of a new corpus entry. An entry with new features (not a smaller input
    /// with the same features: <paramref name="isNew"/>) is queued for input-to-state.
    /// </summary>
    private void OnNewEntry(CorpusEntry entry, bool isNew)
    {
        // Record the structure of the input (used by the structure-aware mutators) and its comparisons
        var flags = RunFlags.TrackReads | (_options.UseCmpLog ? RunFlags.CmpLog : RunFlags.None);
        var result = _agent.Run(entry.Data, flags);
        _executions++;
        if (result.IsCrash)
        {
            // The input didn't crash the first time: a flaky crash, or a timeout because the tracking is slower
            HandleCrash(entry.Data, result.Crash!);
            return;
        }

        var reads = _agent.Memory.ReadLog;
        entry.ReadLog = reads.IsEmpty ? null : reads.ToArray();
        if (_concolicExplorer is not null)
        {
            _concolicQueue.Enqueue(entry);
        }
        if (_options.UseCmpLog)
        {
            var comparisons = ReadCmpLog();
            entry.CmpLogCollected = true;
            _branchSolver?.Observe(comparisons, entry);
            if (comparisons.Count > 0)
            {
                CmpDictionaryBuilder.Add(_dispatcher.Context.CmpDictionary, comparisons);
                if (isNew)
                {
                    EnqueueInputToState(entry, comparisons);
                }
            }
        }
    }

    /// <summary>Queues the comparisons of an entry for input-to-state, except the ones already used for other entries.</summary>
    private void EnqueueInputToState(CorpusEntry entry, List<CmpLogEntry> comparisons)
    {
        if (_inputToStateComparisonUses.Count >= MaxTrackedInputToStateComparisons)
        {
            _inputToStateComparisonUses.Clear();
        }

        // Not sized for all the comparisons: the list is kept until the entry runs, and most comparisons are not selected
        var selected = new List<CmpLogEntry>();
        var keys = new HashSet<ulong>();
        foreach (var comparison in comparisons)
        {
            var key = GetComparisonKey(comparison);
            if (!keys.Add(key))
                continue;

            ref var uses = ref CollectionsMarshal.GetValueRefOrAddDefault(_inputToStateComparisonUses, key, out _);
            if (uses >= MaxInputToStateComparisonUses)
                continue;

            uses++;
            selected.Add(comparison);
        }

        if (selected.Count == 0)
            return;

        _inputToStateQueue.Enqueue(entry, selected);
    }

    /// <summary>Queues a mutated input that found nothing, with its sampled comparisons, for input-to-state.</summary>
    private void EnqueueMutantInputToState(CorpusEntry? parent, ReadOnlySpan<byte> data, List<CmpLogEntry>? comparisons)
    {
        // Not for the inputs of input-to-state itself (their comparisons are those of the entry), nor without a parent
        if (parent is null || comparisons is null || comparisons.Count == 0 || _stage is not null || !MutantInputToState)
            return;

        QueueMutantInputToState(parent, data.ToArray(), comparisons, depth: 0);
    }

    private void QueueMutantInputToState(CorpusEntry parent, byte[] data, List<CmpLogEntry> comparisons, int depth)
    {
        var queue = depth > 0 ? _chainedInputToStateQueue : _mutantInputToStateQueue;
        queue.Enqueue((parent, data, depth), comparisons);
    }

    /// <summary>Identifies a comparison by its site and its operands (FNV-1a).</summary>
    private static ulong GetComparisonKey(CmpLogEntry comparison)
    {
        var hash = 14695981039346656037UL;
        Add((uint)comparison.Site);
        Add((uint)comparison.Kind);
        Add(comparison.IntegerSize);
        Add(comparison.Length1);
        Add(comparison.Length2);
        foreach (var value in comparison.GetOperand1())
        {
            Add(value);
        }

        foreach (var value in comparison.GetOperand2())
        {
            Add(value);
        }

        return hash;

        void Add(uint value)
        {
            hash ^= value;
            hash *= 1099511628211UL;
        }
    }

    private unsafe List<CmpLogEntry> ReadCmpLog() => CmpLogHeader.ReadEntries(_agent.Memory.CmpLog);

    /// <summary>Replaces the operands of comparisons that come from the input by the other operand.</summary>
    private void RunInputToState(CorpusEntry entry, List<CmpLogEntry> comparisons)
        => RunInputToState(entry, entry.Data, entry.ReadLog, comparisons, MaxInputToStateCandidates);

    /// <summary>
    /// Replaces the operands of comparisons that come from <paramref name="data"/> (the data of <paramref name="entry"/>, or
    /// a mutant of it) by the other operand.
    /// </summary>
    /// <param name="entry">The corpus entry the data comes from.</param>
    /// <param name="data">The input whose comparisons are <paramref name="comparisons"/>.</param>
    /// <param name="readLog">The reads of the input, when known.</param>
    /// <param name="comparisons">The comparisons of the execution of <paramref name="data"/>.</param>
    /// <param name="maxCandidates">The maximum number of candidates.</param>
    /// <param name="depth">0 for a corpus entry or a sampled mutant, the number of replacements before for a candidate of a second replacement.</param>
    private void RunInputToState(CorpusEntry entry, byte[] data, FuzzInputRead[]? readLog, List<CmpLogEntry> comparisons, int maxCandidates, int depth = 0)
    {
        var candidates = InputToState.GetCandidates(data, comparisons, readLog, _maxLength, maxCandidates);
        _stage = InputToStateStage;
        try
        {
            RunInputToStateCandidates(entry, candidates);

            if (maxCandidates == MaxInputToStateCandidates && SpliceInputToState)
            {
                QueueSpliceInputToState(entry, comparisons);
            }

            if (MutantInputToState)
            {
                if (maxCandidates == MaxInputToStateCandidates)
                {
                    QueueSecondOrderInputToState(entry, candidates, SecondOrderInputToStateCandidates, depth: 1);
                }
                else if (depth is > 0 and < MaxInputToStateDepth)
                {
                    QueueSecondOrderInputToState(entry, candidates, HigherOrderInputToStateCandidates, depth + 1);
                }
            }
        }
        finally
        {
            _stage = null;
        }
    }

    private void RunInputToStateCandidates(CorpusEntry entry, List<byte[]> candidates)
    {
        var next = 0;
        while (next < candidates.Count && !ShouldStop())
        {
            // Most candidates find nothing: run them in batches, like the random mutations
            if (_batchAgent is not null && TryRunInputToStateBatch(_batchAgent, entry, candidates, next) is var count and > 0)
            {
                next += count;
                continue;
            }

            _stats.InputToStateExecutions++;
            RunAndProcess(candidates[next++], entry, isSeed: false);
        }
    }

    /// <summary>
    /// Joins a new corpus entry with other entries, for its comparisons whose operands are not in the input (see
    /// <see cref="MaxSpliceComparisonsPerEntry"/>): input-to-state runs on the joined inputs where such a comparison has
    /// other operands, which may come from the input of the other entry. When the operand is still a default value (an
    /// empty string, 0) in a joined text, the other operand is inserted where a value may be (see
    /// <see cref="RunDefaultValueInsertions"/>): the other entry may have the key without a value.
    /// </summary>
    private void QueueSpliceInputToState(CorpusEntry entry, List<CmpLogEntry> comparisons)
    {
        // Text only: the settings of a file, the parts of a document. In binary inputs, most bytes are compared to 0 (a
        // default value) and concatenated inputs are rarely valid.
        var data = entry.Data;
        if (!TextStructure.IsText(data))
            return;

        // The comparisons with different operands that input-to-state can't use. The log has no order (a table of the
        // sites): a default value (an empty string, 0) first, as it is usually what a missing part of the input leaves, then
        // the strings (keys, keywords), then the other integers.
        var candidates = new List<(int Rank, int Site)>();
        var single = new List<CmpLogEntry>(1);
        foreach (var comparison in comparisons)
        {
            if (!HaveDifferentOperands(comparison) || comparison.Flags.HasFlag(CmpLogFlags.DictionaryOnly) || _spliceAttempts.GetValueOrDefault(comparison.Site) >= MaxSpliceAttemptsPerSite)
                continue;

            // A default value is usually not set by the input, even when input-to-state finds it there (an empty string is
            // found anywhere)
            var isDefault = GetDefaultOperand(comparison) > 0;
            if (!isDefault)
            {
                single.Clear();
                single.Add(comparison);
                if (InputToState.GetCandidates(data, single, entry.ReadLog, _maxLength, maxCandidates: 1).Count > 0)
                    continue;
            }

            var isString = comparison.IntegerSize == 0;
            candidates.Add(((isDefault ? 0 : 2) + (isString ? 0 : 1), comparison.Site));
        }

        var sites = candidates.OrderBy(c => c.Rank).Select(c => c.Site).Distinct().Take(MaxSpliceComparisonsPerEntry).ToList();
        if (sites.Count == 0)
            return;

        if (_spliceQueue.Count >= MaxSpliceQueueLength)
        {
            _spliceQueue.Dequeue();
        }

        // Only the comparisons of the sites are used: the list of the entry can have the whole comparison log
        _spliceQueue.Enqueue((entry, comparisons.FindAll(c => sites.Contains(c.Site)), sites));
    }

    private bool HasSpliceBudget()
        => _spliceCost <= GetBudget(_runStartClock, SpliceBudget, MinimumSpliceTime)
            && _stats.SpliceExecutions <= Math.Max(MinimumSpliceExecutions, _executions * SpliceBudget);

    /// <summary>Runs the next queued splice (see <see cref="QueueSpliceInputToState"/>), or a retry that is due.</summary>
    private bool RunNextSplice()
    {
        (CorpusEntry Entry, List<CmpLogEntry> Comparisons, List<int> Sites) next;
        if (_spliceQueue.Count > 0)
        {
            next = _spliceQueue.Dequeue();
        }
        else
        {
            _nextSpliceRetryCheck = _executions + 1_000;
            var due = _spliceRetries.FirstOrDefault(r => r.Value.NextExecution <= _executions);
            if (due.Value.Entry is null)
                return false;

            _spliceRetries.Remove(due.Key);
            next = (due.Value.Entry, due.Value.Comparisons, [due.Key]);
        }

        next.Sites.RemoveAll(site => _spliceAttempts.GetValueOrDefault(site) >= MaxSpliceAttemptsPerSite);
        if (next.Sites.Count == 0 || _corpus.Entries.Count < 2)
            return false;

        var start = GetClock();
        var executions = _executions;
        var inputToStateExecutions = _stats.InputToStateExecutions;
        _stage = InputToStateStage;
        try
        {
            RunSpliceInputToState(next.Entry, next.Comparisons, next.Sites);
        }
        finally
        {
            // The splices have their own budget: they don't delay input-to-state (the chained replacements)
            _stage = null;
            _spliceCost += GetClock() - start;
            _stats.SpliceExecutions += _executions - executions;
            _stats.InputToStateExecutions = inputToStateExecutions;
        }

        return true;
    }

    private void RunSpliceInputToState(CorpusEntry entry, List<CmpLogEntry> comparisons, List<int> sites)
    {
        var data = entry.Data;
        var entries = _corpus.Entries;
        var insertions = MaxInsertionsPerSplice;
        var original = new HashSet<ulong>();
        foreach (var comparison in comparisons)
        {
            if (sites.Contains(comparison.Site))
            {
                original.Add(GetComparisonKey(comparison));
            }
        }

        foreach (var site in sites)
        {
            _spliceAttempts[site] = _spliceAttempts.GetValueOrDefault(site) + 1;
        }

        // The default values in the entry itself
        var found = new HashSet<int>();
        if (TextStructure.IsText(data))
        {
            foreach (var site in sites)
            {
                var comparison = comparisons.Find(c => c.Site == site && GetDefaultOperand(c) > 0);
                if (comparison.Site == site && site != 0)
                {
                    var start = _executions;
                    RunDefaultValueInsertions(entry, data, comparison, ref insertions);
                    if (_lastNewCoverageExecution >= start && _executions > start)
                    {
                        found.Add(site);
                    }
                }
            }
        }

        // The joined texts where a default value persists: the value is inserted after the joins, in those with the most
        // comparisons that are true first (the other entry has the key of the value, in the right section...)
        var defaults = new List<(byte[] Joined, CmpLogEntry Comparison, int Matches)>();
        for (var i = 0; i < SpliceDonors && !ShouldStop() && found.Count < sites.Count; i++)
        {
            var donor = entries[_random.Next(entries.Count)].Data;
            if (ReferenceEquals(donor, data) || donor.Length == 0)
                continue;

            foreach (var joined in (ReadOnlySpan<byte[]>)[Join(data, donor), Join(donor, data)])
            {
                if (joined.Length > _maxLength)
                    continue;

                var joinedComparisons = new List<CmpLogEntry>();
                _stats.InputToStateExecutions++;
                if (RunAndProcess(joined, entry, isSeed: false, joinedComparisons) != false)
                    continue;

                var start = _executions;

                // The comparisons of the sites that have other operands in the joined input
                var changed = joinedComparisons.FindAll(c => sites.Contains(c.Site) && !found.Contains(c.Site) && HaveDifferentOperands(c) && !original.Contains(GetComparisonKey(c)));
                if (changed.Count > 0)
                {
                    RunInputToState(entry, joined, readLog: null, changed, MaxMutantInputToStateCandidates);
                    _stage = InputToStateStage; // Reset by RunInputToState
                }
                else if (TextStructure.IsText(joined))
                {
                    var comparison = joinedComparisons.Find(c => sites.Contains(c.Site) && !found.Contains(c.Site) && GetDefaultOperand(c) > 0);
                    if (comparison.Site != 0)
                    {
                        defaults.Add((joined, comparison, joinedComparisons.Count(c => c.Result != 0)));
                    }
                }

                if (_executions > start && _lastNewCoverageExecution >= start)
                {
                    foreach (var comparison in changed)
                    {
                        found.Add(comparison.Site);
                    }
                }
            }
        }

        foreach (var (joined, comparison, _) in defaults.OrderByDescending(d => d.Matches))
        {
            if (insertions <= 0 || ShouldStop())
                break;

            if (found.Contains(comparison.Site))
                continue;

            var start = _executions;
            RunDefaultValueInsertions(entry, joined, comparison, ref insertions);
            if (_executions > start && _lastNewCoverageExecution >= start)
            {
                found.Add(comparison.Site);
            }
        }

        // Try again later the comparisons that are not solved; the others are done
        foreach (var site in sites)
        {
            var attempts = _spliceAttempts[site];
            if (found.Contains(site))
            {
                _spliceAttempts[site] = MaxSpliceAttemptsPerSite;
                _spliceRetries.Remove(site);
            }
            else if (attempts < MaxSpliceAttemptsPerSite)
            {
                _spliceRetries[site] = (entry, comparisons.FindAll(c => c.Site == site), _executions + (SpliceRetryExecutions << (attempts - 1)));
            }
        }

        // Text: one line after the other
        static byte[] Join(byte[] first, byte[] second)
            => [.. first, .. (TextStructure.IsText(first) && first[^1] != '\n' ? "\n"u8 : []), .. second];
    }

    /// <summary>
    /// Inserts the value that a default operand of <paramref name="comparison"/> (an empty string, 0) is compared to where a
    /// value may be in the text <paramref name="data"/>.
    /// </summary>
    private void RunDefaultValueInsertions(CorpusEntry entry, byte[] data, CmpLogEntry comparison, ref int remaining)
    {
        var values = new List<byte[]>(3);
        var defaultOperand = GetDefaultOperand(comparison);
        if (comparison.IntegerSize == 0)
        {
            values.Add(defaultOperand == 1 ? comparison.GetOperand2() : comparison.GetOperand1());
        }
        else
        {
            // The decimal text of the value, and the values next to it for an ordering
            var value = defaultOperand == 1 ? comparison.Integer2 : comparison.Integer1;
            values.Add(Encoding.ASCII.GetBytes(value.ToString(CultureInfo.InvariantCulture)));
            if (comparison.Kind is >= CmpKind.LessThan and <= CmpKind.GreaterThanOrEqualUnsigned)
            {
                values.Add(Encoding.ASCII.GetBytes((value + 1).ToString(CultureInfo.InvariantCulture)));
                values.Add(Encoding.ASCII.GetBytes((value - 1).ToString(CultureInfo.InvariantCulture)));
            }
        }

        // Where a value starts or ends in text: after a punctuation character ("[", "=", ":"...), at the end of a line
        var positions = new List<int>();
        for (var i = 0; i < data.Length; i++)
        {
            if (data[i] == '\n')
            {
                positions.Add(i > 0 && data[i - 1] == '\r' ? i - 1 : i);
            }
            else if (data[i] is (>= (byte)'!' and <= (byte)'/') or (>= (byte)':' and <= (byte)'@') or (>= (byte)'[' and <= (byte)'`') or (>= (byte)'{' and <= (byte)'~'))
            {
                positions.Add(i + 1);
            }
        }

        positions.Add(data.Length);
        positions = [.. positions.Distinct()];
        while (positions.Count > MaxInsertionPositions)
        {
            positions.RemoveAt(_random.Next(positions.Count));
        }

        var candidates = new List<byte[]>();
        foreach (var value in values)
        {
            if (data.Length + value.Length > _maxLength)
                continue;

            foreach (var position in positions)
            {
                if (remaining <= 0)
                    break;

                remaining--;
                candidates.Add([.. data.AsSpan(0, position), .. value, .. data.AsSpan(position)]);
            }
        }

        RunInputToStateCandidates(entry, candidates);
    }

    /// <summary>
    /// Returns 1 when operand 1 of the comparison is a default value (an empty string, 0) and operand 2 is not, 2 for the
    /// opposite, 0 otherwise.
    /// </summary>
    private static int GetDefaultOperand(CmpLogEntry comparison)
    {
        var (default1, default2) = comparison.IntegerSize > 0 ? (comparison.Integer1 == 0, comparison.Integer2 == 0) : (comparison.Length1 == 0, comparison.Length2 == 0);
        return default1 == default2 ? 0 : default1 ? 1 : 2;
    }

    /// <summary>The operands differ: an equality is false, an ordering may be (the comparisons don't keep their branch).</summary>
    private static bool HaveDifferentOperands(CmpLogEntry comparison)
        => comparison.Length1 != comparison.Length2 || !comparison.GetOperand1().AsSpan().SequenceEqual(comparison.GetOperand2());

    private bool HasMutantInputToStateBudget()
        => _mutantInputToStateCost <= GetBudget(_runStartClock, MutantInputToStateTimeBudget, MinimumTimeBudget);

    /// <summary>
    /// The clock of the budgets of the stages: <see cref="Stopwatch"/> ticks, or with <see cref="FuzzerOptions.Deterministic"/>
    /// the executions (and the concolic traces, see <see cref="DeterministicConcolicTraceCost"/>), so the stages run at the
    /// same points of the run whatever the speed of the machine.
    /// </summary>
    private long GetClock() => _options.Deterministic ? _executions + (_stats.ConcolicTraces * DeterministicConcolicTraceCost) : Stopwatch.GetTimestamp();

    /// <summary>The budget of a stage that may use <paramref name="share"/> of the clock since <paramref name="start"/>, and at least <paramref name="minimum"/>.</summary>
    private double GetBudget(long start, double share, TimeSpan minimum)
    {
        var unitsPerSecond = _options.Deterministic ? DeterministicExecutionsPerSecond : Stopwatch.Frequency;
        return Math.Max(minimum.TotalSeconds * unitsPerSecond, (GetClock() - start) * share);
    }

    /// <summary>Runs some candidates of input-to-state again with the comparison log, and queues them as mutants of <paramref name="depth"/>.</summary>
    private void QueueSecondOrderInputToState(CorpusEntry entry, List<byte[]> candidates, int count, int depth)
    {
        // The chained replacements (from a mutant) are already counted by FuzzOne
        var start = depth == 1 ? GetClock() : 0;
        try
        {
            QueueSecondOrderInputToStateCore(entry, candidates, count, depth);
        }
        finally
        {
            if (depth == 1)
            {
                _mutantInputToStateCost += GetClock() - start;
            }
        }
    }

    private void QueueSecondOrderInputToStateCore(CorpusEntry entry, List<byte[]> candidates, int count, int depth)
    {
        for (var i = 0; i < count && candidates.Count > 0 && !ShouldStop(); i++)
        {
            // The candidates follow the order of the comparisons: the last ones come from the deepest comparisons of the
            // execution, the frontier (e.g. a magic value checked after a checksum). Half of them, then random ones.
            var index = i < count / 2 ? candidates.Count - 1 : _random.Next(candidates.Count);
            var candidate = candidates[index];
            candidates[index] = candidates[^1];
            candidates.RemoveAt(candidates.Count - 1);

            var comparisons = new List<CmpLogEntry>();
            _stats.InputToStateExecutions++;
            if (RunAndProcess(candidate, entry, isSeed: false, comparisons) == false && comparisons.Count > 0)
            {
                QueueMutantInputToState(entry, candidate, comparisons, depth);
            }
        }
    }

    /// <summary>
    /// Runs the candidates from <paramref name="start"/> in a batch. Returns the number of candidates that ran, 0 when a
    /// batch is not worth it.
    /// </summary>
    private int TryRunInputToStateBatch(AgentProcess agent, CorpusEntry entry, List<byte[]> candidates, int start)
    {
        var batchSize = Math.Min(GetBatchSize(), candidates.Count - start);
        if (batchSize <= 1)
            return 0;

        var memory = agent.Memory;
        memory.ClearBatch();
        var count = 0;
        while (count < batchSize && memory.TryAddBatchInput(candidates[start + count]))
        {
            count++;
        }

        if (count == 0)
            return 0;

        var batch = ExecuteBatch(agent, count);
        _stats.InputToStateExecutions += batch.Index + 1;
        if (batch.NeedsProcessing)
        {
            ProcessResult(memory.GetBatchInput(batch.Index), batch.Result, entry, isSeed: false, comparisons: null, sampleCmpLog: false);
        }

        return batch.Index + 1;
    }

    /// <summary>Runs the inputs added to the corpus directory by the other workers.</summary>
    private void SyncCorpus()
    {
        _lastCorpusSync = _stopwatch.Elapsed;
        string[] files;
        try
        {
            files = Directory.GetFiles(_corpusDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        _stage = "SYNC";
        try
        {
            foreach (var file in files)
            {
                var name = Path.GetFileName(file);
                if (name.StartsWith('.') || !_knownCorpusFiles.Add(name))
                    continue;

                byte[] data;
                try
                {
                    data = File.ReadAllBytes(file);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Being written or deleted by another worker (UnauthorizedAccessException: deletion pending on Windows)
                    _knownCorpusFiles.Remove(name);
                    continue;
                }

                if (data.Length > _maxLength || _corpus.Contains(data))
                    continue;

                RunAndProcess(data, parent: null, isSeed: false);
                if (ShouldStop())
                    break;
            }
        }
        finally
        {
            _stage = null;
        }
    }

    /// <summary>
    /// Applies the result of the pending solver query, or starts a query for a comparison that always goes the same
    /// way. Returns <see langword="false"/> when there is nothing to do.
    /// </summary>
    private bool RunSolver()
    {
        if (_pendingSolve is { } pending)
        {
            // A deterministic run waits for the result: it is applied at the same point of the run
            if (!pending.Task.IsCompleted && !_options.Deterministic)
                return false;

            _pendingSolve = null;
            ApplySolverResult(pending);
            return true;
        }

        if (_executions < _nextSolverCheck)
            return false;

        _nextSolverCheck = _executions + SolverCheckInterval;
        var site = _branchSolver!.GetStuckSite(_executions);
        if (site is null)
            return false;

        StartSolve(site);
        return true;
    }

    /// <summary>
    /// Says what the solver did. When it analyzed stuck comparisons without sending any to the solver, says why, so an
    /// idle solver is not mistaken for a broken one.
    /// </summary>
    private void LogSolverSummary()
    {
        _log(string.Create(CultureInfo.InvariantCulture, $"INFO: Solver: {_stats.SolverAnalyses} stuck comparison(s) analyzed, {_stats.SolverAttempts} solver query(ies), {_stats.SolverSuccesses} solved"));
        if (_stats.SolverAnalyses > 0 && _stats.SolverAttempts == 0)
        {
            _log("INFO: Solver: no stuck comparison has an operand computed from one integer value or one byte of the input as a * x + b (constants, values parsed from several bytes, hashes...): nothing to solve");
        }
    }

    /// <summary>Infers how the comparisons depend on the input (runs in the agent), then solves in the background.</summary>
    private void StartSolve(ComparisonSite site)
    {
        var entry = site.Entry!;
        var reads = InputFields.GetSolverReads(entry.Data, entry.ReadLog!);
        _stage = SolverStage;
        try
        {
            var baseline = RunForComparisons(entry.Data, entry);
            if (baseline is null)
            {
                BranchSolver.Backoff(site, _executions);
                return;
            }

            _stats.SolverAnalyses++;
            var fields = BranchSolver.SelectFields(entry.Data, reads, baseline, site.Site);
            var models = BranchSolver.Infer(entry.Data, reads, fields, baseline, data => ShouldStop() ? null : RunForComparisons(data, entry), _random);
            var stuckOutcome = site.SeenTrue;
            var target = models.Find(m => m.Key.Site == site.Site && m.IsSolvable && (m.Entry.Result != 0) == stuckOutcome);
            if (target is null || !site.IsStuck)
            {
                BranchSolver.Backoff(site, _executions);
                return;
            }

            // Keep the other comparisons as they were; if that's not possible, flip the branch alone
            var problems = new List<SolverProblem>();
            foreach (var includePath in (ReadOnlySpan<bool>)[true, false])
            {
                var problem = BranchSolver.BuildProblem(target, models, includePath);
                if (problem is not null && (problems.Count == 0 || problem.Constraints.Count != problems[0].Constraints.Count))
                {
                    problems.Add(problem);
                }
            }

            _stats.SolverAttempts++;
            var solver = _solver!;
            var timeout = _options.SolverTimeout;
            var task = RunInBackground(() =>
            {
                var result = SolverResult.Unknown;
                foreach (var problem in problems)
                {
                    result = solver.Solve(problem, timeout);
                    if (result.Status == SolverStatus.Satisfiable)
                        break;
                }

                return result;
            });
            _pendingSolve = new PendingSolve(site, entry, reads, task);
        }
        finally
        {
            _stage = null;
        }
    }

    private void ApplySolverResult(PendingSolve pending)
    {
        var site = pending.Site;
        SolverResult result;
        try
        {
            result = pending.Task.GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            _log("WARNING: the solver failed: " + ex.Message);
            result = SolverResult.Unknown;
        }

        var candidate = result is { Status: SolverStatus.Satisfiable, Model: { } model } ? BranchSolver.ApplyModel(pending.Entry.Data, pending.Reads, model) : null;
        if (candidate is null || candidate.Length > _maxLength)
        {
            BranchSolver.Backoff(site, _executions);
            return;
        }

        var stuckOutcome = site.SeenTrue;
        _stage = SolverStage;
        try
        {
            var comparisons = new List<CmpLogEntry>();
            var outcome = RunAndProcess(candidate, pending.Entry, isSeed: false, comparisons);
            var flipped = outcome is null || comparisons.Exists(c => c.Site == site.Site && BranchSolver.IsIntegerComparison(c) && (c.Result != 0) != stuckOutcome);
            if (flipped || outcome == true)
            {
                _stats.SolverSuccesses++;
            }
            else
            {
                BranchSolver.Backoff(site, _executions);
            }
        }
        finally
        {
            _stage = null;
        }
    }

    /// <summary>Runs an input and returns its comparisons, or <see langword="null"/> if it crashed.</summary>
    private List<CmpLogEntry>? RunForComparisons(byte[] data, CorpusEntry parent)
    {
        var comparisons = new List<CmpLogEntry>();
        return RunAndProcess(data, parent, isSeed: false, comparisons) is null ? null : comparisons;
    }

    private sealed record PendingSolve(ComparisonSite Site, CorpusEntry Entry, List<FuzzInputRead> Reads, Task<SolverResult> Task);

    private sealed record PendingConcolic(CorpusEntry Entry, Task<ConcolicResult> Task);

    private sealed record ConcolicResult(List<byte[]> Candidates, int Solved);

    /// <summary>
    /// The explorer skips the outcomes whose coverage edge the fuzzer already hit as many times (the same bucket): the input
    /// that reaches them wouldn't be new (the fuzzer saw them on executions it didn't trace).
    /// </summary>
    private ConcolicExplorer CreateConcolicExplorer() => new()
    {
        IsCovered = (site, outcome, hitCount) =>
        {
            if (!_concolicBranches.TryGetValue(site, out var blocks))
                return false;

            var edge = blocks.GetEdge(outcome, _feedback.EdgeMapSize - 1);
            return edge >= 0 && _feedback.IsCovered(edge, hitCount);
        },
    };

    private AgentProcessOptions CreateConcolicAgentOptions(string targetPath, AgentProcessOptions agentOptions)
    {
        var instrumentation = new InstrumentationOptions
        {
            InstrumentComparisons = _options.Instrumentation.InstrumentComparisons,
            WriteMap = false,
            Symbolic = true,
        };

        foreach (var include in _options.Instrumentation.Include)
        {
            instrumentation.Include.Add(include);
        }

        foreach (var exclude in _options.Instrumentation.Exclude)
        {
            instrumentation.Exclude.Add(exclude);
        }

        _concolicTarget = TargetInstrumentation.Instrument(targetPath, GetInstrumentationCacheDirectory(), instrumentation, _options.Verbose, _log, _options.AgentPath);
        foreach (var file in Directory.EnumerateFiles(_concolicTarget.Directory, "*" + BranchOutcomeMap.FileExtension, SearchOption.AllDirectories))
        {
            BranchOutcomeMap.Load(file, _concolicBranches);
        }

        var result = new AgentProcessOptions
        {
            TargetAssemblyPath = _concolicTarget.TargetPath,
            TargetName = agentOptions.TargetName,
            AgentPath = agentOptions.AgentPath,
            WorkDirectory = agentOptions.WorkDirectory + "-concolic",
            MaxInputLength = agentOptions.MaxInputLength,
            Timeout = agentOptions.Timeout,
            MemoryLimitMB = agentOptions.MemoryLimitMB,
            MallocLimitMB = agentOptions.MallocLimitMB,
            StackSizeKB = agentOptions.StackSizeKB,
            SymbolicNodeCapacity = SymbolicNodeCapacity,
            SymbolicBranchCapacity = SymbolicBranchCapacity,
            SpinWaitMicroseconds = agentOptions.SpinWaitMicroseconds,
            Log = agentOptions.Log,
        };

        foreach (var (key, value) in agentOptions.EnvironmentVariables)
        {
            result.EnvironmentVariables[key] = value;
        }

        return result;
    }

    /// <summary>
    /// Returns why concolic execution starts now (<see cref="FuzzerOptions.AutoConcolic"/>): the coverage stalls, or a
    /// quarter of the maximum duration has passed. <see langword="null"/> when it doesn't start yet.
    /// </summary>
    private string? GetAutoConcolicStartReason()
    {
        var elapsed = _stopwatch.Elapsed;
        var executions = _executions - _lastNewCoverageExecution;
        if (executions >= Math.Clamp(_lastNewCoverageExecution, AutoConcolicMinimumStallExecutions, AutoConcolicMaximumStallExecutions))
            return string.Create(CultureInfo.InvariantCulture, $"no new coverage in {executions:N0} executions");

        if (executions < AutoConcolicMinimumTimeStallExecutions || _options.Deterministic)
            return null;

        var stallTime = TimeSpan.FromTicks(Math.Clamp(_lastNewCoverageTime.Ticks, AutoConcolicMinimumStallTime.Ticks, AutoConcolicMaximumStallTime.Ticks));
        if (elapsed - _lastNewCoverageTime >= stallTime)
            return string.Create(CultureInfo.InvariantCulture, $"no new coverage in {(elapsed - _lastNewCoverageTime).TotalSeconds:N0} seconds");

        if (_options.MaxTime is { } maxTime && elapsed >= maxTime * AutoConcolicMaxTimeShare)
            return "a quarter of --max-time has passed";

        return null;
    }

    /// <summary>Concolic execution started by AutoConcolic keeps to its share of the time (see <see cref="AutoConcolicTimeBudget"/>).</summary>
    private bool HasConcolicBudget()
    {
        if (_concolicStartClock is not { } start)
            return true;

        return _concolicCost <= GetBudget(start, AutoConcolicTimeBudget, MinimumTimeBudget);
    }

    /// <summary>Starts concolic execution on the whole corpus, when the coverage stalls (<see cref="FuzzerOptions.AutoConcolic"/>).</summary>
    private void StartAutoConcolic(string reason)
    {
        var (targetPath, agentOptions) = _autoConcolic!.Value;
        _autoConcolic = null;
        try
        {
            _concolicAgentOptions = CreateConcolicAgentOptions(targetPath, agentOptions);
        }
        catch (Exception ex) when (ex is FuzzerException or IOException or InvalidOperationException or BadImageFormatException)
        {
            _log("WARNING: concolic execution can't start: " + ex.Message);
            return;
        }

        _concolicExplorer = CreateConcolicExplorer();
        foreach (var entry in _corpus.Entries)
        {
            _concolicQueue.Enqueue(entry);
        }

        _concolicStartClock = GetClock();
        _stats.ConcolicAutoStarted = true;
        _log(string.Create(CultureInfo.InvariantCulture, $"INFO: Concolic execution: started, {reason} (--no-auto-concolic to disable)"));
    }

    /// <summary>
    /// Runs the inputs found by the pending concolic query, or traces the next corpus entry and starts solving its
    /// branches in the background. Returns <see langword="false"/> when there is nothing to do.
    /// </summary>
    private bool RunConcolic()
    {
        if (_pendingConcolic is { } pending)
        {
            if (!pending.Task.IsCompleted && !_options.Deterministic)
                return false;

            _pendingConcolic = null;
            var start = GetClock();
            ApplyConcolicResult(pending);
            _concolicCost += GetClock() - start;
            return true;
        }

        if (!HasConcolicBudget())
            return false;

        var isRetry = !_concolicQueue.TryDequeue(out var entry);
        while (entry is null)
        {
            if (!_concolicSkippedQueue.TryDequeue(out var skipped))
                return false;

            if (skipped.Outcomes.Exists(_concolicExplorer!.IsMissing))
            {
                entry = skipped.Entry;
            }
        }

        // The start of the agent (once) is not counted: it would hold back concolic execution for 10 times its duration
        var agentStarted = _concolicAgent is not null;
        var traceStart = GetClock();
        StartConcolic(entry, isRetry);
        if (agentStarted)
        {
            _concolicCost += GetClock() - traceStart;
        }

        return true;
    }

    private void StartConcolic(CorpusEntry entry, bool isRetry)
    {
        AgentProcess agent;
        try
        {
            agent = _concolicAgent ??= AgentProcess.Start(_concolicAgentOptions!);
        }
        catch (Exception ex) when (ex is FuzzerException or FuzzTargetException or IOException or InvalidOperationException or TimeoutException)
        {
            _log("WARNING: concolic execution is disabled: the agent cannot start: " + ex.Message);
            _concolicExplorer = null;
            _concolicQueue.Clear();
            _concolicSkippedQueue.Clear();
            return;
        }

        _stage = ConcolicStage;
        try
        {
            var data = entry.Data;
            var result = agent.Run(data, RunFlags.Symbolic | RunFlags.TrackReads);
            _stats.ConcolicTraces++;
            if (result.IsCrash)
                return;

            var trace = ConcolicTrace.Read(agent.Memory);
            if (trace is null)
                return;

            var reads = agent.Memory.ReadLog.ToArray();

            List<(int Site, int Outcome, int Occurrence)>? skipped = isRetry ? null : [];
            var targets = _concolicExplorer!.GetTargets(trace, data, reads, skipped);
            if (skipped is { Count: > 0 })
            {
                _concolicSkippedQueue.Enqueue((entry, skipped));
            }

            if (targets.Count == 0)
                return;

            _stats.ConcolicTargets += targets.Count;
            var solver = _solver!;
            var timeout = _options.SolverTimeout;
            var maxLength = _maxLength;
            var cancellationToken = _cancellationToken;
            var task = RunInBackground(() =>
            {
                var candidates = new List<byte[]>();
                var solved = 0;
                foreach (var target in targets)
                {
                    if (cancellationToken.IsCancellationRequested)
                        break;

                    var solution = solver.Solve(target.Problem, timeout, cancellationToken);
                    if (solution is not { Status: SolverStatus.Satisfiable, Model: { } model })
                        continue;

                    solved++;
                    var candidate = ConcolicExplorer.ApplyModel(data, reads, target, model);
                    if (candidate is not null && candidate.Length <= maxLength && !candidates.Exists(c => c.AsSpan().SequenceEqual(candidate)))
                    {
                        candidates.Add(candidate);
                    }
                }

                return new ConcolicResult(candidates, solved);
            });

            _pendingConcolic = new PendingConcolic(entry, task);
        }
        finally
        {
            _stage = null;
        }
    }

    private void ApplyConcolicResult(PendingConcolic pending)
    {
        ConcolicResult result;
        try
        {
            result = pending.Task.GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            _log("WARNING: the solver failed: " + ex.Message);
            return;
        }

        _stats.ConcolicSolved += result.Solved;
        _stage = ConcolicStage;
        try
        {
            foreach (var candidate in result.Candidates)
            {
                if (ShouldStop())
                    break;

                if (RunAndProcess(candidate, pending.Entry, isSeed: false) != false)
                {
                    _stats.ConcolicNewInputs++;
                }
            }
        }
        finally
        {
            _stage = null;
        }
    }

    private void HandleCrash(ReadOnlySpan<byte> data, CrashInfo crash)
    {
        var seed = _runningSeed is { } running && data.SequenceEqual(running.Data) ? running : null;
#pragma warning disable CA1508 // False positive: _runningSeed is set by the caller
        var record = _crashes.Add(data, crash, knownInputPath: seed?.RegressionPath);
#pragma warning restore CA1508
        if (record is null)
            return;

        PrintStatus("CRASH");
        _log("==" + crash.Kind.ToFileName() + "== " + (crash.ExceptionType + " " + crash.Message).Trim());
        foreach (var frame in crash.Frames.Take(10))
        {
            _log("    at " + frame);
        }

        if (IsMissingAssembly(crash))
        {
            _log("INFO: The target can't load an assembly it depends on: the agent loads them from the output folder of the target. A class library copies the assemblies of its packages there when it sets <CopyLocalLockFileAssemblies>true</CopyLocalLockFileAssemblies> (the Meziantou.FuzzTesting.Abstractions package sets it).");
        }

        if (record.IsKnown)
        {
            // A promoted crash that is not fixed (yet, or on this branch): it is known by definition, so it doesn't
            // stop the run, which would otherwise end at startup until the bug is fixed. It is still reported, but not
            // saved to the crash directory: the seed is the input.
            _log("INFO: The crashing input is the seed " + seed!.Name + ": a known crash of Regressions/, not fixed yet (not saved to the crash directory). Fuzzing continues.");
            return;
        }

        _log(record.IsFromPreviousRun ? "INFO: Crash already saved by a previous run to " + record.InputPath : "INFO: Crash saved to " + record.InputPath);

        if (seed is not null)
        {
            _log("INFO: The crashing input is the seed " + seed.Name + (_options.StopOnFirstCrash ? ". Fix the bug, remove the seed, or use --keep-going to keep fuzzing after a crash." : "."));
        }

        if (_options.StopOnFirstCrash)
        {
            _stopReason = FuzzerStopReason.Crash;
        }
    }

    /// <summary>
    /// The executions that hit each edge: in the shared memory of the agent, which counts the inputs of the batches
    /// that found nothing, or in the engine.
    /// </summary>
    private Span<uint> EdgeHits
    {
        get
        {
            var shared = _batchAgent is { } agent ? agent.Memory.EdgeHits : default;
            return shared.IsEmpty ? _localEdgeHits ??= new uint[_feedback.MapSize] : shared;
        }
    }

    /// <summary>
    /// Counts an execution processed by the engine in <see cref="EdgeHits"/> (one feature per edge), sampled like the
    /// agent does (<see cref="CoverageTriage.EdgeHitSampleInterval"/>).
    /// </summary>
    private void CountEdgeHits(List<int> features)
    {
        if (_executions % CoverageTriage.EdgeHitSampleInterval != 0)
            return;

        var hits = EdgeHits;
        foreach (var feature in features)
        {
            ref var count = ref hits[feature >> 3];
            if (count != uint.MaxValue)
                count++;
        }
    }

    /// <summary>
    /// Adds the literals of the instrumented assemblies to the dictionary, those of the target assembly first: when
    /// there are more than the dictionary can hold, the target's are the most likely to be about the input.
    /// </summary>
    private void LoadLiterals(WordDictionary dictionary, InstrumentedTarget target)
    {
        var assemblies = target.Summary.InstrumentedAssemblies
            .Select(path => Path.Combine(target.Directory, path))
            .OrderBy(path => string.Equals(Path.GetFileName(path), Path.GetFileName(target.TargetPath), StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(path => path, StringComparer.Ordinal);
        foreach (var assembly in assemblies)
        {
            try
            {
                foreach (var literal in LiteralExtractor.Extract(assembly))
                {
                    if (dictionary.Count >= MutationContext.LiteralDictionaryCapacity)
                        break;

                    dictionary.Add(literal);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException)
            {
                _log("WARNING: cannot read the literals of " + assembly + ": " + ex.Message);
            }
        }

        if (_options.Verbose)
        {
            _log(string.Create(CultureInfo.InvariantCulture, $"INFO: Dictionary: {dictionary.Count} literals of the instrumented assemblies"));
        }
    }

    private static bool IsMissingAssembly(CrashInfo crash)
        => crash.ExceptionType is "System.IO.FileNotFoundException" or "System.IO.FileLoadException"
           && crash.Message is not null && crash.Message.StartsWith("Could not load file or assembly", StringComparison.Ordinal);

    private void UpdateLengthControl()
    {
        if (_currentMaxLength >= _maxLength)
            return;

        // The length grows when neither new coverage nor the previous increase happened recently. A separate counter:
        // the executions since the last new coverage are a statistic.
        var log = Log2(_currentMaxLength);
        if (_executions - Math.Max(_lastNewCoverageExecution, _lastLengthIncreaseExecution) > LenControl * log)
        {
            _currentMaxLength = Math.Min(_maxLength, _currentMaxLength + Math.Max(1, log));
            _lastLengthIncreaseExecution = _executions;
        }
    }

    private bool ShouldStop()
    {
        if (_stopReason is not null)
            return true;

        if (_cancellationToken.IsCancellationRequested)
        {
            _stopReason = FuzzerStopReason.Canceled;
        }
        else if (_options.MaxExecutions is { } maxExecutions && _executions >= maxExecutions)
        {
            _stopReason = FuzzerStopReason.MaxExecutions;
        }
        else if (_options.MaxTime is { } maxTime && _stopwatch.Elapsed >= maxTime)
        {
            _stopReason = FuzzerStopReason.MaxTime;
        }

        return _stopReason is not null;
    }

    private void PrintStatus(string kind, int newFeatures = 0, int length = -1)
    {
        if (kind == "pulse")
        {
            // Like libFuzzer, print a line at each power of 2 executions, and regularly
            if (_executions < _nextPulse && _stopwatch.Elapsed - _lastStatusTime < _options.StatusInterval)
                return;

            while (_nextPulse <= _executions)
            {
                _nextPulse *= 2;
            }
        }

        _lastStatusTime = _stopwatch.Elapsed;
        UpdateStats();
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"#{_executions}\t{kind}");
        sb.Append(CultureInfo.InvariantCulture, $" cov: {_feedback.EdgeCount} ft: {_feedback.FeatureCount}");
        if (_feedback.ExtraFeatureCount > 0)
            sb.Append(CultureInfo.InvariantCulture, $" xft: {_feedback.ExtraFeatureCount}");

        sb.Append(CultureInfo.InvariantCulture, $" corp: {_corpus.Count}/{FormatSize(_corpus.TotalSize)}");
        if (newFeatures > 0)
            sb.Append(CultureInfo.InvariantCulture, $" new: {newFeatures}");

        if (_currentMaxLength > 0)
        {
            // Not set before INITED: the length control starts after the seeds
            sb.Append(CultureInfo.InvariantCulture, $" lim: {_currentMaxLength}");
        }

        sb.Append(CultureInfo.InvariantCulture, $" exec/s: {_stats.ExecutionsPerSecond:F0}");
        sb.Append(CultureInfo.InvariantCulture, $" rss: {_stats.PeakAgentMemoryMB}Mb");
        if (_crashes.Crashes.Count > 0)
            sb.Append(CultureInfo.InvariantCulture, $" crashes: {_crashes.Crashes.Count}");

        if (length >= 0)
        {
            sb.Append(CultureInfo.InvariantCulture, $" L: {length}/{_maxLength}");
            if (_stage is not null)
                sb.Append(" MS: ").Append(_stage);
            else if (_dispatcher.Sequence.Count > 0)
                sb.Append(CultureInfo.InvariantCulture, $" MS: {_dispatcher.Sequence.Count} {_dispatcher.FormatSequence()}");
        }

        _log(sb.ToString());
        if (kind is "pulse" or "INITED" or "CRASH")
        {
            WriteStats();
        }
    }

    private void UpdateStats()
    {
        var elapsed = _stopwatch.Elapsed;
        _peakMemoryMB = Math.Max(_peakMemoryMB, GetAgentMemoryMB());
        _stats.ElapsedSeconds = elapsed.TotalSeconds;
        _stats.Executions = _executions;
        _stats.ExecutionsPerSecond = elapsed.TotalSeconds > 0 ? _executions / elapsed.TotalSeconds : 0;
        _stats.CorpusCount = _corpus.Count;
        _stats.CorpusSize = _corpus.TotalSize;
        _stats.Edges = _feedback.EdgeCount;
        _stats.Features = _feedback.FeatureCount;
        _stats.ExtraFeatures = _feedback.ExtraFeatureCount;
        _stats.UniqueCrashes = _crashes.Crashes.Count;
        _stats.KnownCrashes = _crashes.Crashes.Count(c => c.IsKnown);
        _stats.TotalCrashes = _crashes.TotalCount;
        _stats.MaxLength = _maxLength;
        _stats.CurrentMaxLength = _currentMaxLength;
        _stats.AgentStarts = _agent.ProcessStartCount;
        _stats.AgentRecycles = _agent.RecycleCount;
        _stats.PeakAgentMemoryMB = _peakMemoryMB;
        _stats.SecondsSinceLastNewCoverage = (elapsed - _lastNewCoverageTime).TotalSeconds;
        _stats.ExecutionsSinceLastNewCoverage = _executions - _lastNewCoverageExecution;
        _stats.ManualDictionarySize = _dispatcher.Context.ManualDictionary.Count;
        _stats.LiteralDictionarySize = _dispatcher.Context.LiteralDictionary.Count;
        _stats.CmpDictionarySize = _dispatcher.Context.CmpDictionary.Count;
        _stats.PersistentAutoDictionarySize = _dispatcher.Context.PersistentAutoDictionary.Count;
        _stats.InputToStateNewInputs = _stageNewInputs;
    }

    /// <summary>What this run learned besides the corpus, for the next run (see <see cref="FuzzerState"/>).</summary>
    internal FuzzerState GetState() => FuzzerState.Create(_agent.TargetInfo.FullName, _currentMaxLength, _dispatcher.Context);

    internal static void SaveState(FuzzerState state, string path, Action<string> log)
    {
        try
        {
            state.Save(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log("WARNING: The state of the run can't be saved for the next one (" + path + "): " + ex.Message);
        }
    }

    private void WriteStats()
    {
        UpdateStats();
        try
        {
            File.WriteAllText(_statsPath, JsonSerializer.Serialize(_stats, FuzzerJsonContext.Default.FuzzerStats));
        }
        catch (IOException)
        {
        }
    }

    private long GetAgentMemoryMB()
    {
        var processId = _agent.ProcessId;
        if (processId == 0)
            return 0;

        try
        {
            using var process = Process.GetProcessById(processId);
            return process.WorkingSet64 / (1024 * 1024);
        }
        catch (Exception ex) when (ex is ArgumentException || AgentProcess.IsProcessGoneException(ex))
        {
            return 0;
        }
    }

    private static int Log2(int value) => value <= 1 ? 1 : 31 - int.LeadingZeroCount(value);

    private static string FormatSize(long size) => size switch
    {
        < 1024 => size.ToString(CultureInfo.InvariantCulture) + "b",
        < 1024 * 1024 => (size / 1024).ToString(CultureInfo.InvariantCulture) + "Kb",
        _ => (size / (1024 * 1024)).ToString(CultureInfo.InvariantCulture) + "Mb",
    };
}
