using Meziantou.FuzzTesting.Engine.Fuzzing;

namespace Meziantou.FuzzTesting.Tests;

public sealed class CompactFeaturesTests
{
    [Theory]
    [InlineData(new int[0])]
    [InlineData(new[] { 0 })]
    [InlineData(new[] { 0, 127, 254, 382, 16_766, 33_150 })] // Differences of 127, 128, 16383 and 16384
    [InlineData(new[] { 5, 3, 3, 9 })]
    [InlineData(new[] { 0, int.MaxValue })]
    public void RoundTrips(int[] features)
    {
        var compact = new CompactFeatures(features);
        Assert.Equal(features.Length, compact.Count);
        Assert.Equal(features, compact.ToArray());
    }

    [Fact]
    public void CorpusEntry_KeepsCloseFeaturesInOneByteEach()
    {
        // The features of the corpus are most of the memory of the fuzzer: 4 bytes per feature took gigabytes with --jobs 10
        var features = Enumerable.Range(0, 10_000).Select(i => (i * 16) + (i % 8)).ToArray();
        var entry = new CorpusEntry([1], features);
        Assert.Equal(features.Length, entry.CompactFeatures.Size);
        Assert.Equal(features, entry.Features);
    }

    [Fact]
    public void UpdateRarity_UsesTheRarestEdgeOfTheFeatures()
    {
        var entry = new CorpusEntry([1], [(0 * 8) + 1, (2 * 8) + 7, 300 * 8]);
        var hits = new uint[301];
        Array.Fill(hits, 1u);
        hits[0] = 50;
        hits[2] = 20;
        hits[300] = 30;
        Corpus.UpdateRarity(entry, hits);
        Assert.Equal(20u, entry.RarestEdgeHits);
    }
}
