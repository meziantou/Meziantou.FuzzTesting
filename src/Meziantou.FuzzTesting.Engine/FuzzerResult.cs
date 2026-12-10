using System.Text.Json.Serialization;
using Meziantou.FuzzTesting.Engine.Fuzzing;

namespace Meziantou.FuzzTesting.Engine;

public enum FuzzerStopReason
{
    /// <summary>The maximum duration was reached.</summary>
    MaxTime,

    /// <summary>The maximum number of executions was reached.</summary>
    MaxExecutions,

    /// <summary>A crash was found and <see cref="FuzzerOptions.StopOnFirstCrash"/> is set.</summary>
    Crash,

    /// <summary>The cancellation token was signaled.</summary>
    Canceled,
}

public sealed class FuzzerResult
{
    public required FuzzerStopReason StopReason { get; init; }

    public required FuzzerStats Stats { get; init; }

    /// <summary>The unique crashes found during the session, including the known ones (see <see cref="CrashRecord.IsKnown"/>).</summary>
    public required IReadOnlyList<CrashRecord> Crashes { get; init; }

    public required string OutputDirectory { get; init; }

    public required string CorpusDirectory { get; init; }

    public required string CrashDirectory { get; init; }

    public bool HasCrashes => Crashes.Count > 0;

    /// <summary>Whether a crash is not a known crash of <c>Regressions/</c> (see <see cref="CrashRecord.IsKnown"/>).</summary>
    public bool HasNewCrashes => Crashes.Any(c => !c.IsKnown);
}

/// <summary>Statistics of a fuzzing session, also written to <c>fuzzer-stats.json</c>.</summary>
public sealed class FuzzerStats
{
    public string Target { get; set; } = "";

    public int Seed { get; set; }

    public DateTimeOffset StartTime { get; set; }

    public double ElapsedSeconds { get; set; }

    public long Executions { get; set; }

    public double ExecutionsPerSecond { get; set; }

    public int CorpusCount { get; set; }

    public long CorpusSize { get; set; }

    public int Edges { get; set; }

    public int Features { get; set; }

    /// <summary>Number of extra features: state transitions and, with the value profile, comparison distances. Not counted in <see cref="Features"/>.</summary>
    public int ExtraFeatures { get; set; }

    public int UniqueCrashes { get; set; }

    /// <summary>The unique crashes that are known crashes of <c>Regressions/</c>, included in <see cref="UniqueCrashes"/>.</summary>
    public int KnownCrashes { get; set; }

    public long TotalCrashes { get; set; }

    public int MaxLength { get; set; }

    public int CurrentMaxLength { get; set; }

    public int AgentStarts { get; set; }

    public int AgentRecycles { get; set; }

    public long PeakAgentMemoryMB { get; set; }

    public double SecondsSinceLastNewCoverage { get; set; }

    public long ExecutionsSinceLastNewCoverage { get; set; }

    public int ManualDictionarySize { get; set; }

    /// <summary>The string and UTF-8 literals of the instrumented assemblies used as a dictionary.</summary>
    public int LiteralDictionarySize { get; set; }

    public int CmpDictionarySize { get; set; }

    public int PersistentAutoDictionarySize { get; set; }

    public long InputToStateExecutions { get; set; }

    public long InputToStateNewInputs { get; set; }

    /// <summary>Executions of the joins of corpus entries (with their input-to-state and inserted values), not in <see cref="InputToStateExecutions"/>.</summary>
    public long SpliceExecutions { get; set; }

    /// <summary>Stuck comparisons analyzed by the solver stage (colorization of the input fields).</summary>
    public long SolverAnalyses { get; set; }

    /// <summary>Problems sent to the solver: analyzed comparisons with an operand that is an affine function of an input field.</summary>
    public long SolverAttempts { get; set; }

    /// <summary>Solutions that flipped the comparison or added coverage.</summary>
    public long SolverSuccesses { get; set; }

    /// <summary>Executions of the concolic agent (symbolic traces of corpus inputs).</summary>
    public long ConcolicTraces { get; set; }

    /// <summary>Branch outcomes the concolic stage tried to reach.</summary>
    public long ConcolicTargets { get; set; }

    /// <summary>Branch outcomes for which the solver found an input.</summary>
    public long ConcolicSolved { get; set; }

    /// <summary>Inputs from the concolic stage that were added to the corpus or crashed.</summary>
    public long ConcolicNewInputs { get; set; }
    /// <summary>Concolic execution was started because the coverage stalled (<see cref="FuzzerOptions.AutoConcolic"/>).</summary>
    public bool ConcolicAutoStarted { get; set; }

    /// <summary>The number of workers (<see cref="FuzzerOptions.Jobs"/>).</summary>
    public int Workers { get; set; } = 1;
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(FuzzerStats))]
[JsonSerializable(typeof(Fuzzing.FuzzerState))]
internal sealed partial class FuzzerJsonContext : JsonSerializerContext;
