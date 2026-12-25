using System.Runtime.InteropServices;
using Meziantou.FuzzTesting.Runtime;

namespace SelfFuzz;

/// <summary>The table where the hooks under test record: not the one of the hooks that instrument this assembly.</summary>
internal static unsafe class CmpLogTable
{
    private const int SlotCount = 256;

    private static readonly byte* Coverage = (byte*)NativeMemory.AllocZeroed(FuzzRuntime.DefaultCoverageSize);
    private static readonly CmpLogHeader* Header = Create();

    /// <summary>Clears the table and enables it: a hook does nothing more than the original method otherwise.</summary>
    public static void Reset()
    {
        CmpLogHeader.Reset(Header);
        Header->Enabled = 1;
    }

    public static List<CmpLogEntry> Read() => CmpLogHeader.ReadEntries(Header);

    private static CmpLogHeader* Create()
    {
        var region = (byte*)NativeMemory.AllocZeroed((nuint)CmpLogHeader.GetRegionSize(SlotCount));
        CmpLogHeader.Initialize(region, SlotCount);
        FuzzRuntime.Attach(Coverage, FuzzRuntime.DefaultCoverageSize, (CmpLogHeader*)region);
        return (CmpLogHeader*)region;
    }
}
