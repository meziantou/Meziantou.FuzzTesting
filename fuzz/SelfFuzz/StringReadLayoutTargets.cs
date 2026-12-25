using Meziantou.FuzzTesting;
using Meziantou.FuzzTesting.Engine.Fuzzing;

namespace SelfFuzz;

public static class StringReadLayoutTargets
{
    /// <summary>
    /// The text is the one <see cref="FuzzInput"/> reads, and the bytes of a character are the ones it is decoded from: the
    /// ranges follow each other, and each one gives its character when it is read alone.
    /// </summary>
    [FuzzTarget(MaxLength = 256)]
    [FuzzSeedSource(nameof(RandomInputs.Small), MemberType = typeof(RandomInputs))]
    [FuzzSeed(0, 255, 1, (byte)'a', (byte)'\\', (byte)'\\', (byte)'b', (byte)'\\', 0, (byte)'c')]
    [FuzzSeed(1, 255, 0, 0xC3, 0xA9, 0xF0, 0x9F, 0x98, 0x80, 0xED, 0xA0, 0x80, 0xFF)]
    [FuzzSeed(3, 255, 0, 0xC3, 0xA9, 0xF0, 0x9F, 0x98, 0x80, 0xED, 0xA0, 0x80, 0xFF)]
    public static void Decode(FuzzInput input)
    {
        var flags = input.ReadByte();
        var isRemaining = (flags & 1) != 0;
        var encoding = (flags & 2) != 0 ? LosslessUtf8Encoding.Instance : null;
        var maxLength = (int)input.ReadByte();
        var offset = input.ReadByte() % 4;
        var data = input.ReadRemainingBytes();

        var source = new FuzzInput(data, trackReads: true);
        source.ReadBytes(offset);
        var expected = Read(source, isRemaining, maxLength, encoding);
        var read = source.Reads[^1];
        var layout = StringReadLayout.Decode(data, read);

        // The layout ignores the maximum length: it may have more characters
        var isWhole = isRemaining || expected.Length < maxLength - 1;
        if (isWhole ? layout.Text != expected : !layout.Text.StartsWith(expected, StringComparison.Ordinal))
            throw new InvalidOperationException($"The text is '{layout.Text}' instead of '{expected}'");

        if (layout.ByteIndexes.Length != layout.Text.Length || layout.ByteRanges.Length != layout.Text.Length)
            throw new InvalidOperationException("Each character must have an index and a range");

        var position = 0;
        for (var i = 0; i < layout.Text.Length; i++)
        {
            var (start, length) = layout.ByteRanges[i];
            var isPair = i + 1 < layout.Text.Length && layout.ByteRanges[i + 1].Start < 0;
            if (start != position || length <= 0 || start + length > read.Length)
                throw new InvalidOperationException($"The range of the character {i} is ({start}, {length}), after {position}");

            if (layout.ByteIndexes[i] >= 0 && (layout.ByteIndexes[i] != start || length != 1))
                throw new InvalidOperationException($"The byte of the character {i} is {layout.ByteIndexes[i]}, and its range is ({start}, {length})");

            var text = Read(new FuzzInput(data.AsMemory(read.Offset + start, length)), isRemaining, maxLength: 16, encoding);
            var characters = layout.Text.Substring(i, isPair ? 2 : 1);
            if (text != characters)
                throw new InvalidOperationException($"The bytes of the character {i} give '{text}' instead of '{characters}'");

            position += length;
            if (isPair)
            {
                i++;
            }
        }

        // Only the end of the string (two bytes) is not in a character
        if (read.Length - position is not 0 && (isRemaining || read.Length - position != 2))
            throw new InvalidOperationException($"The characters use {position} bytes of {read.Length}");
    }

    private static string Read(FuzzInput input, bool isRemaining, int maxLength, LosslessUtf8Encoding? encoding)
        => isRemaining ? input.ReadRemainingString(encoding) : input.ReadString(maxLength, encoding);
}
