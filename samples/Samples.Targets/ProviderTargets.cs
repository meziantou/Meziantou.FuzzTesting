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
