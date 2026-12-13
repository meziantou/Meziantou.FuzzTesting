using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Meziantou.FuzzTesting;

namespace Samples.Targets;

/// <summary>
/// Methods for the concolic execution tests: each returns the number of nested conditions it passed. The conditions
/// depend on the input through operations the symbolic instrumentation tracks (arithmetic, calls, fields, arrays, ...).
/// The conditions are branches ("if"), not "c ? 1 : 0": Release builds compile the latter without a branch.
/// </summary>
public static class SymbolicSamples
{
    private static long s_value;

    public static string[] AllMethodNames { get; } =
    [
        nameof(CoupledEquations), nameof(Calls), nameof(Fields), nameof(Statics), nameof(Switch), nameof(Arrays), nameof(Narrowing), nameof(Long),
    ];

    public static int CoupledEquations(int a, int b)
    {
        if (unchecked(a + b) == 0x2222221)
        {
            if (unchecked(a - b) == 0x2468AD)
                return 2;

            return 1;
        }

        return 0;
    }

    public static int Calls(int a)
    {
        if (Scale(a) == 0x12345)
            return 1;

        return 0;
    }

    public static int Fields(int a)
    {
        var holder = new Holder { Value = a };
        holder.Value ^= 0x5555;
        if (holder.Value == 0x1234)
            return 1;

        return 0;
    }

    public static int Statics(long a)
    {
        s_value = unchecked(a * 2);
        if (s_value == 0x1_0000_0002)
            return 1;

        return 0;
    }

    public static int Switch(int a)
    {
        switch (unchecked(a - 1000))
        {
            case 0: return 1;
            case 1: return 2;
            case 2: return 3;
            case 3: return 4;
            default: return 0;
        }
    }

    public static int Arrays(int a)
    {
        var values = new int[4];
        values[2] = unchecked(a + 1);
        if (values[2] == 100)
            return 1;

        return 0;
    }

    public static int Narrowing(int a)
    {
        var low = (byte)a;
        var high = (short)(a >> 8);
        if (low == 0xAB)
        {
            if (high == -2)
                return 2;

            return 1;
        }

        return 0;
    }

    public static int Long(long a, long b)
    {
        if (unchecked((a << 4) + b) == 0x1234_5678_9ABC)
        {
            if (b == 12)
                return 2;

            return 1;
        }

        return 0;
    }

    public static int Bytes(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Length < 4)
            return -1;

        if ((data[0] ^ data[1]) == 0x5A)
        {
            if (data[2] + data[3] == 0x1A3)
                return 2;

            return 1;
        }

        return 0;
    }

    public static int ByteArrayIntegers(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Length < 8)
            return -1;

        var a = BitConverter.ToInt32(data, 0);
        var b = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4));
        if (unchecked(a + b) == 0x2222221 && unchecked(a - b) == 0x2468AD)
            return 2;

        return 0;
    }

    public static int Reads(FuzzInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var x = input.ReadInt32();
        var y = input.ReadUInt16();
        if (y == 0xBEEF)
        {
            if ((x ^ y) == 0x13371337)
                return 2;

            return 1;
        }

        return 0;
    }

    /// <summary>Conditions on characters of a string read from the input, and of the parts <c>Split</c> returns.</summary>
    public static int Strings(FuzzInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var parts = input.ReadRemainingString().Split(':');
        if (parts.Length != 2 || parts[0].Length < 2 || parts[1].Length < 2)
            return -1;

        var key = parts[0];
        var value = parts[1];
        if (key[0] + value[0] == 'k' + 'v' && key[0] - value[0] == 'k' - 'v')
        {
            if (key[1] + value[1] == 'e' + '1' && key[1] - value[1] == 'e' - '1')
                return 2;

            return 1;
        }

        return 0;
    }

    /// <summary>Conditions on the bytes of a span (<c>span[i]</c> is a load through a pointer).</summary>
    public static int Span(ReadOnlySpan<byte> data)
    {
        if (data.Length < 2)
            return -1;

        if (data[0] + data[1] == 0x123 && data[0] - data[1] == 0x21)
            return 2;

        return 0;
    }

    /// <summary>Conditions on integers read from the bytes with <c>BinaryPrimitives</c> and <c>BitConverter</c>.</summary>
    public static int BinaryIntegers(ReadOnlySpan<byte> data)
    {
        if (data.Length < 24)
            return -1;

        var a = BinaryPrimitives.ReadInt32LittleEndian(data);
        var b = BinaryPrimitives.ReadInt32BigEndian(data[4..]);
        if (unchecked(a + b) != 0x2222221 || unchecked(a - b) != 0x2468AD)
            return 0;

        var c = BinaryPrimitives.ReadInt16BigEndian(data[8..]);
        var d = BitConverter.ToUInt16(data[10..]);
        if (c + d != 1000 || c - d != -3000)
            return 1;

        if (BitConverter.ToUInt32(data[12..]) - 5 != 0xCAFE0000)
            return 2;

        if ((BinaryPrimitives.ReadInt64LittleEndian(data[16..]) ^ 0x55) != 0x1122_3344_5566_7788)
            return 3;

        return 4;
    }

    /// <summary>
    /// A string decoded from the bytes by hand (as the targets of real code do), read through a <c>ReadOnlySpan&lt;char&gt;</c>
    /// with <c>char</c> predicates.
    /// </summary>
    public static int DecodedText(ReadOnlySpan<byte> data)
    {
        var builder = new StringBuilder(data.Length);
        while (!data.IsEmpty)
        {
            if (Rune.DecodeFromUtf8(data, out var rune, out var consumed) != OperationStatus.Done)
                return -1;

            builder.Append(rune.ToString());
            data = data[consumed..];
        }

        ReadOnlySpan<char> text = builder.ToString();
        if (text.Length < 4 || !char.IsAsciiLetter(text[0]) || !char.IsAsciiDigit(text[3]))
            return -1;

        if (text[0] + text[1] == 'k' + '=' && text[0] - text[1] == 'k' - '=')
        {
            if ((text[2] * 2) + text[3] == ('z' * 2) + '3' && text[2] - text[3] == 'z' - '3')
                return 2;

            return 1;
        }

        return 0;
    }

    /// <summary>Conditions on numbers parsed from the input (<c>int.Parse</c> and <c>int.TryParse</c>): the solver works on their digits.</summary>
    public static int ParsedNumbers(FuzzInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var parts = input.ReadRemainingString().Split(',');
        if (parts.Length != 2 || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var b))
            return -1;

        var a = int.Parse(parts[0], CultureInfo.InvariantCulture);
        if (a + b == 5555 && a - b == 3087)
            return 1;

        return 0;
    }

    /// <summary>Conditions on the result of <c>Math</c> methods.</summary>
    public static int MathFunctions(int a, int b)
    {
        if (Math.Max(a, 1000) - 5 != 77777)
            return 0;

        if (Math.Abs(b) != 4321 || Math.Min(b, 0) != -4321)
            return 1;

        if (Math.Clamp(a + b, -10, 100_000) != 73461)
            return 2;

        return 3;
    }

    /// <summary>Conditions on characters whose case is converted.</summary>
    public static int CharCase(ReadOnlySpan<byte> data)
    {
        if (data.Length < 2)
            return -1;

        var a = char.ToLowerInvariant((char)data[0]);
        var b = char.ToUpperInvariant((char)data[1]);
        if (a + b != 'q' + 'Z' || a - b != 'q' - 'Z')
            return 0;

        if (!char.IsAsciiLetterUpper((char)data[0]))
            return 1;

        return 2;
    }

    private static int Scale(int value) => unchecked((value * 3) + 7);

    private sealed class Holder
    {
        public int Value;
    }
}
