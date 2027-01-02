using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Meziantou.FuzzTesting.Core;

/// <summary>
/// Hands executions over between the engine and the agent through the shared memory, without a message on the pipe
/// when both sides are active.
/// </summary>
/// <remarks>
/// The engine writes the input and <see cref="RequestFlags"/>, then increments <see cref="RequestSequence"/>. The
/// agent waits for the sequence to change, runs the input, writes the result, then increments
/// <see cref="ResponseSequence"/>. Each side spins for a short time, then blocks on the pipe: it sets its
/// <c>Waiting</c> flag first, and the other side sends <see cref="MessageType.Wake"/> when it finds the flag set
/// (both use full fences, so at least one of them sees the other). A wake can arrive after the waiting side already
/// saw the sequence change: wakes are only hints, and the reader checks the sequence again.
/// The requests and responses of the two sides are on different cache lines.
/// </remarks>
[StructLayout(LayoutKind.Explicit, Size = Size)]
public struct ExecutionControl
{
    public const int Size = 256;

    /// <summary>Incremented by the engine when a new input is ready.</summary>
    [FieldOffset(0)]
    public long RequestSequence;

    /// <summary>The <see cref="RunFlags"/> of the request.</summary>
    [FieldOffset(8)]
    public int RequestFlags;

    /// <summary>1 when the agent is blocked on the pipe and must be sent <see cref="MessageType.Wake"/>.</summary>
    [FieldOffset(12)]
    public int AgentWaiting;

    /// <summary>How long the agent spins before blocking, in microseconds.</summary>
    [FieldOffset(16)]
    public int AgentSpinMicroseconds;

    /// <summary>With <see cref="RunFlags.Mutate"/>: the seed of the random generator given to the custom mutator.</summary>
    [FieldOffset(20)]
    public int MutationSeed;

    /// <summary>With <see cref="RunFlags.Mutate"/>: the maximum size of the mutated input.</summary>
    [FieldOffset(24)]
    public int MutationMaxSize;

    /// <summary>The number that identifies the input in the reports of the race detector.</summary>
    [FieldOffset(32)]
    public long InputNumber;

    /// <summary>Incremented by the agent when the result of the request is ready.</summary>
    [FieldOffset(128)]
    public long ResponseSequence;

    /// <summary>1 when the engine is blocked on the pipe and must be sent <see cref="MessageType.Wake"/>.</summary>
    [FieldOffset(136)]
    public int EngineWaiting;

    /// <summary>
    /// 0: the result is in <see cref="Outcome"/>, <see cref="ElapsedTicks"/> and <see cref="AllocatedBytes"/>.
    /// 1: the agent sent a <see cref="MessageType.Done"/> message on the pipe (the result has an exception or a message).
    /// </summary>
    [FieldOffset(140)]
    public int ResponseOnPipe;

    [FieldOffset(144)]
    public int Outcome;

    [FieldOffset(152)]
    public long ElapsedTicks;

    [FieldOffset(160)]
    public long AllocatedBytes;

    /// <summary>
    /// With <see cref="RunFlags.Mutate"/>: set to 1 by the agent once the mutated input is in the shared memory, before
    /// it runs. When the agent dies with 0, the custom mutator killed it.
    /// </summary>
    [FieldOffset(168)]
    public int MutationApplied;

    /// <summary>
    /// With <see cref="RunFlags.Batch"/>: 1 when the agent stopped the batch at an input that may hit new features (its
    /// coverage is in the map), 0 when every input ran without finding anything (the map is cleared).
    /// </summary>
    [FieldOffset(172)]
    public int BatchInteresting;

    /// <summary>
    /// With <see cref="RunFlags.Batch"/>: the index of the input the agent is running, written before it runs (so it is
    /// known when the process dies). On its own cache line: the engine doesn't see each write while it waits.
    /// </summary>
    [FieldOffset(192)]
    public int BatchIndex;

    /// <summary>
    /// Spins until <paramref name="sequence"/> reaches <paramref name="expected"/>, for at most
    /// <paramref name="spinMicroseconds"/>. Returns <see langword="false"/> if it didn't.
    /// </summary>
    public static bool SpinUntil(ref long sequence, long expected, int spinMicroseconds)
    {
        if (Volatile.Read(ref sequence) >= expected)
            return true;

        if (spinMicroseconds <= 0)
            return false;

        var start = Stopwatch.GetTimestamp();
        var limit = spinMicroseconds * Stopwatch.Frequency / 1_000_000;
        for (var i = 1; ; i++)
        {
            Thread.SpinWait(1);
            if (Volatile.Read(ref sequence) >= expected)
                return true;

            if ((i & 63) == 0 && Stopwatch.GetTimestamp() - start > limit)
                return false;
        }
    }
}
