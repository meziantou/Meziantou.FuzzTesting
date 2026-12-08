using System.ComponentModel;
using System.Numerics;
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

    /// <summary>
    /// Records the edge like <see cref="Hit"/>, and sets the bit of the block in the block trace bitmap. Used by the
    /// instrumentation for coverage reports (<c>TraceBlocks</c>), as block ids can't be found back from the edges.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void HitTraced(int blockId)
    {
        Hit(blockId);
        var bit = (uint)blockId & FuzzRuntime.BlockTraceBitMask;
        FuzzRuntime.BlockTrace[bit >> 3] |= (byte)(1 << (int)(bit & 7));
    }

    /// <summary>Resets the previous block of the current thread, so the first block of an execution doesn't depend on the previous execution.</summary>
    public static void ResetPreviousBlock() => t_previous = 0;

    /// <summary>
    /// Records the transition of a state variable (a field or local of an enum type) from <paramref name="previous"/> to
    /// <paramref name="value"/> as an extra feature: an input that makes the target go through a new transition is new
    /// coverage, even when the code that runs is the same (a state machine driven by a table, a loop over tokens).
    /// </summary>
    /// <param name="previous">The value of the variable before the store.</param>
    /// <param name="value">The value stored.</param>
    /// <param name="variable">The id of the variable (field or local).</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void StateTransition(int previous, int value, int variable)
    {
        if (previous != value)
        {
            // Each variable has its own slots (a lexer that keeps its token kind in an enum has thousands of transitions):
            // it can't fill the extra features, and its transitions don't make most inputs interesting
            var transition = Mix(((uint)previous * 0x9E3779B1u) ^ ((uint)value * 0x85EBCA77u));
            SetExtraFeature((Mix((uint)variable) & ~(StateSlotsPerVariable - 1)) | (transition & (StateSlotsPerVariable - 1)));
        }
    }

    /// <summary>The number of extra features a state variable can set: more transitions share them.</summary>
    private const uint StateSlotsPerVariable = 16;

    /// <summary>
    /// Records the value of a counter (an <c>int</c> local incremented by <c>x++</c>) as an extra feature, like the
    /// annotations of IJON: 1 to 8, then by powers of 2. A counter that counts the keywords of a sequence found so far
    /// shows the progress of an input, where the code that runs is the same for every keyword.
    /// </summary>
    /// <param name="value">The value of the counter after the increment.</param>
    /// <param name="variable">The id of the counter.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Counter(int value, int variable)
    {
        if (value <= 0 || CountersDisabled)
            return;

        var bucket = value <= 8 ? (uint)value : Math.Min(8u + (uint)BitOperations.Log2((uint)value - 1) - 2, StateSlotsPerVariable - 1);
        SetExtraFeature((Mix((uint)variable) & ~(StateSlotsPerVariable - 1)) | bucket);
    }

    // Experiment switch of the benchmark (bench/README.md), read in the agent
    private static readonly bool CountersDisabled = Environment.GetEnvironmentVariable("MEZIANTOU_FUZZ_COUNTERS") == "off";

    /// <summary><see cref="StateTransition"/> with the value first, the order of the stack for a local or a static field.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void StateTransitionTo(int value, int previous, int variable) => StateTransition(previous, value, variable);

    /// <summary>Sets an extra feature (see <see cref="SharedMemoryHeader.ExtraFeatureSize"/>). The hit count stays 1: only its presence counts.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void SetExtraFeature(uint hash)
    {
        FuzzRuntime.ExtraFeatures[hash & (uint)FuzzRuntime.ExtraFeatureMask] = 1;
        FuzzRuntime.ExtraFeaturesWritten = true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint Mix(uint hash)
    {
        hash ^= hash >> 16;
        hash *= 0x7FEB352Du;
        hash ^= hash >> 15;
        hash *= 0x846CA68Bu;
        hash ^= hash >> 16;
        return hash;
    }
}
