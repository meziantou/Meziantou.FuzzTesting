namespace Meziantou.FuzzTesting.Xunit.Tests;

/// <summary>
/// Fuzz targets with two fixed bugs. Setting <see cref="ReintroduceBugsVariable"/> to <c>1</c> brings them back, so the
/// tests can check that the regressions catch them.
/// </summary>
public static class SampleTargets
{
    public const string ReintroduceBugsVariable = "MEZIANTOU_FUZZ_SAMPLE_BUGS";

    private const int MaxDepth = 100;

    private static bool BugsReintroduced => Environment.GetEnvironmentVariable(ReintroduceBugsVariable) == "1";

    [FuzzTarget(IgnoredExceptions = [typeof(FormatException)])]
    [FuzzSeed("42")]
    [FuzzSeed("-17", Name = "negative")]
    public static void ParseNumber(string text) => NumberParser.Parse(text);

    [FuzzTarget(IgnoredExceptions = [typeof(FormatException)], StackSizeKB = 256, MaxLength = 32 * 1024)]
    public static void ParseNested(ReadOnlySpan<byte> data) => ParseGroup(data, 0, depth: 0);

    /// <summary>
    /// A target with a name of its own: its inputs are still in the folders of the method,
    /// <c>Regressions/SampleTargets.ComputeChecksum</c> and <c>Corpus/SampleTargets.ComputeChecksum</c>.
    /// </summary>
    [FuzzTarget("Checksum")]
    [FuzzSeed("GET /\r\n\t\0")]
    public static int ComputeChecksum(ReadOnlySpan<byte> data)
    {
        var checksum = 0;
        foreach (var value in data)
        {
            checksum = unchecked((checksum * 31) + value);
        }

        return checksum;
    }

    private static int ParseGroup(ReadOnlySpan<byte> data, int index, int depth)
    {
        // Fixed bug: the depth was not limited, so deep inputs overflowed the stack
        if (depth > MaxDepth && !BugsReintroduced)
            throw new FormatException("Too deep");

        while (index < data.Length)
        {
            switch (data[index])
            {
                case (byte)'(':
                    index = ParseGroup(data, index + 1, depth + 1);
                    break;
                case (byte)')':
                    return index + 1;
                default:
                    index++;
                    break;
            }
        }

        return index;
    }

    private static class NumberParser
    {
        public static int Parse(string text)
        {
            if (text.Length == 0)
                throw new FormatException("Empty");

            var index = 0;
            var negative = false;
            if (text[0] == '-')
            {
                negative = true;
                index++;

                // Fixed bug: "-" alone read past the end of the string
                if (index == text.Length && !BugsReintroduced)
                    throw new FormatException("Sign without digits");

                _ = text[index];
            }

            var value = 0;
            for (; index < text.Length; index++)
            {
                var c = text[index];
                if (c is < '0' or > '9')
                    throw new FormatException("Not a digit");

                value = unchecked((value * 10) + (c - '0'));
            }

            return negative ? -value : value;
        }
    }
}
