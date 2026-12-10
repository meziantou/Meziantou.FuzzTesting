using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Meziantou.FuzzTesting.Engine.Mutations;

namespace Meziantou.FuzzTesting.Engine.Fuzzing;

/// <summary>
/// What a run learned besides its corpus, saved in its output directory (<see cref="FileName"/>) when it stops and loaded
/// by the next run of the same target: the current maximum length of the mutations (<c>lim</c>), the operands of the
/// recent comparisons and the dictionary words that found new coverage. Without it, a run starts again from the length of
/// the largest corpus input, which takes minutes to grow back on a slow target, and from empty dictionaries. The words
/// are in the format of the dictionary files (<c>\xHH</c> escapes), so the file can be read and its words copied into a
/// <c>--dict</c> file.
/// </summary>
internal sealed class FuzzerState
{
    public const string FileName = "fuzzer-state.json";
    private const int CurrentVersion = 1;

    // The characters that JSON escapes by default for HTML (<, >, &, ', +) stay as they are: the file is read by people
    private static readonly JsonTypeInfo<FuzzerState> JsonTypeInfo = new FuzzerJsonContext(new System.Text.Json.JsonSerializerOptions
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    }).FuzzerState;

    public int Version { get; set; } = CurrentVersion;

    /// <summary>The full name of the target that saved the state: another target ignores it.</summary>
    public string Target { get; set; } = "";

    public int CurrentMaxLength { get; set; }

    /// <summary>The words of <see cref="MutationContext.CmpDictionary"/>.</summary>
    public List<string> CmpDictionary { get; set; } = [];

    /// <summary>The words of <see cref="MutationContext.PersistentAutoDictionary"/>.</summary>
    public List<string> AutoDictionary { get; set; } = [];

    public static FuzzerState Create(string target, int currentMaxLength, MutationContext context) => new()
    {
        Target = target,
        CurrentMaxLength = currentMaxLength,
        CmpDictionary = [.. context.CmpDictionary.Words.Select(word => WordDictionary.Escape(word))],
        AutoDictionary = [.. context.PersistentAutoDictionary.Words.Select(word => WordDictionary.Escape(word))],
    };

    /// <summary>
    /// The state of the workers of <see cref="FuzzerOptions.Jobs"/>: the largest length, and the words of all the workers
    /// in turn, up to the capacity of the dictionaries, so each worker keeps its share.
    /// </summary>
    public static FuzzerState Merge(IReadOnlyList<FuzzerState> states) => new()
    {
        Target = states[0].Target,
        CurrentMaxLength = states.Max(s => s.CurrentMaxLength),
        CmpDictionary = Interleave(states.Select(s => s.CmpDictionary), MutationContext.CmpDictionaryCapacity),
        AutoDictionary = Interleave(states.Select(s => s.AutoDictionary), MutationContext.PersistentAutoDictionaryCapacity),
    };

    /// <summary>
    /// Loads the state that a run of <paramref name="target"/> saved in <paramref name="path"/>. Returns
    /// <see langword="null"/> when there is none or it can't be used, and describes it (or why it is ignored) in
    /// <paramref name="description"/>.
    /// </summary>
    public static FuzzerState? Load(string path, string target, out string description)
    {
        try
        {
            if (!File.Exists(path))
            {
                description = "not found";
                return null;
            }

            var state = JsonSerializer.Deserialize(File.ReadAllText(path), JsonTypeInfo);
            if (state is null || state.Version != CurrentVersion)
            {
                description = "ignored: not a state of this version of the fuzzer";
                return null;
            }

            // A file edited by hand: "cmpDictionary": null is an empty dictionary
            state.CmpDictionary ??= [];
            state.AutoDictionary ??= [];
            if (!string.Equals(state.Target, target, StringComparison.Ordinal))
            {
                description = "ignored: saved by the target " + state.Target;
                return null;
            }

            // Fails on an invalid word, before any is used
            _ = state.GetWords(state.CmpDictionary);
            _ = state.GetWords(state.AutoDictionary);
            description = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"lim: {state.CurrentMaxLength}, {state.CmpDictionary.Count} comparison word(s), {state.AutoDictionary.Count} auto dictionary word(s)");
            return state;
        }
        catch (Exception ex) when (ex is JsonException or FormatException or IOException or UnauthorizedAccessException)
        {
            description = "ignored: " + ex.Message;
            return null;
        }
    }

    /// <summary>Adds the words of the state to the dictionaries of <paramref name="context"/>.</summary>
    public void Apply(MutationContext context)
    {
        foreach (var word in GetWords(CmpDictionary))
        {
            context.CmpDictionary.Add(word);
        }

        foreach (var word in GetWords(AutoDictionary))
        {
            context.PersistentAutoDictionary.Add(word);
        }
    }

    /// <summary>Writes the state to a temporary file, then replaces <paramref name="path"/>: a run that is killed while it saves keeps the previous state.</summary>
    /// <exception cref="IOException">The file can't be written.</exception>
    public void Save(string path)
    {
        var temporaryPath = path + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(this, JsonTypeInfo));
        File.Move(temporaryPath, path, overwrite: true);
    }

    private IEnumerable<byte[]> GetWords(List<string> words) => words.Select(WordDictionary.ParseWord).ToList();

    private static List<string> Interleave(IEnumerable<List<string>> lists, int capacity)
    {
        var all = lists.ToList();
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; result.Count < capacity && all.Any(list => i < list.Count); i++)
        {
            foreach (var list in all)
            {
                if (i < list.Count && result.Count < capacity && seen.Add(list[i]))
                {
                    result.Add(list[i]);
                }
            }
        }

        return result;
    }
}
