#pragma warning disable IDE0051 // Remove unused private members: the targets and their seeds are found by reflection
namespace Meziantou.FuzzTesting.Xunit.Tests;

/// <summary>Private targets whose seeds are computed by code, with one bug brought back like those of <see cref="SampleTargets"/>.</summary>
public static class SeedSourceTargets
{
    private static int s_seedReads;

    /// <summary>How many times the seeds of the target <c>csv-writer</c> were computed.</summary>
    public static int SeedReads => Volatile.Read(ref s_seedReads);

    [FuzzTarget("csv-reader")]
    [FuzzSeed(0, (byte)'a', Name = "attribute")]
    [FuzzSeedSource(nameof(ReaderSeeds))]
    private static void Reader(byte separator, [LosslessStrings] string text)
    {
        if (separator == ',' && text == "a\uD800" && Environment.GetEnvironmentVariable(SampleTargets.ReintroduceBugsVariable) == "1")
            throw new InvalidOperationException("Invalid text");
    }

    private static IEnumerable<(string Name, ReadOnlyMemory<byte> Data)> ReaderSeeds =>
    [
        ("simple", ";a;b"u8.ToArray()),
        ("unpaired surrogate", (byte[])[(byte)',', .. LosslessUtf8Encoding.Instance.GetBytes("a\uD800")]),
    ];

    [FuzzTarget("csv-writer")]
    [FuzzSeedSource(nameof(GetWriterSeeds))]
    private static void Writer(string text) => _ = text;

    private static string[] GetWriterSeeds()
    {
        Interlocked.Increment(ref s_seedReads);
        return ["a", "b", "c"];
    }
}

/// <summary>Not run by a theory of the project.</summary>
public static class InvalidSeedSourceTargets
{
    [FuzzTarget, FuzzSeedSource("DoesNotExist")]
    private static void Missing(string text) => _ = text;
}
