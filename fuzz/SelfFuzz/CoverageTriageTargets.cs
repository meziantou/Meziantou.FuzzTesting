using Meziantou.FuzzTesting;
using Meziantou.FuzzTesting.Core;

namespace SelfFuzz;

public static class CoverageTriageTargets
{
    private const int MaxHits = 100;

    /// <summary>
    /// The vectorized triage has the result of a simple loop on the edges: whether the input is interesting, and otherwise
    /// the edges it counts and the map it clears. An interesting input leaves the map as it was.
    /// </summary>
    [FuzzTarget(MaxLength = 1024)]
    [FuzzSeedSource(nameof(RandomInputs.Large), MemberType = typeof(RandomInputs))]
    [FuzzSeed(130, 0, 7, 3, 0, 1, 0, 1, 0)] // An edge in the tail of the map
    public static void IsInterestingOrClear(FuzzInput input)
    {
        // Not always a multiple of the size of the vectors
        var map = new byte[input.ReadUInt16() % 1024];
        var flags = input.ReadByte();
        var inputLength = ReadLength(input);
        var virgin = new byte[map.Length];
        var owners = new int[map.Length * 8];
        var expectedHits = new uint[map.Length];
        for (var i = 0; i < MaxHits && map.Length > 0 && !input.IsEmpty; i++)
        {
            var edge = input.ReadUInt16() % map.Length;
            var count = input.ReadByte();
            map[edge] = count;
            expectedHits[edge] = input.ReadBoolean() ? uint.MaxValue : count;

            // Most of the features are known: a single new one makes the input interesting
            if (count != 0 && input.ReadByte() != 0)
            {
                virgin[edge] |= (byte)(1 << GetBucket(count));
                owners[(edge * 8) + GetBucket(count)] = ReadLength(input) + 1;
            }
        }

        var maxOwners = (flags & 1) != 0 ? GetMaxOwners(owners) : [];
        var countHits = (flags & 2) != 0;
        var hits = countHits ? expectedHits.ToArray() : [];
        var expected = false;
        for (var edge = 0; edge < map.Length; edge++)
        {
            if (map[edge] != 0)
            {
                var bucket = GetBucket(map[edge]);
                var owner = owners[(edge * 8) + bucket];
                expected |= (virgin[edge] & (1 << bucket)) == 0 || (owner != 0 && inputLength < owner - 1);
            }
        }

        var expectedMap = expected ? map.ToArray() : new byte[map.Length];
        if (!expected)
        {
            for (var edge = 0; edge < map.Length; edge++)
            {
                if (map[edge] != 0 && expectedHits[edge] != uint.MaxValue)
                {
                    expectedHits[edge]++;
                }
            }
        }

        var actual = CoverageTriage.IsInterestingOrClear(map, virgin, owners, maxOwners, inputLength, hits);
        if (actual != expected)
            throw new InvalidOperationException($"Interesting: {actual} instead of {expected}");

        if (!map.AsSpan().SequenceEqual(expectedMap))
            throw new InvalidOperationException(expected ? "The map of an interesting input is changed" : "The map is not cleared");

        if (countHits && !hits.AsSpan().SequenceEqual(expectedHits))
            throw new InvalidOperationException("The hits are not counted");
    }

    // Around the largest length the feedback stores (16 bits) too
    private static int ReadLength(FuzzInput input)
    {
        var length = input.ReadByte();
        return length >= 0xF0 ? ushort.MaxValue - 0xF8 + length : length;
    }

    private static int GetBucket(byte count) => count switch
    {
        1 => 0,
        2 => 1,
        3 => 2,
        < 8 => 3,
        < 16 => 4,
        < 32 => 5,
        < 128 => 6,
        _ => 7,
    };

    // As the engine publishes them, see SharedMemory.PublishFeatures
    private static ushort[] GetMaxOwners(int[] owners)
        => [.. owners.Chunk(8).Select(lengths => (ushort)Math.Min(lengths.Max(), ushort.MaxValue))];
}
