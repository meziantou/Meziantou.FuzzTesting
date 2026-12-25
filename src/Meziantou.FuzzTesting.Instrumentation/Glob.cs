namespace Meziantou.FuzzTesting.Instrumentation;

/// <summary>Case-insensitive matching with <c>*</c> (any sequence) and <c>?</c> (any character).</summary>
public static class Glob
{
    public static bool IsMatch(string value, string pattern)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(pattern);
        return IsMatch(value.AsSpan(), pattern.AsSpan());
    }

    private static bool IsMatch(ReadOnlySpan<char> value, ReadOnlySpan<char> pattern)
    {
        int valueIndex = 0, patternIndex = 0, starIndex = -1, matchIndex = 0;
        while (valueIndex < value.Length)
        {
            // The wildcard first: the value may contain '*' too (an include pattern matched against the default excludes)
            if (patternIndex < pattern.Length && pattern[patternIndex] == '*')
            {
                starIndex = patternIndex++;
                matchIndex = valueIndex;
            }
            else if (patternIndex < pattern.Length && (pattern[patternIndex] == '?' || char.ToUpperInvariant(pattern[patternIndex]) == char.ToUpperInvariant(value[valueIndex])))
            {
                valueIndex++;
                patternIndex++;
            }
            else if (starIndex >= 0)
            {
                patternIndex = starIndex + 1;
                valueIndex = ++matchIndex;
            }
            else
            {
                return false;
            }
        }

        while (patternIndex < pattern.Length && pattern[patternIndex] == '*')
            patternIndex++;

        return patternIndex == pattern.Length;
    }
}
