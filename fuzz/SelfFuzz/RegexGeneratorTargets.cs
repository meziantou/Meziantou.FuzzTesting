using System.Text.RegularExpressions;
using Meziantou.FuzzTesting;
using Meziantou.FuzzTesting.Runtime;

namespace SelfFuzz;

public static class RegexGeneratorTargets
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.IgnorePatternWhitespace | RegexOptions.ExplicitCapture;

    /// <summary>
    /// The generator runs in the hooks, inside the code of the user: it must not throw on a pattern that .NET accepts. The
    /// strings it returns are not checked, as they are approximate by design (see <see cref="RegexGenerator"/>).
    /// </summary>
    [FuzzTarget(MaxLength = 256)]
    [FuzzSeedSource(nameof(Patterns))]
    public static void Generate(int options, string pattern)
    {
        if (RegexPatterns.HasHugeRepeatCount(pattern))
            return;

        var regexOptions = (RegexOptions)options & Options;
        try
        {
            _ = new Regex(pattern, regexOptions, TimeSpan.FromSeconds(1));
        }
        catch (ArgumentException)
        {
            return;
        }

        RegexGenerator.Generate(pattern, regexOptions, minimal: true, new Random(1));
        RegexGenerator.Generate(pattern, regexOptions, minimal: false, new Random(1));
        RegexGenerator.GetLiterals(pattern, regexOptions);
    }

    private static IEnumerable<(string Name, byte[] Data)> Patterns()
    {
        string[] patterns = [@"^(GET|POST)\s+/\w*$", @"(?<year>\d{4})-(?<month>\d{2})\k<year>", @"[a-z-[aeiou]]+?(?=x)", @"(?i:a)\x41\u0042\p{Lu}(?#comment)", @"(a)(?(1)b|c)"];
        foreach (var pattern in patterns)
        {
            yield return (pattern, [0, 0, 0, 0, .. System.Text.Encoding.UTF8.GetBytes(pattern)]);
        }
    }
}
