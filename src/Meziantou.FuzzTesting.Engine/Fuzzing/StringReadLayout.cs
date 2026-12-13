using System.Buffers;
using System.Runtime.InteropServices;
using System.Text;

namespace Meziantou.FuzzTesting.Engine.Fuzzing;

/// <summary>The characters of a string read from the input, and the byte each one comes from.</summary>
/// <param name="Text">The string, decoded like <c>FuzzInput.ReadString</c> and <c>FuzzInput.ReadRemainingString</c> do: as UTF-8, or with <see cref="LosslessUtf8Encoding"/> (see <see cref="FuzzInputRead.IsLosslessString"/>).</param>
/// <param name="ByteIndexes">For each character, the index in the read of the byte it comes from, or -1 if it doesn't come from exactly one byte.</param>
internal sealed record StringReadLayout(string Text, int[] ByteIndexes)
{
    public static StringReadLayout Decode(ReadOnlySpan<byte> input, FuzzInputRead read)
    {
        var end = Math.Min(input.Length, read.Offset + read.Length);
        var bytes = read.Offset < end ? input[read.Offset..end] : [];

        // The bytes of the string, and their index in the read (-1 for an escaped backslash: two bytes)
        var data = new List<byte>(bytes.Length);
        var sources = new List<int>(bytes.Length);
        for (var i = 0; i < bytes.Length; i++)
        {
            var current = bytes[i];
            if (read.Kind == FuzzInputReadKind.String && current == (byte)'\\' && i + 1 < bytes.Length)
            {
                if (bytes[i + 1] != (byte)'\\')
                    break; // End of the string

                data.Add(current);
                sources.Add(-1);
                i++;
                continue;
            }

            data.Add(current);
            sources.Add(i);
        }

        var text = new StringBuilder(data.Count);
        var indexes = new List<int>(data.Count);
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
            }

            position += consumed;
        }

        return new StringReadLayout(text.ToString(), [.. indexes]);
    }
}
