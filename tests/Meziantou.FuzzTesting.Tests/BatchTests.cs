using System.Numerics;
using Meziantou.FuzzTesting.Core;

namespace Meziantou.FuzzTesting.Tests;

public sealed class SharedMemoryBatchTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), "mzfz-test-" + Guid.NewGuid().ToString("N") + ".shm");

    public void Dispose() => File.Delete(_path);

    [Fact]
    public void Batch_AddAndRead()
    {
        // Count, then length + bytes for each input
        using var memory = SharedMemory.Create(_path, inputCapacity: 64, batchCapacity: 4 + (4 + 3) + (4 + 5));
        memory.ClearBatch();
        Assert.Equal(0, memory.BatchCount);
        Assert.True(memory.TryAddBatchInput("abc"u8));
        Assert.True(memory.TryAddBatchInput("hello"u8));
        Assert.False(memory.TryAddBatchInput("x"u8));
        Assert.Equal(2, memory.BatchCount);
        Assert.Equal("abc"u8.ToArray(), memory.GetBatchInput(0).ToArray());
        Assert.Equal("hello"u8.ToArray(), memory.GetBatchInput(1).ToArray());
        Assert.Throws<ArgumentOutOfRangeException>(() => { _ = memory.GetBatchInput(2); });

        memory.ClearBatch();
        Assert.Equal(0, memory.BatchCount);
        Assert.True(memory.TryAddBatchInput([]));
        Assert.Equal(1, memory.BatchCount);
        Assert.True(memory.GetBatchInput(0).IsEmpty);
    }

    [Fact]
    public void NoBatchRegion()
    {
        using var memory = SharedMemory.Create(_path, inputCapacity: 64);
        Assert.Equal(0, memory.BatchCount);
        Assert.True(memory.Virgin.IsEmpty);
        Assert.True(memory.OwnerLengths.IsEmpty);
        Assert.Throws<InvalidOperationException>(memory.ClearBatch);

        // Nothing to publish to
        memory.PublishFeatures([8], 1);
    }

    [Fact]
    public void PublishFeatures_KeepsTheSmallestLength()
    {
        using var memory = SharedMemory.Create(_path, inputCapacity: 64, coverageSize: 256, batchCapacity: 64);
        memory.PublishFeatures([(3 << 3) | 1, 5 << 3], 10);
        memory.PublishFeatures([(3 << 3) | 1], 4);
        memory.PublishFeatures([(3 << 3) | 1], 7);
        memory.PublishFeatures([6 << 3], 0);

        Assert.Equal(0b10, memory.Virgin[3]);
        Assert.Equal(1, memory.Virgin[5]);
        Assert.Equal(0, memory.Virgin[4]);
        Assert.Equal(5, memory.OwnerLengths[(3 << 3) | 1]);
        Assert.Equal(11, memory.OwnerLengths[5 << 3]);
        Assert.Equal(1, memory.OwnerLengths[6 << 3]);
        Assert.Equal(0, memory.OwnerLengths[4 << 3]);
    }
}

public sealed class CoverageTriageTests
{
    private static (byte[] Virgin, int[] Owners) CreateFeedback(int size, params (int Edge, byte Count, int Length)[] known)
    {
        var virgin = new byte[size];
        var owners = new int[size * 8];
        foreach (var (edge, count, length) in known)
        {
            var bit = CoverageTriage.BucketBits[count];
            virgin[edge] |= bit;
            owners[(edge << 3) | BitOperations.Log2(bit)] = length + 1;
        }

        return (virgin, owners);
    }

    [Fact]
    public void NewEdge_IsInteresting_AndTheMapIsKept()
    {
        var map = new byte[65536];
        map[100] = 1;
        map[40000] = 3;
        var (virgin, owners) = CreateFeedback(map.Length, (100, 1, 1));
        Assert.True(CoverageTriage.IsInterestingOrClear(map, virgin, owners, inputLength: 1));
        Assert.Equal(1, map[100]);
        Assert.Equal(3, map[40000]);
    }

    [Fact]
    public void NewBucket_IsInteresting()
    {
        var map = new byte[65536];
        map[100] = 2;
        var (virgin, owners) = CreateFeedback(map.Length, (100, 1, 1));
        Assert.True(CoverageTriage.IsInterestingOrClear(map, virgin, owners, inputLength: 1));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(4, true)]
    [InlineData(5, false)]
    [InlineData(6, false)]
    public void SmallerThanTheOwner_IsInteresting(int length, bool expected)
    {
        var map = new byte[65536];
        map[100] = 5;
        var (virgin, owners) = CreateFeedback(map.Length, (100, 5, 5));
        Assert.Equal(expected, CoverageTriage.IsInterestingOrClear(map, virgin, owners, length));
        Assert.Equal(expected ? 5 : 0, map[100]);
    }

    [Theory]
    [InlineData(65536, 10)]
    [InlineData(65536, 500)]
    [InlineData(65536, 20000)]
    [InlineData(100, 30)]
    public void KnownFeatures_ClearTheMap(int size, int edgeCount)
    {
        var random = new Random(42);
        var map = new byte[size];
        var known = new List<(int, byte, int)>();
        for (var i = 0; i < edgeCount; i++)
        {
            var edge = random.Next(size);
            var count = (byte)random.Next(1, 256);
            map[edge] = count;
            known.Add((edge, count, 1));
        }

        var (virgin, owners) = CreateFeedback(size, [.. known]);
        Assert.False(CoverageTriage.IsInterestingOrClear(map, virgin, owners, inputLength: 1));
        Assert.All(map, b => Assert.Equal(0, b));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(20000)] // More chunks than the triage remembers: the whole map is scanned
    public void KnownFeatures_CountTheHitEdges(int edgeCount)
    {
        var random = new Random(42);
        var map = new byte[65536];
        var edges = new HashSet<int>();
        while (edges.Count < edgeCount)
        {
            edges.Add(random.Next(map.Length));
        }

        foreach (var edge in edges)
        {
            map[edge] = (byte)random.Next(1, 256);
        }

        var (virgin, owners) = CreateFeedback(map.Length, [.. edges.Select(edge => (edge, map[edge], 1))]);
        var hits = new uint[map.Length];
        var first = edges.First();
        hits[first] = 5;
        Assert.False(CoverageTriage.IsInterestingOrClear(map, virgin, owners, inputLength: 1, hits));
        for (var i = 0; i < hits.Length; i++)
        {
            Assert.Equal(i == first ? 6u : edges.Contains(i) ? 1u : 0u, hits[i]);
        }
    }

    [Fact]
    public void InterestingInput_IsNotCounted()
    {
        // The engine processes it, and counts it
        var map = new byte[65536];
        map[100] = 1;
        map[200] = 1;
        var (virgin, owners) = CreateFeedback(map.Length, (100, 1, 1));
        var hits = new uint[map.Length];
        Assert.True(CoverageTriage.IsInterestingOrClear(map, virgin, owners, inputLength: 1, hits));
        Assert.All(hits, h => Assert.Equal(0u, h));
    }
}
