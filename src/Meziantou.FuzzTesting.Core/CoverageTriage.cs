using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Meziantou.FuzzTesting.Core;

/// <summary>
/// Decides in the agent whether an execution of a batch may be interesting for the engine, from the feedback the
/// engine publishes in the shared memory (see <see cref="SharedMemory.PublishFeatures"/>). Same rule as the engine: an
/// input is interesting when it hits a feature never seen, or a feature whose smallest corpus input is larger.
/// </summary>
public static class CoverageTriage
{
    private const int ChunkSize = 64;

    /// <summary>
    /// One execution of this many is counted in the edge hits (<see cref="SharedMemory.EdgeHits"/>): the rarity of the
    /// edges is relative, and counting every execution would slow the fast targets down.
    /// </summary>
    public const int EdgeHitSampleInterval = 16;

    /// <summary>The bucket bit of each hit count (1, 2, 3, 4-7, 8-15, 16-31, 32-127, 128+), 0 for 0. Same buckets as AFL.</summary>
    public static ReadOnlySpan<byte> BucketBits => BucketTable;

    private static readonly byte[] BucketTable = CreateBucketTable();

    [ThreadStatic]
    private static int[]? t_chunks;

    /// <summary>
    /// Returns <see langword="true"/> if the coverage map hits a feature that is not in <paramref name="virgin"/>, or whose
    /// smallest input (<paramref name="ownerLengths"/>, length + 1, 0 for none) is larger than <paramref name="inputLength"/>:
    /// the map is left unchanged. Otherwise, counts the hit edges in <paramref name="edgeHits"/> (when not empty), sets
    /// the map to zero (only its non-zero parts are written) and returns <see langword="false"/>.
    /// </summary>
    public static bool IsInterestingOrClear(Span<byte> map, ReadOnlySpan<byte> virgin, ReadOnlySpan<int> ownerLengths, int inputLength, Span<uint> edgeHits = default)
        => IsInterestingOrClear(map, virgin, ownerLengths, maxOwnerLengths: default, inputLength, edgeHits);

    /// <summary>
    /// Returns <see langword="true"/> if the coverage map hits a feature that is not in <paramref name="virgin"/>, or whose
    /// smallest input (<paramref name="ownerLengths"/>, length + 1, 0 for none) is larger than <paramref name="inputLength"/>:
    /// the map is left unchanged. Otherwise, counts the hit edges in <paramref name="edgeHits"/> (when not empty), sets
    /// the map to zero (only its non-zero parts are written) and returns <see langword="false"/>.
    /// </summary>
    /// <param name="map">The coverage map of the execution (edges, then extra features).</param>
    /// <param name="virgin">The buckets seen so far for each edge.</param>
    /// <param name="ownerLengths">For each feature, the length of its smallest input plus 1 (0: none).</param>
    /// <param name="maxOwnerLengths">
    /// For each edge, the largest of its <paramref name="ownerLengths"/> (see <see cref="SharedMemory.MaxOwnerLengths"/>), checked first: it is
    /// 16 times smaller, so it stays in the cache. Ignored when empty.
    /// </param>
    /// <param name="inputLength">The length of the input.</param>
    /// <param name="edgeHits">Receives the hit counts of the edges when the input is not interesting (ignored when empty).</param>
    public static bool IsInterestingOrClear(Span<byte> map, ReadOnlySpan<byte> virgin, ReadOnlySpan<int> ownerLengths, ReadOnlySpan<ushort> maxOwnerLengths, int inputLength, Span<uint> edgeHits = default)
    {
        if (!maxOwnerLengths.IsEmpty && maxOwnerLengths.Length < map.Length)
            throw new ArgumentException("The largest owner lengths are smaller than the coverage map", nameof(maxOwnerLengths));

        if (!edgeHits.IsEmpty && edgeHits.Length < map.Length)
            throw new ArgumentException("The edge hits are smaller than the coverage map", nameof(edgeHits));

        if (virgin.Length < map.Length || ownerLengths.Length < map.Length * 8)
            throw new ArgumentException("The feedback is smaller than the coverage map", virgin.Length < map.Length ? nameof(virgin) : nameof(ownerLengths));

        // The chunks with hits, to clear only them if nothing is interesting: an execution usually hits a small part of the map
        var chunks = GetChunkBuffer(map.Length / ChunkSize);
        var chunkCount = 0;
        ref var start = ref MemoryMarshal.GetReference(map);
        ref var lookup = ref MemoryMarshal.GetArrayDataReference(BucketTable);
        var index = 0;
        if (Vector128.IsHardwareAccelerated)
        {
            var end = map.Length - ChunkSize;
            for (; index <= end; index += ChunkSize)
            {
                var v0 = Vector128.LoadUnsafe(ref start, (nuint)index);
                var v1 = Vector128.LoadUnsafe(ref start, (nuint)(index + 16));
                var v2 = Vector128.LoadUnsafe(ref start, (nuint)(index + 32));
                var v3 = Vector128.LoadUnsafe(ref start, (nuint)(index + 48));
                if ((v0 | v1 | v2 | v3) == Vector128<byte>.Zero)
                    continue;

                if (IsInteresting(v0, index, ref lookup, virgin, ownerLengths, maxOwnerLengths, inputLength)
                    || IsInteresting(v1, index + 16, ref lookup, virgin, ownerLengths, maxOwnerLengths, inputLength)
                    || IsInteresting(v2, index + 32, ref lookup, virgin, ownerLengths, maxOwnerLengths, inputLength)
                    || IsInteresting(v3, index + 48, ref lookup, virgin, ownerLengths, maxOwnerLengths, inputLength))
                {
                    return true;
                }

                chunks[chunkCount++] = index;
            }
        }

        var tailStart = index;
        for (; index < map.Length; index++)
        {
            var count = map[index];
            if (count != 0 && IsInteresting(index, Unsafe.Add(ref lookup, count), virgin, ownerLengths, maxOwnerLengths, inputLength))
                return true;
        }

        // Clearing the whole map is faster when most of it was hit
        if (chunkCount > map.Length / ChunkSize / 2)
        {
            CountHits(map, 0, edgeHits);
            map.Clear();
            return false;
        }

        foreach (var chunk in chunks.AsSpan(0, chunkCount))
        {
            var slice = map.Slice(chunk, ChunkSize);
            CountHits(slice, chunk, edgeHits);
            slice.Clear();
        }

        CountHits(map[tailStart..], tailStart, edgeHits);
        map[tailStart..].Clear();
        return false;
    }

    private static int[] GetChunkBuffer(int count)
    {
        var buffer = t_chunks;
        if (buffer is null || buffer.Length < count)
        {
            buffer = new int[count];
            t_chunks = buffer;
        }

        return buffer;
    }

    /// <summary>Adds 1 to <paramref name="edgeHits"/> for each non-zero byte of <paramref name="map"/>, which starts at the edge <paramref name="offset"/>.</summary>
    public static void CountHits(ReadOnlySpan<byte> map, int offset, Span<uint> edgeHits)
    {
        if (edgeHits.IsEmpty)
            return;

        // Most of the map is zero: skip 16 bytes at a time
        var index = 0;
        ref var start = ref MemoryMarshal.GetReference(map);
        if (Vector128.IsHardwareAccelerated)
        {
            for (; index <= map.Length - 16; index += 16)
            {
                var values = Vector128.LoadUnsafe(ref start, (nuint)index);
                if (values == Vector128<byte>.Zero)
                    continue;

                var mask = (~Vector128.Equals(values, Vector128<byte>.Zero)).ExtractMostSignificantBits();
                while (mask != 0)
                {
                    var i = BitOperations.TrailingZeroCount(mask);
                    mask &= mask - 1;
                    Increment(ref edgeHits[offset + index + i]);
                }
            }
        }

        for (; index < map.Length; index++)
        {
            if (map[index] != 0)
                Increment(ref edgeHits[offset + index]);
        }

        static void Increment(ref uint hits)
        {
            if (hits != uint.MaxValue)
                hits++;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsInteresting(Vector128<byte> values, int offset, ref byte lookup, ReadOnlySpan<byte> virgin, ReadOnlySpan<int> ownerLengths, ReadOnlySpan<ushort> maxOwnerLengths, int inputLength)
    {
        if (values == Vector128<byte>.Zero)
            return false;

        var mask = (~Vector128.Equals(values, Vector128<byte>.Zero)).ExtractMostSignificantBits();
        while (mask != 0)
        {
            var i = BitOperations.TrailingZeroCount(mask);
            mask &= mask - 1;
            if (IsInteresting(offset + i, Unsafe.Add(ref lookup, values.GetElement(i)), virgin, ownerLengths, maxOwnerLengths, inputLength))
                return true;
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsInteresting(int edge, byte bucketBit, ReadOnlySpan<byte> virgin, ReadOnlySpan<int> ownerLengths, ReadOnlySpan<ushort> maxOwnerLengths, int inputLength)
    {
        if ((virgin[edge] & bucketBit) == 0)
            return true;

        // Not smaller than the largest owner of the edge (length + 1, 0 for none): not smaller than the owner of this feature
        if (!maxOwnerLengths.IsEmpty)
        {
            var max = maxOwnerLengths[edge];
            if (max is not 0 and not ushort.MaxValue && inputLength >= max - 1)
                return false;
        }

        // Length + 1, 0 for none: 0 - 1 is the largest unsigned value
        var owner = ownerLengths[(edge << 3) | BitOperations.Log2(bucketBit)];
        return (uint)inputLength < (uint)(owner - 1);
    }

    private static byte[] CreateBucketTable()
    {
        var table = new byte[256];
        for (var i = 1; i < 256; i++)
        {
            table[i] = i switch
            {
                1 => 1,
                2 => 2,
                3 => 4,
                <= 7 => 8,
                <= 15 => 16,
                <= 31 => 32,
                <= 127 => 64,
                _ => 128,
            };
        }

        return table;
    }
}
