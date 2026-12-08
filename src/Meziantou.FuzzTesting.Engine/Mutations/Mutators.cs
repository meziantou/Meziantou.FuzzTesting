using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Text;

namespace Meziantou.FuzzTesting.Engine.Mutations;

/// <summary>Mutates an input in place.</summary>
public interface IMutator
{
    string Name { get; }

    /// <summary>
    /// Mutates <c>data[..size]</c>. <paramref name="data"/> has room for <paramref name="maxSize"/> bytes.
    /// Returns the new size, or -1 when the mutator can't be applied.
    /// </summary>
    int Mutate(Span<byte> data, int size, int maxSize, MutationContext context);
}

/// <summary>The mutators of libFuzzer, plus structure-aware mutators using the read log.</summary>
public static class Mutators
{
    internal static readonly long[] InterestingValues =
    [
        0, 1, -1, 2, 16, 32, 64, 100, 127, 128, 255, 256, 512, 1000, 1024, 4096, 32767, 32768, 65535, 65536,
        -128, -129, -32768, -32769, int.MaxValue, int.MinValue, uint.MaxValue, long.MaxValue, long.MinValue,
    ];

    /// <summary>The mutators of text inputs (lines and tokens, see <see cref="TextStructure"/>).</summary>
    internal static bool IsTextMutator(IMutator mutator) => mutator is SpliceLinesMutator or EditLinesMutator or TokensMutator;

    /// <summary>
    /// <see cref="Default"/>, without the text mutators when the environment variable <c>MEZIANTOU_FUZZ_TEXT</c> is
    /// <c>off</c> (to measure them with the benchmark).
    /// </summary>
    internal static IReadOnlyList<IMutator> ForFuzzing => Environment.GetEnvironmentVariable("MEZIANTOU_FUZZ_TEXT") == "off" ? [.. Default.Where(m => !IsTextMutator(m))] : Default;

    public static IReadOnlyList<IMutator> Default { get; } =
    [
        new EraseBytesMutator(),
        new InsertByteMutator(),
        new InsertRepeatedBytesMutator(),
        new ChangeByteMutator(),
        new ChangeBitMutator(),
        new ShuffleBytesMutator(),
        new ChangeAsciiIntegerMutator(),
        new ChangeBinaryIntegerMutator(),
        new CopyPartMutator(),
        new CrossOverMutator(),
        new SpliceLinesMutator(),
        new EditLinesMutator(),
        new TokensMutator(),
        new DictionaryMutator("ManualDict", c => c.ManualDictionary),
        new DictionaryMutator("LitDict", c => c.LiteralDictionary),
        new DictionaryMutator("CmpDict", c => c.CmpDictionary),
        new DictionaryMutator("PersAutoDict", c => c.PersistentAutoDictionary),
        new TypedFieldMutator(),
    ];

    internal static int Insert(Span<byte> data, int size, int maxSize, int index, ReadOnlySpan<byte> bytes)
    {
        if (size + bytes.Length > maxSize)
            return -1;

        data[index..size].CopyTo(data[(index + bytes.Length)..]);
        bytes.CopyTo(data[index..]);
        return size + bytes.Length;
    }

    internal static int Replace(Span<byte> data, int size, int maxSize, int index, int length, ReadOnlySpan<byte> bytes)
    {
        var newSize = size - length + bytes.Length;
        if (newSize > maxSize)
            return -1;

        data[(index + length)..size].CopyTo(data[(index + bytes.Length)..]);
        bytes.CopyTo(data[index..]);
        return newSize;
    }
}

public sealed class EraseBytesMutator : IMutator
{
    public string Name => "EraseBytes";

    public int Mutate(Span<byte> data, int size, int maxSize, MutationContext context)
    {
        if (size <= 1)
            return -1;

        var count = context.Next(size / 2) + 1;
        var index = context.Next(size - count + 1);
        data[(index + count)..size].CopyTo(data[index..]);
        return size - count;
    }
}

public sealed class InsertByteMutator : IMutator
{
    public string Name => "InsertByte";

    public int Mutate(Span<byte> data, int size, int maxSize, MutationContext context)
    {
        if (size >= maxSize)
            return -1;

        return Mutators.Insert(data, size, maxSize, context.Next(size + 1), [context.NextByte()]);
    }
}

public sealed class InsertRepeatedBytesMutator : IMutator
{
    private const int MinBytes = 3;

    public string Name => "InsertRepeatedBytes";

    public int Mutate(Span<byte> data, int size, int maxSize, MutationContext context)
    {
        if (size + MinBytes >= maxSize)
            return -1;

        var maxBytes = Math.Min(maxSize - size, 128);
        var count = context.Next(maxBytes - MinBytes + 1) + MinBytes;
        var value = context.NextBool() ? context.NextByte() : context.NextBool() ? (byte)0 : (byte)255;
        var index = context.Next(size + 1);
        Span<byte> bytes = stackalloc byte[count];
        bytes.Fill(value);
        return Mutators.Insert(data, size, maxSize, index, bytes);
    }
}

public sealed class ChangeByteMutator : IMutator
{
    public string Name => "ChangeByte";

    public int Mutate(Span<byte> data, int size, int maxSize, MutationContext context)
    {
        if (size == 0)
            return -1;

        data[context.Next(size)] = context.NextByte();
        return size;
    }
}

public sealed class ChangeBitMutator : IMutator
{
    public string Name => "ChangeBit";

    public int Mutate(Span<byte> data, int size, int maxSize, MutationContext context)
    {
        if (size == 0)
            return -1;

        data[context.Next(size)] ^= (byte)(1 << context.Next(8));
        return size;
    }
}

public sealed class ShuffleBytesMutator : IMutator
{
    public string Name => "ShuffleBytes";

    public int Mutate(Span<byte> data, int size, int maxSize, MutationContext context)
    {
        if (size == 0)
            return -1;

        var count = context.Next(Math.Min(size, 8)) + 1;
        var index = context.Next(size - count + 1);
        context.Random.Shuffle(data.Slice(index, count));
        return size;
    }
}

/// <summary>Finds a number written in ASCII and changes it (+1, -1, /2, *2, random).</summary>
public sealed class ChangeAsciiIntegerMutator : IMutator
{
    public string Name => "ChangeASCIIInt";

    public int Mutate(Span<byte> data, int size, int maxSize, MutationContext context)
    {
        if (size == 0)
            return -1;

        var start = context.Next(size);
        while (start < size && !char.IsAsciiDigit((char)data[start]))
            start++;

        if (start == size)
            return -1;

        var end = start;
        while (end < size && end - start < 18 && char.IsAsciiDigit((char)data[end]))
            end++;

        var value = long.Parse(Encoding.ASCII.GetString(data[start..end]), CultureInfo.InvariantCulture);
        value = context.Next(5) switch
        {
            0 => value + 1,
            1 => value - 1,
            2 => value / 2,
            3 => value * 2,
            _ => context.Random.NextInt64(0, 1_000_000_000_000),
        };

        var text = Encoding.ASCII.GetBytes(value.ToString(CultureInfo.InvariantCulture));
        return Mutators.Replace(data, size, maxSize, start, end - start, text);
    }
}

/// <summary>Changes an integer stored in binary (1, 2, 4 or 8 bytes, either endianness).</summary>
public sealed class ChangeBinaryIntegerMutator : IMutator
{
    public string Name => "ChangeBinInt";

    public int Mutate(Span<byte> data, int size, int maxSize, MutationContext context)
    {
        var width = 1 << context.Next(4);
        if (size < width)
            return -1;

        var index = context.Next(size - width + 1);
        var slice = data.Slice(index, width);
        var bigEndian = context.NextBool();
        var value = Read(slice, bigEndian);
        value = context.Next(4) switch
        {
            0 => -value,
            1 => Mutators.InterestingValues[context.Next(Mutators.InterestingValues.Length)],
            _ => value + context.Next(21) - 10,
        };

        Write(slice, value, bigEndian);
        return size;
    }

    internal static long Read(ReadOnlySpan<byte> bytes, bool bigEndian)
    {
        return bytes.Length switch
        {
            1 => (sbyte)bytes[0],
            2 => bigEndian ? BinaryPrimitives.ReadInt16BigEndian(bytes) : BinaryPrimitives.ReadInt16LittleEndian(bytes),
            4 => bigEndian ? BinaryPrimitives.ReadInt32BigEndian(bytes) : BinaryPrimitives.ReadInt32LittleEndian(bytes),
            _ => bigEndian ? BinaryPrimitives.ReadInt64BigEndian(bytes) : BinaryPrimitives.ReadInt64LittleEndian(bytes),
        };
    }

    internal static void Write(Span<byte> bytes, long value, bool bigEndian)
    {
        switch (bytes.Length)
        {
            case 1: bytes[0] = (byte)value; break;
            case 2: if (bigEndian) BinaryPrimitives.WriteInt16BigEndian(bytes, (short)value); else BinaryPrimitives.WriteInt16LittleEndian(bytes, (short)value); break;
            case 4: if (bigEndian) BinaryPrimitives.WriteInt32BigEndian(bytes, (int)value); else BinaryPrimitives.WriteInt32LittleEndian(bytes, (int)value); break;
            default: if (bigEndian) BinaryPrimitives.WriteInt64BigEndian(bytes, value); else BinaryPrimitives.WriteInt64LittleEndian(bytes, value); break;
        }
    }
}

/// <summary>Copies a part of the input to another position, overwriting or inserting.</summary>
public sealed class CopyPartMutator : IMutator
{
    public string Name => "CopyPart";

    public int Mutate(Span<byte> data, int size, int maxSize, MutationContext context)
    {
        if (size == 0)
            return -1;

        var fromIndex = context.Next(size);
        var count = context.Next(size - fromIndex) + 1;
        var part = data.Slice(fromIndex, count).ToArray();
        if (context.NextBool() || size + count > maxSize)
        {
            var toIndex = context.Next(size - count + 1);
            part.CopyTo(data[toIndex..]);
            return size;
        }

        return Mutators.Insert(data, size, maxSize, context.Next(size + 1), part);
    }
}

/// <summary>Combines the input with another input of the corpus.</summary>
public sealed class CrossOverMutator : IMutator
{
    public string Name => "CrossOver";

    public int Mutate(Span<byte> data, int size, int maxSize, MutationContext context)
    {
        var corpus = context.Corpus;
        if (corpus is null || corpus.Count < 2)
            return -1;

        var other = corpus.Entries[context.Next(corpus.Count)].Data;
        if (other.Length == 0)
            return -1;

        switch (context.Next(3))
        {
            case 0:
                {
                    // Insert a part of the other input
                    var from = context.Next(other.Length);
                    var count = Math.Min(context.Next(other.Length - from) + 1, maxSize - size);
                    if (count <= 0)
                        return -1;

                    return Mutators.Insert(data, size, maxSize, context.Next(size + 1), other.AsSpan(from, count));
                }

            case 1:
                {
                    // Overwrite a part of the input with a part of the other input
                    if (size == 0)
                        return -1;

                    var from = context.Next(other.Length);
                    var count = Math.Min(context.Next(other.Length - from) + 1, size);
                    other.AsSpan(from, count).CopyTo(data[context.Next(size - count + 1)..]);
                    return size;
                }

            default:
                {
                    // First part of the input followed by the second part of the other input
                    var split = context.Next(size + 1);
                    var otherSplit = context.Next(other.Length);
                    var tail = other.AsSpan(otherSplit);
                    var newSize = Math.Min(split + tail.Length, maxSize);
                    tail[..(newSize - split)].CopyTo(data[split..]);
                    return newSize;
                }
        }
    }
}

/// <summary>Inserts or overwrites with a word from a dictionary.</summary>
public sealed class DictionaryMutator : IMutator
{
    private readonly Func<MutationContext, WordDictionary> _dictionary;

    public DictionaryMutator(string name, Func<MutationContext, WordDictionary> dictionary)
    {
        Name = name;
        _dictionary = dictionary;
    }

    public string Name { get; }

    public int Mutate(Span<byte> data, int size, int maxSize, MutationContext context)
    {
        var word = _dictionary(context).Pick(context.Random);
        if (word is null)
            return -1;

        context.LastDictionaryWord = word;
        if (context.NextBool() && size >= word.Length)
        {
            word.CopyTo(data[context.Next(size - word.Length + 1)..]);
            return size;
        }

        return Mutators.Insert(data, size, maxSize, context.Next(size + 1), word);
    }
}

/// <summary>
/// Uses the read log to mutate one value according to its type: integers get interesting values or small changes,
/// booleans are flipped, strings are replaced by dictionary words, ranges get a value within the range.
/// </summary>
public sealed class TypedFieldMutator : IMutator
{
    public string Name => "TypedField";

    public int Mutate(Span<byte> data, int size, int maxSize, MutationContext context)
    {
        var reads = context.ReadLog;
        if (!context.IsReadLogValid || reads is null || reads.Length == 0)
            return -1;

        var read = reads[context.Next(reads.Length)];
        if (read.Offset + read.Length > size)
            return -1;

        var field = data.Slice(read.Offset, read.Length);
        switch (read.Kind)
        {
            case FuzzInputReadKind.Boolean:
                if (read.Length == 0)
                    return -1;

                field[0] ^= 1;
                return size;

            case FuzzInputReadKind.SByte or FuzzInputReadKind.Byte or FuzzInputReadKind.Int16 or FuzzInputReadKind.UInt16 or FuzzInputReadKind.Int32
                or FuzzInputReadKind.UInt32 or FuzzInputReadKind.Int64 or FuzzInputReadKind.UInt64 or FuzzInputReadKind.Char:
                {
                    if (read.Length == 0)
                        return -1;

                    Span<byte> buffer = stackalloc byte[8];
                    buffer.Clear();
                    field.CopyTo(buffer);
                    var value = BinaryPrimitives.ReadInt64LittleEndian(buffer);
                    value = context.NextBool() ? Mutators.InterestingValues[context.Next(Mutators.InterestingValues.Length)] : value + context.Next(33) - 16;
                    BinaryPrimitives.WriteInt64LittleEndian(buffer, value);
                    buffer[..field.Length].CopyTo(field);
                    return size;
                }

            case FuzzInputReadKind.IntegerInRange or FuzzInputReadKind.Enum or FuzzInputReadKind.Choice or FuzzInputReadKind.Length:
                {
                    if (read.Length == 0)
                        return -1;

                    // The value is stored as an offset from the minimum, modulo the range
                    var range = unchecked((ulong)(read.Maximum - read.Minimum));
                    var offset = range == ulong.MaxValue ? (ulong)context.Random.NextInt64() : (ulong)context.Random.NextInt64((long)Math.Min(range, long.MaxValue - 1) + 1);
                    Span<byte> buffer = stackalloc byte[8];
                    BinaryPrimitives.WriteUInt64LittleEndian(buffer, offset);
                    buffer[..field.Length].CopyTo(field);
                    return size;
                }

            case FuzzInputReadKind.FlagsEnum:
                {
                    if (read.Length == 0)
                        return -1;

                    // The value is a bit mask (one bit per flag, Maximum = 2^n - 1 or -1 for 64 bits): toggle one flag, or pick a random combination
                    var bitCount = read.Maximum == -1 ? 64 : 64 - BitOperations.LeadingZeroCount((ulong)read.Maximum);
                    if (bitCount == 0)
                        return -1;

                    Span<byte> buffer = stackalloc byte[8];
                    buffer.Clear();
                    field.CopyTo(buffer);
                    var mask = BinaryPrimitives.ReadUInt64LittleEndian(buffer);
                    mask = context.NextBool() ? mask ^ (1UL << context.Next(bitCount)) : (ulong)context.Random.NextInt64();
                    BinaryPrimitives.WriteUInt64LittleEndian(buffer, mask);
                    buffer[..field.Length].CopyTo(field);
                    return size;
                }

            case FuzzInputReadKind.String or FuzzInputReadKind.VariableLengthBytes:
                {
                    var word = context.PickWord();
                    if (word is null)
                        return -1;

                    context.LastDictionaryWord = word;
                    // Terminate the string when other values follow, and sometimes at the end so values can be appended
                    var encoded = EncodeVariableLength(word, terminate: read.Offset + read.Length < size || context.NextBool());
                    return Mutators.Replace(data, size, maxSize, read.Offset, read.Length, encoded);
                }

            case FuzzInputReadKind.RemainingString or FuzzInputReadKind.RemainingBytes or FuzzInputReadKind.Bytes:
                {
                    var word = context.PickWord();
                    if (word is null)
                        return -1;

                    context.LastDictionaryWord = word;
                    if (read.Kind == FuzzInputReadKind.Bytes)
                    {
                        word.AsSpan(0, Math.Min(word.Length, field.Length)).CopyTo(field);
                        return size;
                    }

                    return Mutators.Replace(data, size, maxSize, read.Offset, read.Length, word);
                }

            default:
                return -1;
        }
    }

    /// <summary>Encodes bytes with the variable-length encoding of <see cref="FuzzInput"/>: <c>\</c> is escaped, <c>\</c> + another byte terminates.</summary>
    public static byte[] EncodeVariableLength(ReadOnlySpan<byte> value, bool terminate)
    {
        var result = new List<byte>(value.Length + 2);
        foreach (var b in value)
        {
            result.Add(b);
            if (b == (byte)'\\')
                result.Add((byte)'\\');
        }

        if (terminate)
        {
            result.Add((byte)'\\');
            result.Add(0);
        }

        return [.. result];
    }
}
