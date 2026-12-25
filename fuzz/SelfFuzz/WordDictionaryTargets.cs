using Meziantou.FuzzTesting;
using Meziantou.FuzzTesting.Engine.Mutations;

namespace SelfFuzz;

public static class WordDictionaryTargets
{
    /// <summary>An escaped word is read back, alone (the state of the fuzzer) and in a dictionary file.</summary>
    [FuzzTarget]
    [FuzzSeed(0, (byte)'"', (byte)'\\', (byte)'\n', (byte)'a', 0x7F, 0xFF)]
    public static void RoundTrip(byte[] word)
    {
        var escaped = WordDictionary.Escape(word);
        if (!WordDictionary.ParseWord(escaped).AsSpan().SequenceEqual(word))
            throw new InvalidOperationException("ParseWord doesn't return the word: " + escaped);

        // An empty value is not a valid entry
        if (word.Length > 0 && !WordDictionary.Parse("name=\"" + escaped + "\"").Single().AsSpan().SequenceEqual(word))
            throw new InvalidOperationException("Parse doesn't return the word: " + escaped);
    }

    /// <summary>A dictionary file is read, or rejected with a <see cref="FormatException"/>.</summary>
    [FuzzTarget(IgnoredExceptions = [typeof(FormatException)])]
    [FuzzSeed("# comment\nname=\"value\"\n\"\\x41\\\\\\\"\"\n")]
    [FuzzSeed("\"\\x4\"")]
    public static void Parse(string content) => WordDictionary.Parse(content);
}
