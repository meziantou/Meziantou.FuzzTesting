using System.Text;
using Meziantou.FuzzTesting;

namespace Samples.Targets;

/// <summary>
/// Targets kept in a list, like the projects that also run them with libFuzzer (one entry point that selects the target
/// by name): a provider makes each of them a fuzz target, without a method per target.
/// </summary>
public static class ProviderTargets
{
    private static readonly List<(string Name, Action<ReadOnlySpan<byte>> Run, string[] Seeds, string[] Tokens)> All =
    [
        ("provided-header", ParseHeader, ["GET /index.html"], ["X-Admin: 1"]),
        ("provided-ignored", ParseNumber, ["42"], []),
    ];

    [FuzzTargetProvider]
    public static IEnumerable<FuzzTargetDefinition> Targets => All.Select(target => new FuzzTargetDefinition(target.Name, data => target.Run(data))
    {
        Seeds = target.Seeds.Select(Encoding.UTF8.GetBytes),
        Dictionary = target.Tokens.Select(Encoding.UTF8.GetBytes),
        IgnoredExceptions = target.Name == "provided-ignored" ? [typeof(FormatException), typeof(OverflowException)] : [],
    });

    /// <summary>Targets with typed parameters: a static method, and a lambda.</summary>
    [FuzzTargetProvider]
    public static IEnumerable<FuzzTargetDefinition> TypedTargets =>
    [
        new("typed-record", ReadRecord)
        {
            Seeds = [[0, 1, .. "a,b"u8]],

            // No coverage leads to the bytes of a surrogate: without this entry, finding the bug is a matter of luck
            Dictionary = [LosslessUtf8Encoding.Instance.GetBytes("\uD800")],
            MaxLength = 256,
        },
        new("typed-equations", (byte mode, string text) =>
        {
            // Like FuzzingTargets.StringEquations, with the text decoded before the target runs
            var parts = text.Split(':');
            if (parts.Length != 2 || parts[0].Length != 3 || parts[1].Length != 3)
                return;

            var (key, value) = (parts[0], parts[1]);
            if (mode * 3 == 'k' - 8 && key[0] + value[0] == 'k' + 'v' && key[0] - value[0] == 'k' - 'v' && (key[1] * 2) + value[1] == ('e' * 2) + 'a' && key[1] - value[1] == 'e' - 'a')
                throw new InvalidOperationException("Solved the equations");
        }),
    ];

    /// <summary>The bug needs an unpaired surrogate, which the default decoding of the strings can't produce.</summary>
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

    /// <summary>The bug needs a header of the dictionary after a request line like the seed.</summary>
    private static void ParseHeader(ReadOnlySpan<byte> data)
    {
        var text = Encoding.UTF8.GetString(data);
        if (text.StartsWith("GET /", StringComparison.Ordinal) && text.Contains("\nX-Admin: 1", StringComparison.Ordinal))
            throw new InvalidOperationException("Found the admin header");
    }

    /// <summary>Throws only exceptions the target ignores.</summary>
    private static void ParseNumber(ReadOnlySpan<byte> data) => _ = int.Parse(Encoding.UTF8.GetString(data), System.Globalization.CultureInfo.InvariantCulture);
}
