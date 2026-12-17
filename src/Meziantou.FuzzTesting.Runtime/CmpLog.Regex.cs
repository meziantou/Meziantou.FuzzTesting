using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;

namespace Meziantou.FuzzTesting.Runtime;

// Wrappers for Regex. The operands of a regex test (the pattern and the input) are of no use to input-to-state: the
// wrappers generate inputs that flip the result, check them with the pattern (with a match timeout), and record each one as an edit of
// the input (a part of the input and its replacement, at most CmpLogEntry.MaxOperandLength bytes each), that input-to-state applies.
// They also record the literals of the pattern for the dictionary (DictionaryOnly entries), a few per call: a site keeps
// its last CmpLogHeader.DefaultHistoryLength entries, the literals must not push the edits out.
public static unsafe partial class CmpLog
{
    private const int MaxRegexCandidates = 2;
    private const int MinEditContextBytes = 4;
    private const int MaxRegexLiteralsPerCall = MaxDictionaryWordsPerCall;

    /// <summary>The dictionary words recorded by one call (the literals of a regex, the property names of a JSON type).</summary>
    internal const int MaxDictionaryWordsPerCall = 4;

    private const int MaxRegexCacheSize = 256;
    private static readonly TimeSpan RegexCandidateTimeout = TimeSpan.FromMilliseconds(100);

    private static readonly ConcurrentDictionary<(string Pattern, RegexOptions Options), Regex> RegexCache = new();
    private static readonly ConcurrentDictionary<(string Pattern, RegexOptions Options), byte> SlowRegexes = new();
    private static readonly ConcurrentDictionary<int, int> RegexLiteralPositions = new();

    public static bool RegexIsMatch(string input, string pattern, int site)
    {
        var result = Regex.IsMatch(input, pattern);
        RecordRegex(null, pattern, RegexOptions.None, input, result, site);
        return result;
    }

    public static bool RegexIsMatchOptions(string input, string pattern, RegexOptions options, int site)
    {
        var result = Regex.IsMatch(input, pattern, options);
        RecordRegex(null, pattern, options, input, result, site);
        return result;
    }

    public static bool RegexIsMatchOptionsTimeout(string input, string pattern, RegexOptions options, TimeSpan matchTimeout, int site)
    {
        var result = Regex.IsMatch(input, pattern, options, matchTimeout);
        RecordRegex(null, pattern, options, input, result, site);
        return result;
    }

    public static bool RegexIsMatchSpan(ReadOnlySpan<char> input, string pattern, int site)
    {
        var result = Regex.IsMatch(input, pattern);
        if (CanRecord(site))
        {
            RecordRegex(null, pattern, RegexOptions.None, input.ToString(), result, site);
        }

        return result;
    }

    public static bool RegexIsMatchSpanOptions(ReadOnlySpan<char> input, string pattern, RegexOptions options, int site)
    {
        var result = Regex.IsMatch(input, pattern, options);
        if (CanRecord(site))
        {
            RecordRegex(null, pattern, options, input.ToString(), result, site);
        }

        return result;
    }

    public static bool RegexIsMatchSpanOptionsTimeout(ReadOnlySpan<char> input, string pattern, RegexOptions options, TimeSpan matchTimeout, int site)
    {
        var result = Regex.IsMatch(input, pattern, options, matchTimeout);
        if (CanRecord(site))
        {
            RecordRegex(null, pattern, options, input.ToString(), result, site);
        }

        return result;
    }

    public static bool RegexInstanceIsMatch(Regex regex, string input, int site)
    {
        var result = regex.IsMatch(input);
        RecordRegex(regex, null, regex.Options, input, result, site);
        return result;
    }

    public static bool RegexInstanceIsMatchSpan(Regex regex, ReadOnlySpan<char> input, int site)
    {
        var result = regex.IsMatch(input);
        if (CanRecord(site))
        {
            RecordRegex(regex, null, regex.Options, input.ToString(), result, site);
        }

        return result;
    }

    public static Match RegexMatch(string input, string pattern, int site)
    {
        var result = Regex.Match(input, pattern);
        RecordRegex(null, pattern, RegexOptions.None, input, result.Success, site);
        return result;
    }

    public static Match RegexMatchOptions(string input, string pattern, RegexOptions options, int site)
    {
        var result = Regex.Match(input, pattern, options);
        RecordRegex(null, pattern, options, input, result.Success, site);
        return result;
    }

    public static Match RegexMatchOptionsTimeout(string input, string pattern, RegexOptions options, TimeSpan matchTimeout, int site)
    {
        var result = Regex.Match(input, pattern, options, matchTimeout);
        RecordRegex(null, pattern, options, input, result.Success, site);
        return result;
    }

    public static Match RegexInstanceMatch(Regex regex, string input, int site)
    {
        var result = regex.Match(input);
        RecordRegex(regex, null, regex.Options, input, result.Success, site);
        return result;
    }

    public static bool RegexInstanceIsMatchStart(Regex regex, string input, int startat, int site)
    {
        var result = regex.IsMatch(input, startat);
        RecordRegex(regex, null, regex.Options, input, result, site);
        return result;
    }

    public static Match RegexInstanceMatchStart(Regex regex, string input, int startat, int site)
    {
        var result = regex.Match(input, startat);
        RecordRegex(regex, null, regex.Options, input, result.Success, site);
        return result;
    }

    public static int RegexInstanceCount(Regex regex, string input, int site)
    {
        var result = regex.Count(input);
        RecordRegex(regex, null, regex.Options, input, result > 0, site);
        return result;
    }

    public static int RegexInstanceCountSpan(Regex regex, ReadOnlySpan<char> input, int site)
    {
        var result = regex.Count(input);
        if (CanRecord(site))
        {
            RecordRegex(regex, null, regex.Options, input.ToString(), result > 0, site);
        }

        return result;
    }

    public static int RegexCount(string input, string pattern, int site)
    {
        var result = Regex.Count(input, pattern);
        RecordRegex(null, pattern, RegexOptions.None, input, result > 0, site);
        return result;
    }

    public static int RegexCountOptions(string input, string pattern, RegexOptions options, int site)
    {
        var result = Regex.Count(input, pattern, options);
        RecordRegex(null, pattern, options, input, result > 0, site);
        return result;
    }

    public static MatchCollection RegexInstanceMatches(Regex regex, string input, int site)
    {
        var result = regex.Matches(input);
        if (CanRecord(site))
        {
            // The collection is lazy: test the regex once instead of evaluating all the matches
            RecordRegexSearch(regex.ToString(), regex.Options, input, site);
        }

        return result;
    }

    public static MatchCollection RegexMatches(string input, string pattern, int site) => RegexMatchesOptions(input, pattern, RegexOptions.None, site);

    public static MatchCollection RegexMatchesOptions(string input, string pattern, RegexOptions options, int site)
    {
        var result = Regex.Matches(input, pattern, options);
        if (CanRecord(site))
        {
            RecordRegexSearch(pattern, options, input, site);
        }

        return result;
    }

    public static Regex.ValueMatchEnumerator RegexInstanceEnumerateMatches(Regex regex, ReadOnlySpan<char> input, int site)
    {
        var result = regex.EnumerateMatches(input);
        if (CanRecord(site))
        {
            RecordRegexSearch(regex.ToString(), regex.Options, input.ToString(), site);
        }

        return result;
    }

    public static Regex.ValueMatchEnumerator RegexEnumerateMatches(ReadOnlySpan<char> input, string pattern, int site)
    {
        var result = Regex.EnumerateMatches(input, pattern);
        if (CanRecord(site))
        {
            RecordRegexSearch(pattern, RegexOptions.None, input.ToString(), site);
        }

        return result;
    }

    /// <summary>Records a lazy search (Matches, EnumerateMatches): the regex is tested once, with a match timeout.</summary>
    private static void RecordRegexSearch(string pattern, RegexOptions options, string input, int site)
    {
        try
        {
            var regex = GetRegex(pattern, options);
            if (TryIsMatch(regex, input) is { } isMatch)
            {
                RecordRegex(regex, pattern, options, input, isMatch, site);
            }
        }
        catch (Exception)
        {
        }
    }

    private static bool? TryIsMatch(Regex regex, ReadOnlySpan<char> input)
    {
        try
        {
            return regex.IsMatch(input);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static void RecordRegex(Regex? regex, string? pattern, RegexOptions options, string input, bool result, int site)
    {
        if (!CanRecord(site))
            return;

        try
        {
            pattern ??= regex!.ToString();
            RecordRegexLiterals(pattern, options, site);

            // The candidates are checked with a copy of the regex that has a match timeout, never with the regex of the
            // target: a regex without a timeout can be fast on the inputs of the target and backtrack for minutes on a
            // generated candidate ("^(?:a|aa)+a{40}$" on 41 'a' and a 'b'). A pattern that timed out is not checked again.
            if (SlowRegexes.ContainsKey((pattern, options)))
                return;

            var checker = GetRegex(pattern, options);
            var recorded = 0;
            foreach (var candidate in GetRegexCandidates(checker, pattern, options, input, result))
            {
                if (candidate == input || checker.IsMatch(candidate) == result)
                    continue;

                if (!TryGetEdit(input, candidate, out var from, out var to))
                    continue;

                String(from, to, site, CmpKind.RegexMatch, result);
                if (++recorded >= MaxRegexCandidates)
                    break;
            }
        }
        catch (RegexMatchTimeoutException)
        {
            if (SlowRegexes.Count >= MaxRegexCacheSize)
            {
                SlowRegexes.Clear();
            }

            SlowRegexes.TryAdd((pattern!, options), 0);
        }
        catch (Exception)
        {
            // Never change the behavior of the target: a candidate that can't be built or checked is skipped
        }
    }

    /// <summary>Records the next literals of the pattern (round-robin), so all of them reach the dictionary over a few calls.</summary>
    private static void RecordRegexLiterals(string pattern, RegexOptions options, int site)
    {
        var literals = RegexGenerator.GetLiterals(pattern, options);
        if (literals.Count == 0)
            return;

        var count = Math.Min(literals.Count, MaxRegexLiteralsPerCall);
        var start = 0;
        if (literals.Count > count)
        {
            start = RegexLiteralPositions.AddOrUpdate(site, static (_, state) => state.count, static (_, position, state) => (position + state.count) % state.total, (count, total: literals.Count)) - count;
            start = ((start % literals.Count) + literals.Count) % literals.Count;
        }

        for (var i = 0; i < count; i++)
        {
            RecordDictionaryWord(literals[(start + i) % literals.Count], site, CmpKind.RegexMatch);
        }
    }

    private static void RecordDictionaryWord(string word, int site, CmpKind kind) => DictionaryWord(word, site, kind);

    /// <summary>Records a word for the dictionary only (input-to-state ignores it).</summary>
    internal static void DictionaryWord(string word, int site, CmpKind kind)
    {
        var entry = Allocate(site);
        if (entry is null)
            return;

        entry->Site = site;
        entry->Kind = kind;
        entry->IntegerSize = 0;
        entry->Result = 0;
        entry->Flags = CmpLogFlags.String | CmpLogFlags.DictionaryOnly;
        entry->Length1 = 0;
        CopyString(word, entry->Operand2, out entry->Length2, ref entry->Flags, CmpLogFlags.Operand2Truncated);
    }

    private static Regex GetRegex(string pattern, RegexOptions options)
    {
        if (RegexCache.TryGetValue((pattern, options), out var regex))
            return regex;

        if (RegexCache.Count >= MaxRegexCacheSize)
        {
            RegexCache.Clear();
        }

        regex = new Regex(pattern, options & ~RegexOptions.Compiled, RegexCandidateTimeout);
        RegexCache[(pattern, options)] = regex;
        return regex;
    }

    private static IEnumerable<string> GetRegexCandidates(Regex regex, string pattern, RegexOptions options, string input, bool result)
    {
        if (!result)
        {
            // Make it match: a generated match, alone or next to the input (an unanchored pattern searches the input)
            foreach (var minimal in new[] { true, false })
            {
                var match = RegexGenerator.Generate(pattern, options, minimal, Random.Shared);
                if (match is null)
                    yield break;

                yield return match;
                yield return input + match;
                yield return match + input;
            }

            yield break;
        }

        // Make it fail: remove or change the part of the input that matches
        yield return "";
        var m = regex.Match(input);
        if (!m.Success)
            yield break;

        if (m.Length > 0)
        {
            yield return input.Remove(m.Index, m.Length);
            var c = input[m.Index];
            var replacement = char.IsLetterOrDigit(c) ? '-' : 'a';
            yield return string.Concat(input.AsSpan(0, m.Index), new ReadOnlySpan<char>(in replacement), input.AsSpan(m.Index + 1));
        }

        yield return input[..m.Index];
    }

    /// <summary>
    /// Returns the part of <paramref name="input"/> to replace by <paramref name="to"/> to get <paramref name="candidate"/>,
    /// with a few characters of context so the part can be found in the fuzz input.
    /// </summary>
    internal static bool TryGetEdit(string input, string candidate, out string from, out string to)
    {
        var prefix = input.AsSpan().CommonPrefixLength(candidate);
        var maxSuffix = Math.Min(input.Length, candidate.Length) - prefix;
        var suffix = 0;
        while (suffix < maxSuffix && input[input.Length - 1 - suffix] == candidate[candidate.Length - 1 - suffix])
            suffix++;

        // Don't split surrogate pairs
        if (prefix > 0 && prefix < input.Length && char.IsLowSurrogate(input[prefix]))
            prefix--;

        if (suffix > 0 && input.Length - suffix > 0 && char.IsLowSurrogate(input[input.Length - suffix]))
            suffix--;

        while (Encoding.UTF8.GetByteCount(input.AsSpan(prefix, input.Length - suffix - prefix)) < MinEditContextBytes && (prefix > 0 || suffix > 0))
        {
            if (prefix > 0)
            {
                prefix--;
            }
            else
            {
                suffix--;
            }
        }

        from = input[prefix..(input.Length - suffix)];
        to = candidate[prefix..(candidate.Length - suffix)];
        return Encoding.UTF8.GetByteCount(from) <= CmpLogEntry.MaxOperandLength && Encoding.UTF8.GetByteCount(to) <= CmpLogEntry.MaxOperandLength;
    }
}
