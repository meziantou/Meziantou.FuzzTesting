using Meziantou.FuzzTesting.Engine.Fuzzing;

namespace Meziantou.FuzzTesting.Engine.Mutations;

/// <summary>State available to the mutators.</summary>
public sealed class MutationContext
{
    public MutationContext(Random random)
    {
        Random = random;
    }

    public Random Random { get; }

    /// <summary>The corpus, for cross-over.</summary>
    public Corpus? Corpus { get; set; }

    /// <summary>Words from the dictionary file given by the user.</summary>
    public WordDictionary ManualDictionary { get; } = new(maxCount: 100_000);

    /// <summary>Operands of comparisons recorded by the cmp log on recent executions (libFuzzer's "table of recent compares").</summary>
    public WordDictionary CmpDictionary { get; } = new(maxCount: CmpDictionaryCapacity);

    public const int CmpDictionaryCapacity = 1024;

    /// <summary>The string and UTF-8 literals of the instrumented assemblies (see <see cref="LiteralExtractor"/>).</summary>
    public WordDictionary LiteralDictionary { get; } = new(maxCount: LiteralDictionaryCapacity);

    public const int LiteralDictionaryCapacity = 8192;

    /// <summary>Words that produced new coverage when inserted.</summary>
    public WordDictionary PersistentAutoDictionary { get; } = new(maxCount: PersistentAutoDictionaryCapacity);

    public const int PersistentAutoDictionaryCapacity = 1024;

    /// <summary>The structure of the input being mutated, as recorded when the input was added to the corpus.</summary>
    public FuzzInputRead[]? ReadLog { get; set; }

    /// <summary><see langword="false"/> once the size of the input changed: the offsets of <see cref="ReadLog"/> are no longer valid.</summary>
    public bool IsReadLogValid { get; set; }

    /// <summary>The last dictionary word inserted by a mutator, to add it to the persistent dictionary if it finds new coverage.</summary>
    public byte[]? LastDictionaryWord { get; set; }

    public int Next(int maxExclusive) => maxExclusive <= 0 ? 0 : Random.Next(maxExclusive);

    public bool NextBool() => (Random.Next() & 1) == 0;

    public byte NextByte() => (byte)Random.Next(256);

    /// <summary>Picks a word from the non-empty dictionaries.</summary>
    public byte[]? PickWord()
    {
        var dictionaries = new List<WordDictionary>(4);
        if (ManualDictionary.Count > 0) dictionaries.Add(ManualDictionary);
        if (LiteralDictionary.Count > 0) dictionaries.Add(LiteralDictionary);
        if (CmpDictionary.Count > 0) dictionaries.Add(CmpDictionary);
        if (PersistentAutoDictionary.Count > 0) dictionaries.Add(PersistentAutoDictionary);
        if (dictionaries.Count == 0)
            return null;

        return dictionaries[Next(dictionaries.Count)].Pick(Random);
    }
}
