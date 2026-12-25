using Meziantou.FuzzTesting;
using Meziantou.FuzzTesting.Instrumentation;

namespace SelfFuzz;

public static class GlobTargets
{
    /// <summary>The matcher agrees with a simple one, without backtracking tricks.</summary>
    [FuzzTarget(MaxLength = 64)]
    [FuzzSeedSource(nameof(RandomInputs.Small), MemberType = typeof(RandomInputs))]
    public static void IsMatch(string value, string pattern)
    {
        var expected = IsMatchReference(value, pattern);
        if (Glob.IsMatch(value, pattern) != expected)
            throw new InvalidOperationException($"IsMatch(\"{value}\", \"{pattern}\") must be {expected}");
    }

    // matches[i]: the first i characters of the value match the part of the pattern read so far
    private static bool IsMatchReference(string value, string pattern)
    {
        var matches = new bool[value.Length + 1];
        matches[0] = true;
        foreach (var p in pattern)
        {
            var next = new bool[value.Length + 1];
            next[0] = p == '*' && matches[0];
            for (var i = 1; i <= value.Length; i++)
            {
                next[i] = p == '*'
                    ? matches[i] || next[i - 1]
                    : matches[i - 1] && (p == '?' || char.ToUpperInvariant(p) == char.ToUpperInvariant(value[i - 1]));
            }

            matches = next;
        }

        return matches[value.Length];
    }
}
