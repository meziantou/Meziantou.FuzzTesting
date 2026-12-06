using System.Numerics;
using System.Runtime.InteropServices;

namespace Meziantou.FuzzTesting.Engine.Fuzzing;

/// <summary>
/// Tracks the coverage seen so far. Hit counts are bucketized (1, 2, 3, 4-7, 8-15, 16-31, 32-127, 128+) like AFL:
/// a feature is an (edge, bucket) pair, and an input is interesting when it hits a feature never seen before.
/// </summary>
public sealed class CoverageFeedback
{
    private static readonly byte[] BucketLookup = CreateBucketLookup();

    // For each edge, the buckets seen so far (one bit per bucket)
    private readonly byte[] _virgin;
    private readonly List<int> _features = [];

    public CoverageFeedback(int mapSize)
    {
        _virgin = new byte[mapSize];
    }

    /// <summary>Number of edges hit at least once.</summary>
    public int EdgeCount { get; private set; }

    /// <summary>Number of (edge, bucket) features seen.</summary>
    public int FeatureCount { get; private set; }

    public int MapSize => _virgin.Length;

    /// <summary>Returns the bucket bit (0-7) of a hit count, or -1 for 0.</summary>
    public static int GetBucket(byte hitCount) => hitCount == 0 ? -1 : BitOperations.Log2(BucketLookup[hitCount]);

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
                if (previous == 0)
                    EdgeCount++;

                _virgin[edge] = (byte)(previous | bit);
                FeatureCount++;
                count++;
            }
        }

        return count;
    }

    /// <summary>Returns the indices of the edges seen so far.</summary>
    public IEnumerable<int> GetCoveredEdges()
    {
        for (var i = 0; i < _virgin.Length; i++)
        {
            if (_virgin[i] != 0)
                yield return i;
        }
    }

    internal static void CollectFeatures(ReadOnlySpan<byte> map, List<int> features)
    {
        var index = 0;
        if (Vector.IsHardwareAccelerated && map.Length >= Vector<byte>.Count)
        {
            var vectors = MemoryMarshal.Cast<byte, Vector<byte>>(map);
            for (var v = 0; v < vectors.Length; v++)
            {
                if (vectors[v] == Vector<byte>.Zero)
                    continue;

                var start = v * Vector<byte>.Count;
                for (var i = start; i < start + Vector<byte>.Count; i++)
                {
                    AddFeature(map, i, features);
                }
            }

            index = vectors.Length * Vector<byte>.Count;
        }

        for (; index < map.Length; index++)
        {
            AddFeature(map, index, features);
        }
    }

    private static void AddFeature(ReadOnlySpan<byte> map, int index, List<int> features)
    {
        var count = map[index];
        if (count != 0)
        {
            features.Add((index << 3) | BitOperations.Log2(BucketLookup[count]));
        }
    }

    private static byte[] CreateBucketLookup()
    {
        var lookup = new byte[256];
        for (var i = 1; i < 256; i++)
        {
            lookup[i] = i switch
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

        return lookup;
    }
}
