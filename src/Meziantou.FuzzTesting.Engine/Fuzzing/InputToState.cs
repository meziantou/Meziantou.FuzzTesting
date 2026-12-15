using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Meziantou.FuzzTesting.Engine.Mutations;
using Meziantou.FuzzTesting.Runtime;

namespace Meziantou.FuzzTesting.Engine.Fuzzing;

/// <summary>
/// Input-to-state correspondence (RedQueen): when an operand of a comparison comes from the input, replacing it by
/// the other operand makes the comparison go the other way. Operands are searched in the input (little/big endian,
/// ASCII decimal, raw bytes) and at the offsets of the values read by the target (read log). An integer operand is also
/// searched in the characters of the strings read by the target, and replaced by the encoding of the other one: a
/// character that is not ASCII is several bytes of UTF-8 (or of <see cref="LosslessUtf8Encoding"/> for a surrogate).
/// </summary>
public static class InputToState
{
    private const int MaxOccurrences = 4;
    private const int MaxSwitchCases = 16;

    /// <summary>Returns inputs to try, without duplicates nor the original input.</summary>
    public static List<byte[]> GetCandidates(ReadOnlySpan<byte> input, IReadOnlyList<CmpLogEntry> comparisons, IReadOnlyList<FuzzInputRead>? reads, int maxSize, int maxCandidates)
    {
        var generator = new Generator(input.ToArray(), reads ?? [], maxSize, maxCandidates);
        var seen = new HashSet<(CmpKind, byte, string, string)>();
        foreach (var comparison in comparisons)
        {
            if (generator.IsFull)
                break;

            if (comparison.Flags.HasFlag(CmpLogFlags.DictionaryOnly))
                continue;

            var operand1 = comparison.GetOperand1();
            var operand2 = comparison.GetOperand2();
            if (!seen.Add((comparison.Kind, comparison.IntegerSize, Convert.ToBase64String(operand1), Convert.ToBase64String(operand2))))
                continue;

            if (comparison.Kind == CmpKind.Switch)
            {
                var value = comparison.Integer1;
                var caseCount = Math.Min(comparison.Integer2, MaxSwitchCases);
                for (var i = 0; i < caseCount; i++)
                {
                    if (i != value)
                    {
                        generator.AddInteger(value, i, 4);
                    }
                }
            }
            else if (comparison.IntegerSize > 0)
            {
                var value1 = comparison.Integer1;
                var value2 = comparison.Integer2;
                if (value1 == value2 && comparison.Kind is CmpKind.Equal or CmpKind.NotEqual)
                    continue;

                var ordered = comparison.Kind is not (CmpKind.Equal or CmpKind.NotEqual or CmpKind.KeyLookup);
                AddIntegerTargets(generator, value1, value2, comparison.IntegerSize, ordered);
                AddIntegerTargets(generator, value2, value1, comparison.IntegerSize, ordered);
            }
            else
            {
                if (operand1.AsSpan().SequenceEqual(operand2))
                    continue;

                var isString = comparison.Flags.HasFlag(CmpLogFlags.String);
                generator.AddBytes(operand1, operand2, isString);
                generator.AddBytes(operand2, operand1, isString);
            }
        }

        return generator.Candidates;
    }

    private static void AddIntegerTargets(Generator generator, long from, long to, int size, bool ordered)
    {
        generator.AddInteger(from, to, size);
        if (ordered)
        {
            generator.AddInteger(from, unchecked(to + 1), size);
            generator.AddInteger(from, unchecked(to - 1), size);
        }
    }

    private sealed class Generator
    {
        private readonly byte[] _input;
        private readonly IReadOnlyList<FuzzInputRead> _reads;
        private readonly int _maxSize;
        private readonly int _maxCandidates;
        private readonly HashSet<ulong> _hashes = [];
        private readonly Dictionary<int, StringReadLayout> _layouts = [];

        public Generator(byte[] input, IReadOnlyList<FuzzInputRead> reads, int maxSize, int maxCandidates)
        {
            _input = input;
            _reads = reads;
            _maxSize = maxSize;
            _maxCandidates = maxCandidates;
            _hashes.Add(Hash(input));
        }

        public List<byte[]> Candidates { get; } = [];

        public bool IsFull => Candidates.Count >= _maxCandidates;

        public void AddInteger(long from, long to, int size)
        {
            Span<byte> fromBytes = stackalloc byte[8];
            Span<byte> toBytes = stackalloc byte[8];
            for (var width = 1; width <= size && width <= 8; width *= 2)
            {
                if (!Fits(from, width) || !Fits(to, width))
                    continue;

                BinaryPrimitives.WriteInt64LittleEndian(fromBytes, from);
                BinaryPrimitives.WriteInt64LittleEndian(toBytes, to);
                ReplaceAll(fromBytes[..width], toBytes[..width]);

                if (width > 1)
                {
                    fromBytes[..width].Reverse();
                    toBytes[..width].Reverse();
                    ReplaceAll(fromBytes[..width], toBytes[..width]);
                }
            }

            // ASCII decimal
            ReplaceAll(Encoding.ASCII.GetBytes(from.ToString(CultureInfo.InvariantCulture)), Encoding.ASCII.GetBytes(to.ToString(CultureInfo.InvariantCulture)));

            AddCharacter(from, to);

            // Values read by the target, including values read past the end of the input (zeros)
            foreach (var read in _reads)
            {
                var readSize = GetIntegerSize(read.Kind);
                if (readSize == 0 || read.Offset > _input.Length)
                    continue;

                if (read.Kind == FuzzInputReadKind.IntegerInRange)
                {
                    AddRange(read, from, to);
                    continue;
                }

                var current = ReadValue(read.Offset, Math.Min(read.Length, readSize));
                if (!SameValue(current, from, readSize) || !Fits(to, readSize))
                    continue;

                BinaryPrimitives.WriteInt64LittleEndian(toBytes, to);
                Splice(read.Offset, read.Length, toBytes[..readSize]);
            }
        }

        public void AddBytes(byte[] from, byte[] to, bool isString)
        {
            if (from.Length > 0)
            {
                ReplaceAll(from, to);
                if (isString)
                {
                    // The name of an XML element is in its start and end tags: replacing only one is invalid
                    ReplaceTogether(from, to);

                    // The value may be read with FuzzInput.ReadString: terminate it, so the next values are read from the rest
                    ReplaceAll(from, [.. TypedFieldMutator.EncodeVariableLength(to, terminate: true)]);
                }

                return;
            }

            // The input-side operand is empty: the value was not in the input yet. Insert it where the target read
            // nothing. A variable-length value (FuzzInput.ReadString) read just before may have consumed the end of
            // the input: also try with a terminator before the inserted value.
            byte[] terminator = [(byte)'\\', 0];
            Splice(_input.Length, 0, to);
            Splice(_input.Length, 0, [.. terminator, .. to]);
            foreach (var read in _reads)
            {
                if (read.Length == 0 && read.Kind is FuzzInputReadKind.String or FuzzInputReadKind.RemainingString or FuzzInputReadKind.RemainingBytes or FuzzInputReadKind.VariableLengthBytes or FuzzInputReadKind.Bytes)
                {
                    var value = isString && read.Kind is FuzzInputReadKind.String or FuzzInputReadKind.VariableLengthBytes ? TypedFieldMutator.EncodeVariableLength(to, terminate: true) : to;
                    Splice(read.Offset, 0, value);
                    Splice(read.Offset, 0, [.. terminator, .. value]);
                }
            }
        }

        /// <summary>
        /// The characters equal to <paramref name="from"/> in the strings read by the target are replaced by the bytes of
        /// <paramref name="to"/>: a comparison with a character that is not ASCII (<c>c == 'é'</c>) needs several bytes, which
        /// the replacement of one byte can't give.
        /// </summary>
        private void AddCharacter(long from, long to)
        {
            if (from is < 0 or > char.MaxValue || to is < 0 or > char.MaxValue || from == to)
                return;

            for (var readIndex = 0; readIndex < _reads.Count && !IsFull; readIndex++)
            {
                var read = _reads[readIndex];
                if (read.Kind is not (FuzzInputReadKind.String or FuzzInputReadKind.RemainingString) || read.Length == 0 || read.Offset >= _input.Length)
                    continue;

                var replacement = ConcolicExplorer.EncodeCharacter((char)to, read);
                if (replacement is null)
                    continue;

                if (!_layouts.TryGetValue(readIndex, out var layout))
                {
                    layout = StringReadLayout.Decode(_input, read);
                    _layouts[readIndex] = layout;
                }

                var occurrences = 0;
                for (var i = 0; i < layout.Text.Length && occurrences < MaxOccurrences; i++)
                {
                    var (start, length) = layout.ByteRanges[i];

                    // Not half of a surrogate pair: its bytes are those of the pair
                    var isPair = i + 1 < layout.ByteRanges.Length && layout.ByteRanges[i + 1].Start < 0;
                    if (layout.Text[i] != from || start < 0 || isPair)
                        continue;

                    Splice(read.Offset + start, length, replacement);
                    occurrences++;
                }
            }
        }

        private void AddRange(FuzzInputRead read, long from, long to)
        {
            if (from < read.Minimum || from > read.Maximum || to < read.Minimum || to > read.Maximum)
                return;

            var range = unchecked((ulong)(read.Maximum - read.Minimum));
            var byteCount = 0;
            for (var r = range; r != 0; r >>= 8)
                byteCount++;

            var current = unchecked((ulong)ReadValue(read.Offset, read.Length));
            if (range != ulong.MaxValue)
                current %= range + 1;

            if (unchecked(read.Minimum + (long)current) != from)
                return;

            Span<byte> bytes = stackalloc byte[8];
            BinaryPrimitives.WriteUInt64LittleEndian(bytes, unchecked((ulong)(to - read.Minimum)));
            Splice(read.Offset, read.Length, bytes[..byteCount]);
        }

        private void ReplaceAll(ReadOnlySpan<byte> from, ReadOnlySpan<byte> to)
        {
            if (from.IsEmpty || from.SequenceEqual(to))
                return;

            var occurrences = 0;
            var start = 0;
            while (occurrences < MaxOccurrences && start <= _input.Length - from.Length)
            {
                var index = _input.AsSpan(start).IndexOf(from);
                if (index < 0)
                    break;

                Splice(start + index, from.Length, to);
                occurrences++;
                start += index + 1;
            }
        }

        /// <summary>Replaces all the occurrences in one candidate, when there are several.</summary>
        private void ReplaceTogether(ReadOnlySpan<byte> from, ReadOnlySpan<byte> to)
        {
            var count = _input.AsSpan().Count(from);
            if (IsFull || count < 2 || _input.Length + ((long)count * (to.Length - from.Length)) > _maxSize)
                return;

            var candidate = new List<byte>(_input.Length + Math.Max(0, count * (to.Length - from.Length)));
            var rest = _input.AsSpan();
            while (rest.IndexOf(from) is >= 0 and var index)
            {
                candidate.AddRange(rest[..index]);
                candidate.AddRange(to);
                rest = rest[(index + from.Length)..];
            }

            candidate.AddRange(rest);
            byte[] result = [.. candidate];
            if (_hashes.Add(Hash(result)))
            {
                Candidates.Add(result);
            }
        }

        private void Splice(int offset, int length, ReadOnlySpan<byte> replacement)
        {
            if (IsFull)
                return;

            var size = _input.Length - length + replacement.Length;
            if (size > _maxSize || offset + length > _input.Length)
                return;

            var candidate = new byte[size];
            _input.AsSpan(0, offset).CopyTo(candidate);
            replacement.CopyTo(candidate.AsSpan(offset));
            _input.AsSpan(offset + length).CopyTo(candidate.AsSpan(offset + replacement.Length));
            if (_hashes.Add(Hash(candidate)))
            {
                Candidates.Add(candidate);
            }
        }

        private long ReadValue(int offset, int length)
        {
            Span<byte> buffer = stackalloc byte[8];
            buffer.Clear();
            length = Math.Clamp(Math.Min(length, _input.Length - offset), 0, 8);
            _input.AsSpan(offset, length).CopyTo(buffer);
            return BinaryPrimitives.ReadInt64LittleEndian(buffer);
        }

        private static bool SameValue(long current, long expected, int size)
        {
            if (size >= 8)
                return current == expected;

            var mask = (1L << (size * 8)) - 1;
            return (current & mask) == (expected & mask);
        }

        private static bool Fits(long value, int size)
        {
            if (size >= 8)
                return true;

            var bits = size * 8;
            var min = -(1L << (bits - 1));
            var max = (1L << bits) - 1; // Allow unsigned values
            return value >= min && value <= max;
        }

        private static ulong Hash(ReadOnlySpan<byte> data)
        {
            // FNV-1a, mixed with the length
            var hash = 14695981039346656037UL ^ (ulong)data.Length;
            foreach (var b in data)
            {
                hash = (hash ^ b) * 1099511628211UL;
            }

            return hash;
        }

        private static int GetIntegerSize(FuzzInputReadKind kind) => kind switch
        {
            FuzzInputReadKind.Boolean or FuzzInputReadKind.Byte or FuzzInputReadKind.SByte => 1,
            FuzzInputReadKind.Int16 or FuzzInputReadKind.UInt16 or FuzzInputReadKind.Char => 2,
            FuzzInputReadKind.Int32 or FuzzInputReadKind.UInt32 => 4,
            FuzzInputReadKind.Int64 or FuzzInputReadKind.UInt64 => 8,
            FuzzInputReadKind.IntegerInRange => 8,
            _ => 0,
        };
    }
}

/// <summary>Adds the operands of comparisons to the cmp dictionary (libFuzzer's "table of recent compares").</summary>
public static class CmpDictionaryBuilder
{
    public static int Add(WordDictionary dictionary, IEnumerable<CmpLogEntry> comparisons)
    {
        var added = 0;
        Span<byte> buffer = stackalloc byte[8];
        foreach (var comparison in comparisons)
        {
            if (comparison.IntegerSize > 0)
            {
                if (comparison.Kind == CmpKind.Switch)
                    continue;

                foreach (var value in (ReadOnlySpan<long>)[comparison.Integer1, comparison.Integer2])
                {
                    if (value == 0)
                        continue;

                    var length = GetMinimalLength(value, comparison.IntegerSize);
                    BinaryPrimitives.WriteInt64LittleEndian(buffer, value);
                    if (dictionary.Add(buffer[..length]))
                        added++;

                    if (length > 1)
                    {
                        buffer[..length].Reverse();
                        if (dictionary.Add(buffer[..length]))
                            added++;
                    }
                }
            }
            else
            {
                if (dictionary.Add(comparison.GetOperand1()))
                    added++;

                if (dictionary.Add(comparison.GetOperand2()))
                    added++;
            }
        }

        return added;
    }

    private static int GetMinimalLength(long value, int size)
    {
        // Positive values: the bytes needed for the unsigned value; negative values: the full size
        if (value < 0)
            return size;

        var length = 1;
        while (length < size && (ulong)value >> (length * 8) != 0)
        {
            length = length < 2 ? length + 1 : length * 2;
        }

        return Math.Min(length, size);
    }
}
