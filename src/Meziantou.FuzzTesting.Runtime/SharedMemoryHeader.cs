using System.Runtime.InteropServices;

namespace Meziantou.FuzzTesting.Runtime;

/// <summary>
/// Header at the start of the shared memory between the engine and the agent.
/// Layout: header | control | input | secondary input (int length + bytes) | coverage map, then the extra features | cmp log | read log | block trace | symbolic trace | batch | feedback.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct SharedMemoryHeader
{
    /// <summary>"MZFZ"</summary>
    public const uint ExpectedMagic = 0x5A465A4D;

    /// <summary>Incremented on every incompatible change of the layout.</summary>
    public const int CurrentVersion = 8;

    public uint Magic;
    public int Version;
    public int TotalSize;

    public int InputOffset;
    public int InputCapacity;

    public int CoverageOffset;

    /// <summary>Size of the edge map (a power of 2). The extra features follow it.</summary>
    public int CoverageSize;

    /// <summary>
    /// Size of the extra features (a power of 2, or 0), right after the edge map: features that are not edges, such as
    /// the state transitions (see <see cref="Coverage.StateTransition"/>) and the comparison value profile. The engine
    /// handles the edge map and the extra features as one map of <see cref="CoverageSize"/> + <see cref="ExtraFeatureSize"/> bytes.
    /// </summary>
    public int ExtraFeatureSize;

    /// <summary>1 to record the value profile of the comparisons in the extra features (see <see cref="CmpLog"/>), 0 otherwise.</summary>
    public int ValueProfile;

    public int CmpLogOffset;
    public int CmpLogSlotCount;

    public int ReadLogOffset;
    public int ReadLogCapacity;

    /// <summary>Offset of the block trace bitmap (one bit per block id, see <see cref="Coverage.HitTraced"/>), 0 if none.</summary>
    public int BlockTraceOffset;

    /// <summary>Size of the block trace bitmap in bytes (a power of 2), 0 if none.</summary>
    public int BlockTraceSize;

    /// <summary>Offset of the symbolic trace (see <see cref="SymbolicTraceHeader"/>), 0 if none.</summary>
    public int SymbolicOffset;

    /// <summary>Size of the symbolic trace region in bytes, 0 if none.</summary>
    public int SymbolicSize;

    /// <summary>Offset of the execution control block used by the engine and the agent to hand over executions.</summary>
    public int ControlOffset;

    /// <summary>Offset of the second input (int length + bytes, <see cref="InputCapacity"/> bytes), used by the cross-over of a custom mutator.</summary>
    public int SecondaryInputOffset;

    /// <summary>Offset of the batch of inputs (int count, then int length + bytes for each input), 0 if none.</summary>
    public int BatchOffset;

    /// <summary>Size of the batch region in bytes, 0 if none.</summary>
    public int BatchCapacity;

    /// <summary>
    /// Offset of the feedback published by the engine for the batches, 0 if none: the buckets seen so far for each
    /// edge (<see cref="CoverageSize"/> bytes), then for each feature (edge * 8 + bucket) the length of its smallest
    /// corpus input plus 1, 0 when no input has it (<see cref="CoverageSize"/> * 8 ints), then for each edge the number of
    /// executions that hit it (<see cref="CoverageSize"/> uints, counted by the agent for the inputs of the batches that
    /// found nothing, and by the engine for the others).
    /// </summary>
    public int FeedbackOffset;
}
