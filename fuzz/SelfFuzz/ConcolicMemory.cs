using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using Meziantou.FuzzTesting;
using Meziantou.FuzzTesting.Runtime;

namespace SelfFuzz;

/// <summary>
/// The arrays, the fields and the strings of a <see cref="ConcolicProgram"/>. An index is always a constant: the hooks use the
/// value of an index that depends on the input, so another input could read another element.
/// </summary>
internal sealed class ConcolicMemory
{
    private const int ArrayLength = 2;
    private const int FieldCount = 4;

    private readonly byte[] _bytes;
    private readonly short[] _shorts = new short[ArrayLength];
    private readonly int[] _ints = new int[ArrayLength];
    private readonly long[] _longs = new long[ArrayLength];

    // Two instances, and the static fields. The fields 0 and 1 are int, the fields 2 and 3 are long.
    private readonly object?[] _instances = [new object(), new object(), null];
    private readonly long[][] _fields = [new long[FieldCount], new long[FieldCount], new long[FieldCount]];

    // The characters of a string and the numbers of the other one are used, never both: the hooks don't link the variable of a
    // number to the variables of its digits
    private readonly List<string> _texts = [];
    private readonly string _numbers;
    private readonly string[] _parts;

    /// <param name="input">The input of the program, after its variables.</param>
    /// <param name="firstReadIndex">The index of the first read of the memory.</param>
    /// <param name="byteCount">The number of bytes of the input array.</param>
    /// <param name="numbersFirst">Whether the string of the numbers is the first one, which has an end marker, or the remaining bytes.</param>
    public ConcolicMemory(FuzzInput input, int firstReadIndex, int byteCount, bool numbersFirst)
    {
        _bytes = input.ReadBytes(byteCount);
        Symbolic.RegisterInputBytes(_bytes, firstReadIndex);

        var first = input.ReadString();
        Symbolic.RegisterInputString(first, firstReadIndex + 1);
        var second = input.ReadRemainingString();
        Symbolic.RegisterInputString(second, firstReadIndex + 2);

        _numbers = numbersFirst ? first : second;
        _texts.Add(numbersFirst ? second : first);
        _parts = _numbers.Split(',');
        Symbolic.DeriveString(_parts);
    }

    /// <summary><c>array[index]</c></summary>
    public long LoadElement(byte operation, long constant, int slot, out bool is64)
    {
        is64 = false;
        var signed = (operation & 4) != 0;
        switch (operation & 3)
        {
            case 0:
                return Symbolic.LoadElement32(_bytes, GetIndex(constant, _bytes.Length), slot, (int)(signed ? SymbolicInstruction.LdelemI1 : SymbolicInstruction.LdelemU1));
            case 1:
                return Symbolic.LoadElement32(_shorts, GetIndex(constant, ArrayLength), slot, (int)(signed ? SymbolicInstruction.LdelemI2 : SymbolicInstruction.LdelemU2));
            case 2:
                return Symbolic.LoadElement32(_ints, GetIndex(constant, ArrayLength), slot, (int)(signed ? SymbolicInstruction.LdelemI4 : SymbolicInstruction.LdelemU4));
            default:
                is64 = true;
                return Symbolic.LoadElement64(_longs, GetIndex(constant, ArrayLength), slot, (int)SymbolicInstruction.LdelemI8);
        }
    }

    /// <summary><c>array[index] = value</c></summary>
    public void StoreElement(byte operation, long constant, long value, bool is64, int slot)
    {
        if (is64)
        {
            Symbolic.StoreElement64(_longs, GetIndex(constant, ArrayLength), value, slot, (int)SymbolicInstruction.StelemI8);
            return;
        }

        var narrow = unchecked((int)value);
        switch (operation % 3)
        {
            case 0:
                Symbolic.StoreElement32(_bytes, GetIndex(constant, _bytes.Length), narrow, slot, (int)SymbolicInstruction.StelemI1);
                break;
            case 1:
                Symbolic.StoreElement32(_shorts, GetIndex(constant, ArrayLength), narrow, slot, (int)SymbolicInstruction.StelemI2);
                break;
            default:
                Symbolic.StoreElement32(_ints, GetIndex(constant, ArrayLength), narrow, slot, (int)SymbolicInstruction.StelemI4);
                break;
        }
    }

    /// <summary><c>instance.field</c>, or a static field</summary>
    public long LoadField(byte operation, long constant, int slot, out bool is64)
    {
        var instance = operation % _instances.Length;
        var field = GetIndex(constant, FieldCount);
        is64 = field >= FieldCount / 2;
        if (_instances[instance] is { } target)
        {
            Symbolic.LoadField(target, field + 1, slot);
        }
        else
        {
            Symbolic.LoadStaticField(field + 1, slot);
        }

        return _fields[instance][field];
    }

    /// <summary><c>instance.field = value</c>, or a static field</summary>
    public void StoreField(byte operation, long constant, long value, bool is64, int slot)
    {
        var instance = operation % _instances.Length;
        var field = GetIndex(constant, FieldCount / 2) + (is64 ? FieldCount / 2 : 0);
        if (_instances[instance] is { } target)
        {
            Symbolic.StoreField(target, field + 1, slot);
        }
        else
        {
            Symbolic.StoreStaticField(field + 1, slot);
        }

        _fields[instance][field] = value;
    }

    /// <summary>An integer made from several bytes of the array, or a byte read by reference.</summary>
    public long ReadInteger(byte operation, long constant, int slot, out bool is64)
    {
        var size = (operation % 13) switch
        {
            0 => 1,
            < 5 => 2,
            < 9 => 4,
            _ => 8,
        };
        var start = GetIndex(constant, _bytes.Length - size + 1);
        var source = _bytes.AsSpan(start);
        is64 = size == 8;
        return (operation % 13) switch
        {
            0 when (operation & 0x80) != 0 => Symbolic.LoadIndirectByte(ref source[0], slot, (int)SymbolicInstruction.LdindI1),
            0 => Symbolic.LoadIndirectByte(ref source[0], slot, (int)SymbolicInstruction.LdindU1),
            1 => Symbolic.ReadInt16LittleEndian(source, slot),
            2 => Symbolic.ReadInt16BigEndian(source, slot),
            3 => Symbolic.ReadUInt16LittleEndian(source, slot),
            4 => Symbolic.ToUInt16(_bytes, start, slot),
            5 => Symbolic.ReadInt32LittleEndian(source, slot),
            6 => Symbolic.ReadInt32BigEndian(source, slot),
            7 => unchecked((int)Symbolic.ReadUInt32BigEndian(source, slot)),
            8 => Symbolic.ToInt32(_bytes, start, slot),
            9 => Symbolic.ReadInt64LittleEndian(source, slot),
            10 => Symbolic.ReadInt64BigEndian(source, slot),
            11 => unchecked((long)Symbolic.ReadUInt64LittleEndian(source, slot)),
            _ => Symbolic.ToInt64(_bytes, start, slot),
        };
    }

    /// <summary><c>text[index]</c>. Returns <see langword="false"/> when the text is empty.</summary>
    public bool TryReadCharacter(byte operation, long constant, int slot, out long value)
    {
        value = 0;
        var text = _texts[(operation >> 1) % _texts.Count];
        if (text.Length == 0)
            return false;

        var index = GetIndex(constant, text.Length);
        value = (operation & 1) == 0
            ? Symbolic.StringChar(text, index, slot)
            : Symbolic.LoadIndirectChar(ref MemoryMarshal.GetReference(text.AsSpan(index)), slot, (int)SymbolicInstruction.LdindU2);
        return true;
    }

    /// <summary><c>text.Substring(start, length)</c>. Returns <see langword="false"/> when the hooks can't know where the result comes from.</summary>
    public bool TryAddSubstring(byte operation, long constant)
    {
        var text = _texts[(operation & 0xF) % _texts.Count];
        if (text.Length == 0)
            return false;

        var start = GetIndex(constant, text.Length);
        var result = text.Substring(start, Math.Min((operation >> 4) + 1, text.Length - start));

        // The hooks search the result in the strings: it must be only there. The other texts are parts of the first one.
        if (_numbers.Contains(result, StringComparison.Ordinal) || CountOccurrences(_texts[0], result) != 1)
            return false;

        Symbolic.DeriveString(result);
        _texts.Add(result);
        return true;
    }

    /// <summary><c>int.Parse(numbers.Split(',')[index])</c>. Returns <see langword="false"/> when it is not a number, or the hooks can't know where it comes from.</summary>
    public bool TryParseNumber(byte operation, long constant, int slot, out long value)
    {
        var part = _parts[GetIndex(constant, _parts.Length)];
        var success = int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var number);
        value = number;

        // The hooks search the number in the strings: it must be in one of them
        if (!success || _parts.Count(other => IsNumber(other, number)) != 1 || _texts.Exists(other => IsNumber(other, number) || other.Contains(part, StringComparison.Ordinal)))
            return false;

        if ((operation & 1) == 0)
        {
            Symbolic.ParsedInt32(number, slot);
        }
        else
        {
            Symbolic.TryParsedInt32(success: 1, number, slot);
        }

        return true;

        static bool IsNumber(string text, int number) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var other) && other == number;
    }

    private static int GetIndex(long constant, int length) => (int)(unchecked((ulong)constant) % (ulong)length);

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        for (var index = text.IndexOf(value, StringComparison.Ordinal); index >= 0; index = text.IndexOf(value, index + 1, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }
}
