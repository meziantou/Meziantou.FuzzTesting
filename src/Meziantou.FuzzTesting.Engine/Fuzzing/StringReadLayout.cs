using System.Buffers;
using System.Runtime.InteropServices;
using System.Text;

namespace Meziantou.FuzzTesting.Engine.Fuzzing;

/// <summary>The characters of a string read from the input, and the bytes each one comes from.</summary>
/// <param name="Text">The string, decoded like <c>FuzzInput.ReadString</c> and <c>FuzzInput.ReadRemainingString</c> do: as UTF-8, or with <see cref="LosslessUtf8Encoding"/> (see <see cref="FuzzInputRead.IsLosslessString"/>).</param>
/// <param name="ByteIndexes">For each character, the index in the read of the byte it comes from, or -1 if it doesn't come from exactly one byte.</param>
/// <param name="ByteRanges">
/// For each character, the bytes of the read it is decoded from (several for a multi-byte UTF-8 sequence, two for an escaped
/// backslash), or a start of -1 for the second half of a surrogate pair: the pair is decoded from the bytes of its first half.
/// </param>
internal sealed record StringReadLayout(string Text, int[] ByteIndexes, (int Start, int Length)[] ByteRanges)
{
    public static StringReadLayout Decode(ReadOnlySpan<byte> input, FuzzInputRead read)
    {
        var end = Math.Min(input.Length, read.Offset + read.Length);
        var bytes = read.Offset < end ? input[read.Offset..end] : [];

        // The bytes of the string, their index in the read (-1 for an escaped backslash: two bytes), and their start in the read
        var data = new List<byte>(bytes.Length);
        var sources = new List<int>(bytes.Length);
        var starts = new List<int>(bytes.Length + 1);
        for (var i = 0; i < bytes.Length; i++)
        {
            var current = bytes[i];
            if (read.Kind == FuzzInputReadKind.String && current == (byte)'\\' && i + 1 < bytes.Length)
            {
                if (bytes[i + 1] != (byte)'\\')
                    break; // End of the string

                data.Add(current);
                sources.Add(-1);
                starts.Add(i);
                i++;
                continue;
            }

            data.Add(current);
            sources.Add(i);
            starts.Add(i);
        }

        // The end of the last byte: the bytes of data[a..b] are the bytes starts[a]..starts[b] of the read
        starts.Add(data.Count == 0 ? 0 : starts[^1] + (sources[^1] < 0 ? 2 : 1));

        var text = new StringBuilder(data.Count);
        var indexes = new List<int>(data.Count);
        var ranges = new List<(int, int)>(data.Count);
        var span = CollectionsMarshal.AsSpan(data);
        Span<char> utf16 = stackalloc char[2];
        var position = 0;
        while (position < span.Length)
        {
            var status = Rune.DecodeFromUtf8(span[position..], out var rune, out var consumed);
            if (status != OperationStatus.Done && read.IsLosslessString)
            {
                // One char: for a surrogate encoded as three bytes, or for the first byte
                var invalid = span.Slice(position, Math.Min(3, span.Length - position));
                if (LosslessUtf8Encoding.Instance.GetCharCount(invalid) != 1)
                {
                    invalid = invalid[..1];
                }

                text.Append(LosslessUtf8Encoding.Instance.GetString(invalid));
                indexes.Add(invalid.Length == 1 ? sources[position] : -1);
                ranges.Add((starts[position], starts[position + invalid.Length] - starts[position]));
                position += invalid.Length;
                continue;
            }

            if (consumed <= 0)
                break;

            var byteIndex = consumed == 1 ? sources[position] : -1;
            if (status != OperationStatus.Done)
            {
                rune = Rune.ReplacementChar;
            }

            text.Append(utf16[..rune.EncodeToUtf16(utf16)]);
            for (var i = 0; i < rune.Utf16SequenceLength; i++)
            {
                indexes.Add(rune.Utf16SequenceLength == 1 ? byteIndex : -1);
                ranges.Add(i == 0 ? (starts[position], starts[position + consumed] - starts[position]) : (-1, 0));
            }

            position += consumed;
        }

        return new StringReadLayout(text.ToString(), [.. indexes], [.. ranges]);
    }
}
