using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace Meziantou.FuzzTesting;

/// <summary>
/// UTF-8, except that the invalid bytes are decoded to unpaired surrogates instead of U+FFFD, so the text can be any
/// sequence of UTF-16 code units: a fuzz target can get an unpaired surrogate, like the code under test can from its callers.
/// Use it with <see cref="FuzzInput.ReadString"/> and <see cref="FuzzInput.ReadRemainingString"/>, or
/// <see cref="LosslessStringsAttribute"/> for the <c>string</c> parameters.
/// </summary>
/// <remarks>
/// <para>Valid UTF-8 decodes as usual. A surrogate encoded as three bytes (<c>ED A0..BF 80..BF</c>, as in WTF-8) decodes to
/// this surrogate. Every other invalid byte <c>b</c> decodes to one char, <c>U+DC00 | b</c>.</para>
/// <para><see cref="Encoding.GetBytes(string)"/> writes the unpaired surrogates as three bytes: decoding the result returns the same
/// text, so it can be used to write seeds. The bytes that are not valid UTF-8 are not restored: several inputs decode to the same text.</para>
/// </remarks>
public sealed class LosslessUtf8Encoding : Encoding
{
    private LosslessUtf8Encoding()
    {
    }

    public static LosslessUtf8Encoding Instance { get; } = new();

    public override string EncodingName => "Lossless UTF-8";

    public override string WebName => "utf-8";

    /// <summary>Decodes the bytes.</summary>
    [SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "Hides Encoding.GetString, an instance method")]
    public new string GetString(ReadOnlySpan<byte> bytes)
    {
        if (System.Text.Unicode.Utf8.IsValid(bytes))
            return UTF8.GetString(bytes);

        // At most one char per byte
        var buffer = ArrayPool<char>.Shared.Rent(bytes.Length);
        try
        {
            var length = Decode(bytes, buffer);
            return new string(buffer, 0, length);
        }
        finally
        {
            ArrayPool<char>.Shared.Return(buffer);
        }
    }

    public override string GetString(byte[] bytes, int index, int count)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        return GetString(bytes.AsSpan(index, count));
    }

    public override int GetCharCount(ReadOnlySpan<byte> bytes) => Decode(bytes, destination: default, countOnly: true);

    public override int GetCharCount(byte[] bytes, int index, int count)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        return GetCharCount(bytes.AsSpan(index, count));
    }

    public override int GetChars(ReadOnlySpan<byte> bytes, Span<char> chars) => Decode(bytes, chars);

    public override int GetChars(byte[] bytes, int byteIndex, int byteCount, char[] chars, int charIndex)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        ArgumentNullException.ThrowIfNull(chars);
        return GetChars(bytes.AsSpan(byteIndex, byteCount), chars.AsSpan(charIndex));
    }

    public override int GetByteCount(ReadOnlySpan<char> chars) => Encode(chars, destination: default, countOnly: true);

    public override int GetByteCount(char[] chars, int index, int count)
    {
        ArgumentNullException.ThrowIfNull(chars);
        return GetByteCount(chars.AsSpan(index, count));
    }

    public override int GetBytes(ReadOnlySpan<char> chars, Span<byte> bytes) => Encode(chars, bytes);

    public override int GetBytes(char[] chars, int charIndex, int charCount, byte[] bytes, int byteIndex)
    {
        ArgumentNullException.ThrowIfNull(chars);
        ArgumentNullException.ThrowIfNull(bytes);
        return GetBytes(chars.AsSpan(charIndex, charCount), bytes.AsSpan(byteIndex));
    }

    // The same value as UTF-8: FuzzInput.ReadString computes the number of bytes it reads at most from it, and both
    // decodings must read the same bytes
    public override int GetMaxByteCount(int charCount) => UTF8.GetMaxByteCount(charCount);

    public override int GetMaxCharCount(int byteCount) => UTF8.GetMaxCharCount(byteCount);

    /// <summary>Not supported: a text is decoded as a whole.</summary>
    public override Decoder GetDecoder() => throw new NotSupportedException("The lossless UTF-8 encoding decodes a text as a whole: it can't be used with a stream reader.");

    /// <summary>Not supported: a text is encoded as a whole.</summary>
    public override Encoder GetEncoder() => throw new NotSupportedException("The lossless UTF-8 encoding encodes a text as a whole: it can't be used with a stream writer.");

    /// <summary>Decodes the first character: one or two chars (<paramref name="low"/> is 0 when there is only one).</summary>
    private static void DecodeFirst(ReadOnlySpan<byte> bytes, out char high, out char low, out int consumed)
    {
        low = '\0';
        if (Rune.DecodeFromUtf8(bytes, out var rune, out consumed) is OperationStatus.Done)
        {
            if (rune.IsBmp)
            {
                high = (char)rune.Value;
            }
            else
            {
                Span<char> pair = stackalloc char[2];
                rune.EncodeToUtf16(pair);
                high = pair[0];
                low = pair[1];
            }
        }
        else if (bytes.Length >= 3 && bytes[0] is 0xED && bytes[1] is >= 0xA0 and <= 0xBF && bytes[2] is >= 0x80 and <= 0xBF)
        {
            high = (char)(0xD000 | ((bytes[1] & 0x3F) << 6) | (bytes[2] & 0x3F));
            consumed = 3;
        }
        else
        {
            high = (char)(0xDC00 | bytes[0]);
            consumed = 1;
        }
    }

    private static int Decode(ReadOnlySpan<byte> bytes, Span<char> destination, bool countOnly = false)
    {
        var length = 0;
        while (!bytes.IsEmpty)
        {
            DecodeFirst(bytes, out var high, out var low, out var consumed);
            var charCount = low == '\0' ? 1 : 2;
            if (!countOnly)
            {
                if (destination.Length - length < charCount)
                    throw new ArgumentException("The destination is too short.", nameof(destination));

                destination[length] = high;
                if (charCount == 2)
                {
                    destination[length + 1] = low;
                }
            }

            length += charCount;
            bytes = bytes[consumed..];
        }

        return length;
    }

    private static int Encode(ReadOnlySpan<char> chars, Span<byte> destination, bool countOnly = false)
    {
        Span<byte> buffer = stackalloc byte[4];
        var length = 0;
        while (!chars.IsEmpty)
        {
            int byteCount;
            if (Rune.DecodeFromUtf16(chars, out var rune, out var consumed) is OperationStatus.Done)
            {
                byteCount = rune.EncodeToUtf8(buffer);
            }
            else
            {
                // An unpaired surrogate
                var c = chars[0];
                consumed = 1;
                buffer[0] = 0xED;
                buffer[1] = (byte)(0x80 | ((c >> 6) & 0x3F));
                buffer[2] = (byte)(0x80 | (c & 0x3F));
                byteCount = 3;
            }

            if (!countOnly)
            {
                if (destination.Length - length < byteCount)
                    throw new ArgumentException("The destination is too short.", nameof(destination));

                buffer[..byteCount].CopyTo(destination[length..]);
            }

            length += byteCount;
            chars = chars[consumed..];
        }

        return length;
    }
}
