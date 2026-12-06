using System.Runtime.InteropServices;

namespace Meziantou.FuzzTesting.Runtime;

/// <summary>
/// Header at the start of the shared memory between the engine and the agent.
/// Layout: header | input (int length + bytes) | coverage map | cmp log | read log | block trace | symbolic trace.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct SharedMemoryHeader
{
    /// <summary>"MZFZ"</summary>
    public const uint ExpectedMagic = 0x5A465A4D;

    /// <summary>Incremented on every incompatible change of the layout.</summary>
    public const int CurrentVersion = 3;

    public uint Magic;
    public int Version;
    public int TotalSize;

    public int InputOffset;
    public int InputCapacity;

    public int CoverageOffset;
    public int CoverageSize;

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

    public long Reserved0;
}
