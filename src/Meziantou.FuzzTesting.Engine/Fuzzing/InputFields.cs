using System.Buffers.Binary;

namespace Meziantou.FuzzTesting.Engine.Fuzzing;

/// <summary>An integer value read by the target, as recorded in the read log.</summary>
/// <param name="Index">The index of the read in the read log.</param>
/// <param name="Read">The read.</param>
/// <param name="Width">The width of the value in bits.</param>
/// <param name="Signed">Whether the value is signed.</param>
/// <param name="Value">The value read by the target (sign or zero extended to 64 bits).</param>
public sealed record InputField(int Index, FuzzInputRead Read, int Width, bool Signed, long Value)
{
    public bool IsRange => Read.Kind == FuzzInputReadKind.IntegerInRange;
}

/// <summary>Reads and writes the integer values read by the target, using the read log.</summary>
public static class InputFields
{
    /// <summary>Returns the integer values read by the target.</summary>
    public static List<InputField> GetIntegerFields(ReadOnlySpan<byte> input, IReadOnlyList<FuzzInputRead> reads)
    {
        var result = new List<InputField>();
        for (var i = 0; i < reads.Count; i++)
        {
            var read = reads[i];
            if (!TryGetIntegerType(read.Kind, out var width, out var signed))
                continue;

            result.Add(new InputField(i, read, width, signed, ReadValue(input, read)));
        }

        return result;
    }

    /// <summary>
    /// Returns the reads of the input as integer fields where possible, for the comparison-guided solver: the reads of
    /// enum values, choices and lengths are ranges (same encoding as <see cref="FuzzInputReadKind.IntegerInRange"/>),
    /// and the reads of bytes and strings are split into one read per byte, so the solver can change the bytes of
    /// <c>ReadOnlySpan&lt;byte&gt;</c> and <c>string</c> parameters. The bytes of strings are ASCII ranges [0, 127] (a
    /// change keeps the UTF-8 valid; the other bytes are left out), the escapes of variable-length reads are left out.
    /// The other reads are unchanged. The result can be used in place of the read log with <see cref="Apply"/>.
    /// </summary>
    public static List<FuzzInputRead> GetSolverReads(ReadOnlySpan<byte> input, IReadOnlyList<FuzzInputRead> reads)
    {
        var result = new List<FuzzInputRead>(reads.Count);
        foreach (var read in reads)
        {
            switch (read.Kind)
            {
                case FuzzInputReadKind.Enum or FuzzInputReadKind.Choice or FuzzInputReadKind.Length or FuzzInputReadKind.FlagsEnum:
                    result.Add(read with { Kind = FuzzInputReadKind.IntegerInRange });
                    break;

                case FuzzInputReadKind.Bytes or FuzzInputReadKind.RemainingBytes or FuzzInputReadKind.VariableLengthBytes or FuzzInputReadKind.String or FuzzInputReadKind.RemainingString:
                    var isString = read.Kind is FuzzInputReadKind.String or FuzzInputReadKind.RemainingString;
                    var isVariableLength = read.Kind is FuzzInputReadKind.VariableLengthBytes or FuzzInputReadKind.String;
                    var end = Math.Min(read.Offset + read.Length, input.Length);
                    for (var offset = read.Offset; offset < end; offset++)
                    {
                        var value = input[offset];
                        if (isVariableLength && value == (byte)'\\')
                        {
                            offset++; // An escaped backslash, or the end of the value
                            continue;
                        }

                        if (isString && value >= 0x80)
                            continue;

                        result.Add(isString
                            ? new FuzzInputRead(offset, 1, FuzzInputReadKind.IntegerInRange, 0, 127)
                            : new FuzzInputRead(offset, 1, FuzzInputReadKind.Byte));
                    }

                    break;

                default:
                    result.Add(read);
                    break;
            }
        }

        return result;
    }

    public static bool TryGetIntegerType(FuzzInputReadKind kind, out int width, out bool signed)
    {
        (width, signed) = kind switch
        {
            FuzzInputReadKind.SByte => (8, true),
            FuzzInputReadKind.Byte => (8, false),
            FuzzInputReadKind.Int16 => (16, true),
            FuzzInputReadKind.UInt16 or FuzzInputReadKind.Char => (16, false),
            FuzzInputReadKind.Int32 => (32, true),
            FuzzInputReadKind.UInt32 => (32, false),
            FuzzInputReadKind.Int64 => (64, true),
            FuzzInputReadKind.UInt64 => (64, false),
            FuzzInputReadKind.IntegerInRange => (64, true),
            _ => (0, false),
        };

        return width > 0;
    }

    /// <summary>The number of bytes the target reads for a value, when the input is long enough.</summary>
    public static int GetSize(FuzzInputRead read)
    {
        switch (read.Kind)
        {
            case FuzzInputReadKind.IntegerInRange or FuzzInputReadKind.Enum or FuzzInputReadKind.FlagsEnum or FuzzInputReadKind.Choice or FuzzInputReadKind.Length:
                var range = unchecked((ulong)(read.Maximum - read.Minimum));
                var byteCount = 0;
                for (var r = range; r != 0; r >>= 8)
                    byteCount++;

                return byteCount;

            case FuzzInputReadKind.Boolean:
                return 1;
            case FuzzInputReadKind.Half:
                return 2;
            case FuzzInputReadKind.Single:
                return 4;
            case FuzzInputReadKind.Double or FuzzInputReadKind.TimeSpan:
                return 8;
            case FuzzInputReadKind.DateTime:
                return 9;
            case FuzzInputReadKind.DateTimeOffset:
                return 10;
            case FuzzInputReadKind.Decimal:
                return 13;
            case FuzzInputReadKind.Int128 or FuzzInputReadKind.UInt128 or FuzzInputReadKind.Guid:
                return 16;
            default:
                return TryGetIntegerType(read.Kind, out var width, out _) ? width / 8 : read.Length;
        }
    }

    /// <summary>Returns the value the target reads (missing bytes read as zeros).</summary>
    public static long ReadValue(ReadOnlySpan<byte> input, FuzzInputRead read)
    {
        Span<byte> buffer = stackalloc byte[8];
        buffer.Clear();
        var available = Math.Clamp(Math.Min(read.Length, input.Length - read.Offset), 0, 8);
        input.Slice(Math.Min(read.Offset, input.Length), available).CopyTo(buffer);
        var raw = BinaryPrimitives.ReadUInt64LittleEndian(buffer);

        if (read.Kind == FuzzInputReadKind.IntegerInRange)
        {
            var range = unchecked((ulong)(read.Maximum - read.Minimum));
            if (range != ulong.MaxValue)
                raw %= range + 1;

            return unchecked(read.Minimum + (long)raw);
        }

        TryGetIntegerType(read.Kind, out var width, out var signed);
        return Extend(raw, width, signed);
    }

    /// <summary>Returns the bytes to write so the target reads <paramref name="value"/>, or <see langword="null"/> if it can't be read.</summary>
    public static byte[]? Encode(FuzzInputRead read, long value)
    {
        Span<byte> buffer = stackalloc byte[8];
        if (read.Kind == FuzzInputReadKind.IntegerInRange)
        {
            if (value < read.Minimum || value > read.Maximum)
                return null;

            BinaryPrimitives.WriteUInt64LittleEndian(buffer, unchecked((ulong)(value - read.Minimum)));
        }
        else
        {
            BinaryPrimitives.WriteInt64LittleEndian(buffer, value);
        }

        return buffer[..GetSize(read)].ToArray();
    }

    /// <summary>
    /// Returns a copy of the input where the reads in <paramref name="values"/> (by index in the read log) return the
    /// given values. Values read past the end of the input are appended; the reads before them that were cut by the end
    /// of the input are completed with zeros (so they keep their value), and the next reads are moved accordingly.
    /// </summary>
    public static byte[]? Apply(ReadOnlySpan<byte> input, IReadOnlyList<FuzzInputRead> reads, IReadOnlyDictionary<int, long> values)
    {
        var result = new List<byte>(input.Length + 16);
        var position = 0; // Position in the original input
        var last = values.Count == 0 ? -1 : values.Keys.Max();
        for (var i = 0; i <= last && i < reads.Count; i++)
        {
            var read = reads[i];
            byte[]? bytes;
            if (values.TryGetValue(i, out var value))
            {
                bytes = Encode(read, value);
                if (bytes is null || read.Offset < position)
                    return null;
            }
            else if (read.Offset >= position && read.Offset + read.Length >= input.Length && read.Length < GetSize(read))
            {
                // Cut by the end of the input: the value written after it would be read by this read
                bytes = new byte[GetSize(read)];
                input.Slice(Math.Min(read.Offset, input.Length), read.Length).CopyTo(bytes);
            }
            else
            {
                continue;
            }

            // Copy the input up to the read, then the new value in place of the bytes the target read
            var offset = Math.Min(read.Offset, input.Length);
            foreach (var b in input[position..offset])
                result.Add(b);

            result.AddRange(bytes);
            position = Math.Min(offset + read.Length, input.Length);
        }

        foreach (var b in input[position..])
            result.Add(b);

        return [.. result];
    }

    private static long Extend(ulong value, int width, bool signed)
    {
        if (width >= 64)
            return unchecked((long)value);

        var shift = 64 - width;
        return signed ? unchecked((long)(value << shift)) >> shift : unchecked((long)(value & ((1UL << width) - 1)));
    }
}
