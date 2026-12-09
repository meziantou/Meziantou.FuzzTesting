using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using Meziantou.FuzzTesting.Core;

namespace Meziantou.FuzzTesting.Engine.Fuzzing;

/// <summary>
/// Tracks the coverage seen so far. Hit counts are bucketized (1, 2, 3, 4-7, 8-15, 16-31, 32-127, 128+) like AFL:
/// a feature is an (edge, bucket) pair, and an input is interesting when it hits a feature never seen before. The map
/// can end with extra features (state transitions, value profile, see <see cref="Runtime.SharedMemoryHeader.ExtraFeatureSize"/>):
/// they make an input interesting the same way, but are not counted as edges.
/// </summary>
public sealed class CoverageFeedback
{
    // For each edge, the buckets seen so far (one bit per bucket)
    private readonly byte[] _virgin;
    private readonly List<int> _features = [];

    public CoverageFeedback(int mapSize)
        : this(mapSize, mapSize)
    {
    }

    /// <param name="mapSize">Size of the map, extra features included.</param>
    /// <param name="edgeMapSize">Size of the edge map: the indexes from it to <paramref name="mapSize"/> are extra features.</param>
    public CoverageFeedback(int mapSize, int edgeMapSize)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(edgeMapSize, mapSize);
        _virgin = new byte[mapSize];
        EdgeMapSize = edgeMapSize;
    }

    /// <summary>Number of edges hit at least once.</summary>
    public int EdgeCount { get; private set; }

    /// <summary>Number of (edge, bucket) features seen.</summary>
    public int FeatureCount { get; private set; }

    /// <summary>Number of extra features seen (state transitions, value profile).</summary>
    public int ExtraFeatureCount { get; private set; }

    public int MapSize => _virgin.Length;

    /// <summary>Size of the edge map: the indexes from it are extra features.</summary>
    public int EdgeMapSize { get; }

    /// <summary>Returns the bucket bit (0-7) of a hit count, or -1 for 0.</summary>
    public static int GetBucket(byte hitCount) => hitCount == 0 ? -1 : BitOperations.Log2(CoverageTriage.BucketBits[hitCount]);

    /// <summary>Returns the features (edge * 8 + bucket) of a coverage map, sorted. The list is reused by the next call.</summary>
    public List<int> GetFeatures(ReadOnlySpan<byte> map)
    {
        _features.Clear();
        CollectFeatures(map, _features);
        return _features;
    }

    /// <summary>Returns <see langword="true"/> if <paramref name="features"/> contains a feature never seen. Doesn't update the state.</summary>
    public bool HasNewFeatures(List<int> features)
    {
        foreach (var feature in features)
        {
            if ((_virgin[feature >> 3] & (1 << (feature & 7))) == 0)
                return true;
        }

        return false;
    }

    /// <summary>Adds the features. Returns the number of new features.</summary>
    public int Add(List<int> features)
    {
        var count = 0;
        foreach (var feature in features)
        {
            var edge = feature >> 3;
            var bit = (byte)(1 << (feature & 7));
            var previous = _virgin[edge];
            if ((previous & bit) == 0)
            {
                _virgin[edge] = (byte)(previous | bit);
                count++;
                if (edge >= EdgeMapSize)
                {
                    ExtraFeatureCount++;
                    continue;
                }

                if (previous == 0)
                    EdgeCount++;

                FeatureCount++;
            }
        }

        return count;
    }

    /// <summary>Whether an input added so far hit the edge this number of times (the same bucket).</summary>
    public bool IsCovered(int edge, int hitCount) => (_virgin[edge] & (1 << GetBucket((byte)Math.Min(hitCount, 255)))) != 0;

    /// <summary>Returns the indices of the edges seen so far.</summary>
    public IEnumerable<int> GetCoveredEdges()
    {
        for (var i = 0; i < EdgeMapSize; i++)
        {
            if (_virgin[i] != 0)
                yield return i;
        }
    }

    /// <summary>
    /// Returns the features of a coverage map like <see cref="GetFeatures(ReadOnlySpan{byte})"/>, and sets the map to
    /// zero in the same pass: only the non-zero parts of the map are written.
    /// </summary>
    public List<int> GetFeaturesAndClear(Span<byte> map)
    {
        _features.Clear();
        CollectFeatures(map, _features, clear: true);
        return _features;
    }

    internal static void CollectFeatures(ReadOnlySpan<byte> map, List<int> features)
        => CollectFeatures(MemoryMarshal.CreateSpan(ref MemoryMarshal.GetReference(map), map.Length), features, clear: false);

    private static void CollectFeatures(Span<byte> map, List<int> features, bool clear)
    {
        // Most of the map is zero: skip 64 bytes at a time, and in a non-zero block, only visit the non-zero bytes
        const int ChunkSize = 64;
        var index = 0;
        ref var start = ref MemoryMarshal.GetReference(map);
        ref var lookup = ref MemoryMarshal.GetReference(CoverageTriage.BucketBits);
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

                AddFeatures(v0, index, ref lookup, features);
                AddFeatures(v1, index + 16, ref lookup, features);
                AddFeatures(v2, index + 32, ref lookup, features);
                AddFeatures(v3, index + 48, ref lookup, features);
                if (clear)
                {
                    Vector128<byte>.Zero.StoreUnsafe(ref start, (nuint)index);
                    Vector128<byte>.Zero.StoreUnsafe(ref start, (nuint)(index + 16));
                    Vector128<byte>.Zero.StoreUnsafe(ref start, (nuint)(index + 32));
                    Vector128<byte>.Zero.StoreUnsafe(ref start, (nuint)(index + 48));
                }
            }
        }

        for (; index < map.Length; index++)
        {
            var count = map[index];
            if (count != 0)
            {
                features.Add((index << 3) | BitOperations.Log2(Unsafe.Add(ref lookup, count)));
                if (clear)
                {
                    map[index] = 0;
                }
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AddFeatures(Vector128<byte> values, int offset, ref byte lookup, List<int> features)
    {
        if (values == Vector128<byte>.Zero)
            return;

        var mask = (~Vector128.Equals(values, Vector128<byte>.Zero)).ExtractMostSignificantBits();
        while (mask != 0)
        {
            var i = BitOperations.TrailingZeroCount(mask);
            mask &= mask - 1;
            features.Add(((offset + i) << 3) | BitOperations.Log2(Unsafe.Add(ref lookup, values.GetElement(i))));
        }
    }
}
