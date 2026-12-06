using System.Runtime.InteropServices;

namespace Meziantou.FuzzTesting.Runtime;

/// <summary>
/// Header at the start of the shared memory between the engine and the agent.
/// Layout: header | input (int length + bytes) | coverage map | cmp log | read log.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct SharedMemoryHeader
{
    /// <summary>"MZFZ"</summary>
    public const uint ExpectedMagic = 0x5A465A4D;

    /// <summary>Incremented on every incompatible change of the layout.</summary>
    public const int CurrentVersion = 1;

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

    public int Reserved0;
    public long Reserved1;
    public long Reserved2;
}
