#pragma warning disable IDE0051 // Remove unused private members: the fuzzer calls the private targets
using Meziantou.FuzzTesting;

namespace Samples.Targets;

/// <summary>Targets with typed parameters, whose seeds and dictionary are computed by code. The methods don't need to be public.</summary>
public static class TypedTargets
{
    // A surrogate, which is not valid UTF-8. No coverage leads to its bytes: without this token, finding the bug is a matter of luck
    private static readonly string[] Tokens = [",", "\uD800"];

    /// <summary>The bug needs an unpaired surrogate, which the default decoding of the strings can't produce.</summary>
    [FuzzTarget("typed-record", MaxLength = 256)]
    [FuzzSeedSource(nameof(GetRecordSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    private static void ReadRecord(bool strict, byte chunks, [LosslessStrings] string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (i + 1 < text.Length && char.IsSurrogatePair(text[i], text[i + 1]))
            {
                i++;
            }
            else if (strict && chunks > 0 && char.IsHighSurrogate(text[i]))
            {
                throw new InvalidOperationException("Unpaired surrogate");
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetRecordSeeds()
    {
        foreach (byte chunks in new byte[] { 1, 16 })
        {
            yield return ("chunks of " + chunks, [0, chunks, .. "a,b"u8]);
        }
    }

    /// <summary>Like <see cref="FuzzingTargets"/>.StringEquations, with the text decoded before the target runs.</summary>
    [FuzzTarget("typed-equations")]
    private static void SolveEquations(byte mode, string text)
    {
        var parts = text.Split(':');
        if (parts.Length != 2 || parts[0].Length != 3 || parts[1].Length != 3)
            return;

        var (key, value) = (parts[0], parts[1]);
        if (mode * 3 == 'k' - 8 && key[0] + value[0] == 'k' + 'v' && key[0] - value[0] == 'k' - 'v' && (key[1] * 2) + value[1] == ('e' * 2) + 'a' && key[1] - value[1] == 'e' - 'a')
            throw new InvalidOperationException("Solved the equations");
    }

    /// <summary>The bug is reached by a computed seed, like <see cref="FuzzingTargets"/>.Seeded by a [FuzzSeed] value.</summary>
    [FuzzTarget("seed-source")]
    [FuzzSeedSource(nameof(SharedInputs.Seeds), MemberType = typeof(SharedInputs))]
    [FuzzDictionary(nameof(SharedInputs.BinaryTokens), MemberType = typeof(SharedInputs))]
    [FuzzDictionary(nameof(Tokens))]
    private static void ReadComputedSeed(ReadOnlySpan<byte> data)
    {
        if (data.SequenceEqual(SharedInputs.Seeds[1].Data.Span))
            throw new InvalidOperationException("Found the computed seed");
    }

    /// <summary>The target is valid, but can't be fuzzed: its seeds can't be computed.</summary>
    [FuzzTarget("throwing-seed-source")]
    [FuzzSeedSource(nameof(GetThrowingSeeds))]
    private static void ThrowingSeedSource(string text) => _ = text;

    private static IEnumerable<string> GetThrowingSeeds() => throw new InvalidOperationException("Cannot compute the seeds");
}

/// <summary>Inputs shared by several types.</summary>
internal static class SharedInputs
{
    public static IReadOnlyList<(string Name, ReadOnlyMemory<byte> Data)> Seeds { get; } =
    [
        ("empty", default),
        ("the bug", "SEED:c0mputed"u8.ToArray()),
    ];

    /// <summary>The comma is also a token of <see cref="TypedTargets"/>.</summary>
    public static byte[][] BinaryTokens => [[0xFF, 0xFE], [(byte)',']];
}
