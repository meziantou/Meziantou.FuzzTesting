using System.Globalization;
using System.Runtime.CompilerServices;
using Meziantou.FuzzTesting;

namespace Samples.Targets;

/// <summary>Targets with bugs the fuzzer must find. Each one needs a different technique.</summary>
public static class FuzzingTargets
{
    /// <summary>Checks the bytes one by one: coverage alone finds it.</summary>
    [FuzzTarget]
    public static void MagicBytes(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 4)
        {
            if (data[0] == 'F')
            {
                if (data[1] == 'U')
                {
                    if (data[2] == 'Z')
                    {
                        if (data[3] == 'Z')
                            throw new InvalidOperationException("Found FUZZ");
                    }
                }
            }
        }
    }

    /// <summary>Compares whole integers: needs the comparison operands (cmp dictionary / input-to-state).</summary>
    [FuzzTarget]
    public static void NestedInts(int a, int b, long c)
    {
        if (a == unchecked((int)0xDEADBEEF))
        {
            if (b == 1337)
            {
                if (c == -42)
                    throw new InvalidOperationException("Found the magic integers");
            }
        }
    }

    /// <summary>Compares strings: needs the string comparison hooks.</summary>
    [FuzzTarget]
    public static void StringParser(FuzzInput input)
    {
        var user = input.ReadString(maxLength: 16);
        var command = input.ReadRemainingString();
        if (user == "admin")
        {
            if (command.StartsWith("cmd:", StringComparison.Ordinal))
                throw new InvalidOperationException("Found the admin command");
        }
    }

    /// <summary>The operand is computed from the input: input-to-state doesn't apply, the solver does.</summary>
    [FuzzTarget]
    public static void Arithmetic(int x, int y)
    {
        if (unchecked((x * 3) + 7) == 0x12345678)
        {
            if (y > x)
                throw new InvalidOperationException("Found the arithmetic solution");
        }
    }

    /// <summary>
    /// Two linear equations: the second depends on the solution of the first, so the solver must keep the first
    /// comparison true (path prefix) while solving the second.
    /// </summary>
    [FuzzTarget]
    public static void LinearSystem(int x, long y)
    {
        if (unchecked((x * 5) - 3) == 1_000_003)
        {
            if (unchecked((y * 7) + 1) == x + 0x1_0000_0000L)
                throw new InvalidOperationException("Found the linear system solution");
        }
    }

    /// <summary>The bug is reached by the [FuzzSeed] value: the fuzzer loads it as a seed.</summary>
    [FuzzTarget]
    [FuzzSeed("SEED:7f3a91")]
    public static void Seeded(string text)
    {
        if (text == "SEED:7f3a91")
            throw new InvalidOperationException("Found the seed");
    }

    /// <summary>
    /// A text parser that checks characters through arithmetic (like <c>c - '0'</c>): input-to-state doesn't find the
    /// operands in the input, the solver changes the bytes of the span.
    /// </summary>
    [FuzzTarget]
    public static void AffineBytes(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 4 && (data[0] * 7) + 13 == 503)
        {
            if ((data[1] * 5) - 9 == 416)
            {
                if (data[2] - 'A' == 25)
                {
                    if ((data[3] * 3) + 1 == 271)
                        throw new InvalidOperationException("Found the affine bytes");
                }
            }
        }
    }

    /// <summary>
    /// Each comparison depends on both values: the comparison-guided solver can't model them (it fits one field at a
    /// time), concolic execution tracks the expressions and solves them.
    /// </summary>
    [FuzzTarget]
    public static void CoupledEquations(int a, int b)
    {
        if (unchecked(a + b) == 0x2222221)
        {
            if (unchecked(a - b) == 0x2468AD)
                throw new InvalidOperationException("Found the coupled equations solution");
        }
    }

    /// <summary>
    /// Each comparison combines characters of the two parts of a <c>key:value</c> string: input-to-state replacement can't find
    /// their values in the input, concolic execution solves them once the characters are symbolic.
    /// </summary>
    [FuzzTarget]
    public static void StringEquations(FuzzInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var parts = input.ReadRemainingString().Split(':');
        if (parts.Length != 2 || parts[0].Length != 3 || parts[1].Length != 3)
            return;

        var key = parts[0];
        var value = parts[1];
        if (key[0] + value[0] == 'k' + 'v' && key[0] - value[0] == 'k' - 'v')
        {
            if (key[1] + value[1] == 'e' + 'a' && key[1] - value[1] == 'e' - 'a')
            {
                if (key[2] + value[2] == 'y' + 'l' && key[2] - value[2] == 'y' - 'l')
                    throw new InvalidOperationException("Found the string equations solution");
            }
        }
    }

    /// <summary>
    /// Two equations on numbers parsed from the input: the operands are computed from the digits, so input-to-state
    /// doesn't find them; concolic execution solves them on the digits (<c>int.Parse</c> is modeled).
    /// </summary>
    [FuzzTarget]
    [FuzzSeed("1000,2000")]
    public static void ParsedEquations(FuzzInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var parts = input.ReadRemainingString().Split(',');
        if (parts.Length != 2 || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var b))
            return;

        if (parts[0].Length is 0 or > 9 || !parts[0].All(char.IsAsciiDigit))
            return;

        var a = int.Parse(parts[0], CultureInfo.InvariantCulture);
        if (a + b == 5555 && a - b == 3087)
            throw new InvalidOperationException("Found the parsed equations solution");
    }

    /// <summary>A switch on a value read from the input.</summary>
    [FuzzTarget]
    public static void Switch(FuzzInput input)
    {
        var state = 0;
        while (!input.IsEmpty)
        {
            state = (state, input.ReadByte()) switch
            {
                (0, 10) => 1,
                (1, 20) => 2,
                (2, 30) => 3,
                (3, 40) => throw new InvalidOperationException("Found the state machine path"),
                _ => state,
            };
        }
    }

    /// <summary>Recursive descent parser without depth limit: deep nesting overflows the stack.</summary>
    [FuzzTarget(StackSizeKB = 256, MaxLength = 16384)]
    public static void RecursiveParser(ReadOnlySpan<byte> data)
    {
        var position = 0;
        ParseValue(data, ref position);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int ParseValue(ReadOnlySpan<byte> data, ref int position)
    {
        if (position >= data.Length)
            return 0;

        if (data[position] == '(')
        {
            position++;
            var count = 0;
            while (position < data.Length && data[position] != ')')
            {
                count += ParseValue(data, ref position);
            }

            position++;
            return count + 1;
        }

        position++;
        return 1;
    }

    /// <summary>Allocates a buffer whose size comes from the input.</summary>
    [FuzzTarget(MallocLimitMB = 64)]
    public static void AllocateFromInput(int size)
    {
        if (size > 0)
        {
            var buffer = new byte[size];
            buffer[^1] = 1;
            GC.KeepAlive(buffer);
        }
    }
}
