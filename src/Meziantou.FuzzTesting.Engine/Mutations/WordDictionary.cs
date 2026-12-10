using System.Globalization;
using System.Text;

namespace Meziantou.FuzzTesting.Engine.Mutations;

/// <summary>A set of byte sequences inserted by the dictionary mutators. When full, new words replace random ones.</summary>
public sealed class WordDictionary
{
    public const int MaxWordLength = Runtime.CmpLogEntry.MaxOperandLength;

    private readonly List<byte[]> _words = [];
    private readonly HashSet<string> _keys = new(StringComparer.Ordinal);
    private readonly int _maxCount;
    private int _replaceIndex;

    public WordDictionary(int maxCount)
    {
        _maxCount = maxCount;
    }

    public int Count => _words.Count;

    public IReadOnlyList<byte[]> Words => _words;

    /// <summary>Adds a word. Returns <see langword="false"/> if it is empty, too long or already present.</summary>
    public bool Add(ReadOnlySpan<byte> word)
    {
        if (word.IsEmpty || word.Length > MaxWordLength)
            return false;

        var key = Convert.ToBase64String(word);
        if (!_keys.Add(key))
            return false;

        if (_words.Count < _maxCount)
        {
            _words.Add(word.ToArray());
        }
        else
        {
            // Replace in round-robin, so recent words are kept
            var index = _replaceIndex++ % _maxCount;
            _keys.Remove(Convert.ToBase64String(_words[index]));
            _words[index] = word.ToArray();
        }

        return true;
    }

    public byte[]? Pick(Random random) => _words.Count == 0 ? null : _words[random.Next(_words.Count)];

    public void Clear()
    {
        _words.Clear();
        _keys.Clear();
    }

    /// <summary>
    /// Parses a dictionary in the AFL/libFuzzer format: one entry per line, <c>name="value"</c> or <c>"value"</c>,
    /// with <c>\\</c>, <c>\"</c> and <c>\xHH</c> escapes. Lines starting with <c>#</c> are comments.
    /// </summary>
    /// <exception cref="FormatException">A line is invalid.</exception>
    public static List<byte[]> Parse(string content)
    {
        var result = new List<byte[]>();
        var lineNumber = 0;
        foreach (var rawLine in content.Split('\n'))
        {
            lineNumber++;
            var line = rawLine.Trim();
            if (line.Length == 0 || line[0] == '#')
                continue;

            var start = line.IndexOf('"', StringComparison.Ordinal);
            if (start < 0 || line[^1] != '"' || start == line.Length - 1)
                throw new FormatException($"Invalid dictionary entry at line {lineNumber}: {line}");

            result.Add(Unescape(line[(start + 1)..^1], string.Create(CultureInfo.InvariantCulture, $"at line {lineNumber}")));
        }

        return result;
    }

    /// <summary>
    /// Formats a word as the value of a dictionary entry, without the quotes: the printable ASCII characters as they are,
    /// <c>\\</c>, <c>\"</c>, and <c>\xHH</c> for the other bytes. <see cref="ParseWord"/> reads it back.
    /// </summary>
    public static string Escape(ReadOnlySpan<byte> word)
    {
        var sb = new StringBuilder(word.Length);
        foreach (var b in word)
        {
            switch (b)
            {
                case (byte)'\\': sb.Append(@"\\"); break;
                case (byte)'"': sb.Append("\\\""); break;
                case >= 0x20 and < 0x7F: sb.Append((char)b); break;
                default: sb.Append(CultureInfo.InvariantCulture, $"\\x{b:X2}"); break;
            }
        }

        return sb.ToString();
    }

    /// <summary>Parses the value of a dictionary entry, without the quotes (see <see cref="Escape"/>).</summary>
    /// <exception cref="FormatException">The value has an invalid escape.</exception>
    public static byte[] ParseWord(string value) => Unescape(value, "in '" + value + "'");

    private static byte[] Unescape(string value, string location)
    {
        var bytes = new List<byte>(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c != '\\')
            {
                // A character outside the BMP is a surrogate pair: encode both chars together
                var length = char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]) ? 2 : 1;
                bytes.AddRange(Encoding.UTF8.GetBytes(value, i, length));
                i += length - 1;
                continue;
            }

            if (i + 1 >= value.Length)
                throw new FormatException($"Invalid escape {location}");

            var next = value[++i];
            switch (next)
            {
                case '\\': bytes.Add((byte)'\\'); break;
                case '"': bytes.Add((byte)'"'); break;
                case 'n': bytes.Add((byte)'\n'); break;
                case 'r': bytes.Add((byte)'\r'); break;
                case 't': bytes.Add((byte)'\t'); break;
                case 'x':
                    if (i + 2 >= value.Length || !byte.TryParse(value.AsSpan(i + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
                        throw new FormatException($"Invalid \\x escape {location}");

                    bytes.Add(b);
                    i += 2;
                    break;
                default:
                    throw new FormatException($"Invalid escape '\\{next}' {location}");
            }
        }

        return [.. bytes];
    }
}
