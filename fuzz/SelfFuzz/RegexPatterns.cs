using System.Globalization;
using System.Text.RegularExpressions;

namespace SelfFuzz;

internal static partial class RegexPatterns
{
    private const double MaxRepeatCount = 1_000_000;

    /// <summary>
    /// The constructor of <see cref="Regex"/> can create a string with all the characters of a repetition: it takes
    /// gigabytes for <c>a{700000000}</c>. The counts are multiplied, as the repetitions can be nested.
    /// </summary>
    public static bool HasHugeRepeatCount(string pattern)
    {
        var product = 1d;
        foreach (var match in RepeatCount.EnumerateMatches(pattern))
        {
            product *= Math.Max(1, double.Parse(pattern.AsSpan(match.Index + 1, match.Length - 1), CultureInfo.InvariantCulture));
        }

        return product > MaxRepeatCount;
    }

    /// <summary>The minimum count of <c>{n}</c>, <c>{n,}</c> and <c>{n,m}</c>.</summary>
    [GeneratedRegex(@"\{[0-9]+", RegexOptions.None, matchTimeoutMilliseconds: -1)]
    private static partial Regex RepeatCount { get; }
}
