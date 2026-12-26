using System.Text.RegularExpressions;
using Meziantou.FuzzTesting;
using Meziantou.FuzzTesting.Runtime;

namespace SelfFuzz;

public static class RegexHookTargets
{
    // Longer than the timeout of the hooks (100 ms), so the hooks are the ones that reach theirs
    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(200);

    /// <summary>The hooks of the regular expressions do what the methods do.</summary>
    [FuzzTarget(MaxLength = 64)]
    [FuzzSeedSource(nameof(RandomInputs.Small), MemberType = typeof(RandomInputs))]
    [FuzzSeed("\0\0\0^[a-z]+(\\\\d{2,3}|x?)$\\ abc12")]
    [FuzzSeed("\u0001\0\u0001(?<name>a|b)*\\\\k<name>\\ xABab")]
    public static void Regexes(FuzzInput input)
    {
        // Without Compiled, which is slow and matches with the same code
        var options = (RegexOptions)(input.ReadUInt16() & 0x7FF) & ~RegexOptions.Compiled;
        var start = (int)input.ReadSByte();
        var pattern = input.ReadString();
        var s = input.ReadString(encoding: LosslessUtf8Encoding.Instance);
        if (RegexPatterns.HasHugeRepeatCount(pattern))
            return;

        Regex regex;
        try
        {
            regex = new Regex(pattern, options, Timeout);
            _ = regex.Count(s);
        }
        catch (Exception ex) when (ex is ArgumentException or RegexMatchTimeoutException or NotSupportedException or IndexOutOfRangeException)
        {
            // IndexOutOfRangeException is a bug of .NET: new Regex("[^", RegexOptions.ECMAScript)
            return;
        }

        HookAssert.Same("IsMatch", () => regex.IsMatch(s), site => CmpLog.RegexInstanceIsMatch(regex, s, site));
        HookAssert.Same("IsMatch", () => regex.IsMatch(s.AsSpan()), site => CmpLog.RegexInstanceIsMatchSpan(regex, s, site));
        HookAssert.Same("IsMatch", () => regex.IsMatch(s, start), site => CmpLog.RegexInstanceIsMatchStart(regex, s, start, site));
        HookAssert.Same("Match", () => Format(regex.Match(s)), site => Format(CmpLog.RegexInstanceMatch(regex, s, site)));
        HookAssert.Same("Match", () => Format(regex.Match(s, start)), site => Format(CmpLog.RegexInstanceMatchStart(regex, s, start, site)));
        HookAssert.Same("Count", () => regex.Count(s), site => CmpLog.RegexInstanceCount(regex, s, site));
        HookAssert.Same("Count", () => regex.Count(s.AsSpan()), site => CmpLog.RegexInstanceCountSpan(regex, s, site));
        HookAssert.Same("Matches", () => string.Join(' ', regex.Matches(s).Select(Format)), site => string.Join(' ', CmpLog.RegexInstanceMatches(regex, s, site).Select(Format)));
        HookAssert.Same("EnumerateMatches", () => Format(regex.EnumerateMatches(s)), site => Format(CmpLog.RegexInstanceEnumerateMatches(regex, s, site)));
        HookAssert.Same("IsMatch", () => Regex.IsMatch(s, pattern, options, Timeout), site => CmpLog.RegexIsMatchOptionsTimeout(s, pattern, options, Timeout, site));
        HookAssert.Same("Match", () => Format(Regex.Match(s, pattern, options, Timeout)), site => Format(CmpLog.RegexMatchOptionsTimeout(s, pattern, options, Timeout, site)));
    }

    private static string Format(Match match) => match.Success ? string.Join(',', match.Groups.Values.Select(g => $"{g.Name}={g.Success}:{g.Index}+{g.Length}")) : "none";

    private static string Format(Regex.ValueMatchEnumerator matches)
    {
        var result = "";
        foreach (var match in matches)
        {
            result += $"{match.Index}+{match.Length} ";
        }

        return result;
    }
}
