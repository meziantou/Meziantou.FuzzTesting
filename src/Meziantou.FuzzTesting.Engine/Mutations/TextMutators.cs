namespace Meziantou.FuzzTesting.Engine.Mutations;

/// <summary>
/// Helpers for the mutators of text inputs: lines and tokens. A byte-level mutation rarely keeps the structure of a
/// text format (a key and its section, a keyword between separators); these mutations work on whole lines and tokens.
/// </summary>
internal static class TextStructure
{
    /// <summary>Inputs longer than this are not split: the mutators would spend more time scanning than the target running.</summary>
    public const int MaxLength = 4096;

    /// <summary>The input looks like text: at least 90 % of its bytes are printable ASCII, whitespace or part of a UTF-8 sequence.</summary>
    public static bool IsText(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty || data.Length > MaxLength)
            return false;

        var binary = 0;
        foreach (var b in data)
        {
            if (b < 0x20 && b is not ((byte)'\n' or (byte)'\r' or (byte)'\t'))
            {
                binary++;
            }
            else if (b == 0x7F)
            {
                binary++;
            }
        }

        return binary * 10 <= data.Length;
    }

    /// <summary>The start of each line, and <c>data.Length</c> last: line <c>i</c> is <c>data[starts[i]..starts[i + 1]]</c>, its <c>'\n'</c> included.</summary>
    public static List<int> GetLineStarts(ReadOnlySpan<byte> data)
    {
        var starts = new List<int> { 0 };
        for (var i = 0; i < data.Length; i++)
        {
            if (data[i] == '\n' && i + 1 < data.Length)
            {
                starts.Add(i + 1);
            }
        }

        starts.Add(data.Length);
        return starts;
    }

    public static bool IsTokenByte(byte b) => b is (>= (byte)'a' and <= (byte)'z') or (>= (byte)'A' and <= (byte)'Z') or (>= (byte)'0' and <= (byte)'9') or (byte)'_' or >= 0x80;

    /// <summary>The tokens: maximal runs of letters, digits, <c>_</c> and non-ASCII bytes.</summary>
    public static List<(int Start, int Length)> GetTokens(ReadOnlySpan<byte> data)
    {
        var tokens = new List<(int, int)>();
        var start = -1;
        for (var i = 0; i <= data.Length; i++)
        {
            var isToken = i < data.Length && IsTokenByte(data[i]);
            if (isToken && start < 0)
            {
                start = i;
            }
            else if (!isToken && start >= 0)
            {
                tokens.Add((start, i - start));
                start = -1;
            }
        }

        return tokens;
    }

    /// <summary>A text entry of the corpus other than the input, or <see langword="null"/>.</summary>
    public static byte[]? PickTextDonor(MutationContext context)
    {
        var corpus = context.Corpus;
        if (corpus is null || corpus.Count < 2)
            return null;

        for (var attempt = 0; attempt < 4; attempt++)
        {
            var data = corpus.Entries[context.Next(corpus.Count)].Data;
            if (IsText(data))
                return data;
        }

        return null;
    }

    /// <summary>The separator between two tokens of the input: the first non-token byte after a token, or a space.</summary>
    public static byte PickSeparator(ReadOnlySpan<byte> data, List<(int Start, int Length)> tokens, MutationContext context)
    {
        if (tokens.Count > 0)
        {
            var (start, length) = tokens[context.Next(tokens.Count)];
            var end = start + length;
            if (end < data.Length)
                return data[end];

            if (start > 0)
                return data[start - 1];
        }

        return (byte)' ';
    }
}

/// <summary>
/// Inserts lines of another text entry of the corpus at a line boundary of the input, or replaces lines of the input
/// with them: the sections and keys of two inputs come together (cross-over at the level of lines, like Grimoire's
/// splicing of the generalized inputs).
/// </summary>
public sealed class SpliceLinesMutator : IMutator
{
    public string Name => "SpliceLines";

    public int Mutate(Span<byte> data, int size, int maxSize, MutationContext context)
    {
        if (!TextStructure.IsText(data[..size]))
            return -1;

        var donor = TextStructure.PickTextDonor(context);
        if (donor is null)
            return -1;

        var donorLines = TextStructure.GetLineStarts(donor);
        var donorLineCount = donorLines.Count - 1;
        var first = context.Next(donorLineCount);
        var count = Math.Min(context.Next(Math.Min(4, donorLineCount - first)) + 1, donorLineCount - first);
        var part = donor.AsSpan(donorLines[first], donorLines[first + count] - donorLines[first]);

        var lines = TextStructure.GetLineStarts(data[..size]);
        var lineCount = lines.Count - 1;
        var at = context.Next(lineCount + 1);
        var index = lines[at];

        // The inserted lines end with a new line, and start on a new line when the input doesn't end with one
        var needsLeadingNewLine = index == size && size > 0 && data[size - 1] != '\n';
        var needsTrailingNewLine = part.Length == 0 || part[^1] != '\n';
        var buffer = new byte[part.Length + (needsLeadingNewLine ? 1 : 0) + (needsTrailingNewLine && index < size ? 1 : 0)];
        var offset = 0;
        if (needsLeadingNewLine)
        {
            buffer[offset++] = (byte)'\n';
        }

        part.CopyTo(buffer.AsSpan(offset));
        offset += part.Length;
        if (needsTrailingNewLine && index < size)
        {
            buffer[offset] = (byte)'\n';
        }

        if (at < lineCount && context.Next(3) == 0)
        {
            // Replace lines of the input
            var replaced = Math.Min(context.Next(Math.Min(4, lineCount - at)) + 1, lineCount - at);
            return Mutators.Replace(data, size, maxSize, index, lines[at + replaced] - index, buffer);
        }

        return Mutators.Insert(data, size, maxSize, index, buffer);
    }
}

/// <summary>Duplicates, deletes or swaps lines of a text input.</summary>
public sealed class EditLinesMutator : IMutator
{
    public string Name => "EditLines";

    public int Mutate(Span<byte> data, int size, int maxSize, MutationContext context)
    {
        if (!TextStructure.IsText(data[..size]))
            return -1;

        var lines = TextStructure.GetLineStarts(data[..size]);
        var lineCount = lines.Count - 1;
        if (lineCount < 2)
            return -1;

        var line = context.Next(lineCount);
        var start = lines[line];
        var end = lines[line + 1];
        switch (context.Next(3))
        {
            case 0:
            {
                // Copy the line to another line boundary
                var copy = data[start..end].ToArray();
                if (copy[^1] != '\n')
                    return -1;

                return Mutators.Insert(data, size, maxSize, lines[context.Next(lineCount)], copy);
            }

            case 1:
                // Delete the line
                return Mutators.Replace(data, size, maxSize, start, end - start, []);

            default:
            {
                // Swap with another line (both end with a new line: not the last one)
                var other = context.Next(lineCount - 1);
                if (other >= line)
                {
                    other++;
                }

                if (line == lineCount - 1 || other == lineCount - 1)
                    return -1;

                var (a, b) = line < other ? (line, other) : (other, line);
                var first = data[lines[a]..lines[a + 1]].ToArray();
                var second = data[lines[b]..lines[b + 1]].ToArray();
                var middle = data[lines[a + 1]..lines[b]].ToArray();
                var offset = lines[a];
                second.CopyTo(data[offset..]);
                offset += second.Length;
                middle.CopyTo(data[offset..]);
                offset += middle.Length;
                first.CopyTo(data[offset..]);
                return size;
            }
        }
    }
}

/// <summary>
/// Replaces a token of a text input (a run of letters, digits and <c>_</c>) with a token of another text entry or a
/// dictionary word, inserts a word as a new token next to another, with the separator the input uses (a keyword
/// sequence grows by whole keywords), or inserts it right after a separator (an empty value gets one: <c>key=</c>).
/// </summary>
public sealed class TokensMutator : IMutator
{
    public string Name => "Tokens";

    public int Mutate(Span<byte> data, int size, int maxSize, MutationContext context)
    {
        if (size > 0 && !TextStructure.IsText(data[..size]))
            return -1;

        var tokens = TextStructure.GetTokens(data[..size]);
        var word = PickWord(context);
        if (word is null || word.Length == 0)
            return -1;

        if (tokens.Count > 0 && context.NextBool())
        {
            // Replace a token
            var (start, length) = tokens[context.Next(tokens.Count)];
            context.LastDictionaryWord = word;
            return Mutators.Replace(data, size, maxSize, start, length, word);
        }

        if (context.Next(3) == 0)
        {
            // Insert the word right after a separator that follows a token: fills an empty value ("key=" → "key=word")
            var candidates = 0;
            var chosen = -1;
            foreach (var (start, length) in tokens)
            {
                var end = start + length;
                if (end < size && !TextStructure.IsTokenByte(data[end]) && data[end] is not ((byte)'\n' or (byte)'\r') && context.Next(++candidates) == 0)
                {
                    chosen = end + 1;
                }
            }

            if (chosen >= 0)
            {
                context.LastDictionaryWord = word;
                return Mutators.Insert(data, size, maxSize, chosen, word);
            }
        }

        // Insert the word as a new token, before or after a token, with a separator
        var separator = TextStructure.PickSeparator(data[..size], tokens, context);
        byte[] inserted;
        int index;
        if (tokens.Count == 0)
        {
            index = size;
            inserted = word;
        }
        else
        {
            inserted = new byte[word.Length + 1];
            var (start, length) = tokens[context.Next(tokens.Count)];
            if (context.NextBool())
            {
                index = start + length;
                inserted[0] = separator;
                word.CopyTo(inserted.AsSpan(1));
            }
            else
            {
                index = start;
                word.CopyTo(inserted);
                inserted[^1] = separator;
            }
        }

        context.LastDictionaryWord = word;
        return Mutators.Insert(data, size, maxSize, index, inserted);
    }

    private static byte[]? PickWord(MutationContext context)
    {
        if (context.Next(3) == 0)
        {
            var donor = TextStructure.PickTextDonor(context);
            if (donor is not null)
            {
                var tokens = TextStructure.GetTokens(donor);
                if (tokens.Count > 0)
                {
                    var (start, length) = tokens[context.Next(tokens.Count)];
                    return donor.AsSpan(start, length).ToArray();
                }
            }
        }

        return context.PickWord();
    }
}
