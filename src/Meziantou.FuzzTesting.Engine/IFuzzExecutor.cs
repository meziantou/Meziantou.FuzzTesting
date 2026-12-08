using Meziantou.FuzzTesting.Core;
using Meziantou.FuzzTesting.Engine.Fuzzing;

namespace Meziantou.FuzzTesting.Engine;

/// <summary>
/// Runs the inputs of a fuzz target: in a child process (<see cref="AgentProcess"/>) or in the process of the fuzzer
/// (<see cref="InProcessExecutor"/>). The coverage, cmp log and read log of the last execution are in <see cref="Memory"/>.
/// </summary>
public interface IFuzzExecutor : IDisposable
{
    /// <summary>Information about the target.</summary>
    FuzzTargetInfo TargetInfo { get; }

    /// <summary>The coverage map, cmp log and read log of the last execution.</summary>
    SharedMemory Memory { get; }

    /// <summary>
    /// The warnings of the executor. They are written to <see cref="AgentProcessOptions.Log"/> (with the <c>WARNING:</c>
    /// prefix) when they occur: don't log them again.
    /// </summary>
    IReadOnlyList<string> Warnings { get; }

    TimeSpan Timeout { get; }

    /// <summary>The memory limit in MB, 0 when none.</summary>
    int MemoryLimitMB { get; }

    /// <summary>How the memory limit is enforced.</summary>
    string MemoryLimitDescription { get; }

    int MallocLimitMB { get; }

    int StackSizeKB { get; }

    /// <summary>Number of processes started to run the target.</summary>
    int ProcessStartCount { get; }

    /// <summary>Number of times the process was restarted because its memory kept growing.</summary>
    int RecycleCount { get; }

    /// <summary>The process running the target, 0 when none.</summary>
    int ProcessId { get; }

    /// <summary>Runs one input.</summary>
    ExecutionResult Run(ReadOnlySpan<byte> input, RunFlags flags = RunFlags.None);

    /// <summary>
    /// Mutates the input with the custom mutator of the target, then runs the result. The mutated input is in
    /// <see cref="SharedMemory.Input"/> of <see cref="Memory"/> after the call (unless the status is <see cref="ExecutionStatus.MutatorError"/>).
    /// </summary>
    ExecutionResult RunMutated(ReadOnlySpan<byte> input, int maxSize, int seed, ReadOnlySpan<byte> other = default, bool crossOver = false, RunFlags flags = RunFlags.None);

    /// <summary>
    /// Returns the features of the coverage map of the last execution and clears the map. The list is reused by the
    /// next call of the feedback.
    /// </summary>
    List<int> TakeCoverageFeatures(CoverageFeedback feedback);

    /// <summary>Records the features of a new corpus input of <paramref name="length"/> bytes, for the executors that triage the executions themselves (batches).</summary>
    void PublishFeatures(ReadOnlySpan<int> features, int length);
}

/// <summary>
/// The result of <see cref="AgentProcess.RunBatch"/>: the inputs before <see cref="Index"/> ran without failing or
/// finding anything; <see cref="Result"/> is the result of the input at <see cref="Index"/>, the last one that ran.
/// </summary>
/// <param name="Index">The index of the last input that ran.</param>
/// <param name="Interesting">The input at <see cref="Index"/> succeeded and may hit new features: its coverage is in the map.</param>
/// <param name="Result">The result of the input at <see cref="Index"/>.</param>
public readonly record struct BatchResult(int Index, bool Interesting, ExecutionResult Result)
{
    /// <summary>The input at <see cref="Index"/> crashed or may hit new features: the fuzzer must process it.</summary>
    public bool NeedsProcessing => Interesting || Result.Status != ExecutionStatus.Success;
}
