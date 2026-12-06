using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Meziantou.FuzzTesting.Runtime;

/// <summary>Edge coverage, called by instrumented code at the start of each basic block.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static unsafe class Coverage
{
    [ThreadStatic]
    private static int t_previous;

    /// <summary>
    /// Records the edge from the previous block to <paramref name="blockId"/> (AFL scheme:
    /// <c>map[current ^ previous]++; previous = current &gt;&gt; 1</c>). Hit counts wrap from 255 to 1, never to 0.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Hit(int blockId)
    {
        var index = (blockId ^ t_previous) & FuzzRuntime.CoverageMask;
        var map = FuzzRuntime.CoverageMap;
        var value = map[index] + 1;
        map[index] = (byte)(value + (value >> 8));
        t_previous = blockId >> 1;
    }

    /// <summary>Resets the previous block of the current thread, so the first block of an execution doesn't depend on the previous execution.</summary>
    public static void ResetPreviousBlock() => t_previous = 0;
}
