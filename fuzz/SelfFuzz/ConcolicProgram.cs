using System.Runtime.InteropServices;
using Meziantou.FuzzTesting;
using Meziantou.FuzzTesting.Runtime;

namespace SelfFuzz;

/// <summary>
/// A list of instructions on a few variables read from the input, executed with the hooks of <see cref="Symbolic"/> that
/// replace the IL instructions. The variables are the arguments of a method: the slots 0 to 3, before its evaluation stack.
/// The other values come from a <see cref="ConcolicMemory"/>.
/// </summary>
internal sealed class ConcolicProgram
{
    public const int VariableCount = 4;
    public const int ByteCount = 8;
    private const int MaxInstructions = 10;
    private const int MethodKey = 7;

    // The evaluation stack: 2 operands, and a third one for the bounds of Clamp
    private const int Stack = VariableCount;
    private const int FrameSize = VariableCount + 3;

    private readonly byte[] _types;
    private readonly Instruction[] _instructions;
    private readonly bool _numbersFirst;

    private ConcolicProgram(byte[] types, bool numbersFirst, Instruction[] instructions)
    {
        _types = types;
        _numbersFirst = numbersFirst;
        _instructions = instructions;
    }

    private enum Kind
    {
        Binary,
        Shift,
        Unary,
        Compare,
        CompareBranch,
        Branch,
        Switch,
        Convert,
        MinMax,
        Abs,
        Clamp,
        CharPredicate,
        CharCase,
        LoadElement,
        StoreElement,
        LoadField,
        StoreField,
        ReadInteger,
        ReadCharacter,
        Substring,
        ParseNumber,
    }

    /// <summary><c>Target = Operation(Left, Right)</c>, where the right operand is a variable or a constant.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Instruction(Kind Kind, byte Operation, int Left, int Right, bool IsConstant, long Constant, int Target);

    public static ConcolicProgram Read(FuzzInput input)
    {
        var types = new byte[VariableCount];
        for (var i = 0; i < types.Length; i++)
        {
            types[i] = (byte)(input.ReadByte() % 8);
        }

        var header = input.ReadByte();
        var instructions = new Instruction[((header & 0x7F) % MaxInstructions) + 1];
        for (var i = 0; i < instructions.Length; i++)
        {
            var operands = input.ReadByte();
            instructions[i] = new Instruction(
                (Kind)(input.ReadByte() % (int)(Kind.ParseNumber + 1)),
                input.ReadByte(),
                Left: operands & 3,
                Right: (operands >> 2) & 3,
                IsConstant: (operands & 0x40) != 0,
                Constant: (operands & 0x80) != 0 ? input.ReadInt64() : input.ReadSByte(),
                Target: (operands >> 4) & 3);
        }

        return new ConcolicProgram(types, numbersFirst: (header & 0x80) != 0, instructions);
    }

    /// <summary>
    /// The start of inputs (see <see cref="Read"/>): programs that store a variable, load a value from the memory, and branch
    /// on it. Random programs rarely do it in this order.
    /// </summary>
    public static IEnumerable<byte[]> GetMemoryPrograms()
    {
        foreach (var load in (Kind[])[Kind.LoadElement, Kind.LoadField, Kind.ReadInteger, Kind.ReadCharacter, Kind.ParseNumber])
        {
            for (var operation = 0; operation < 16; operation++)
            {
                // The variables are int, int, int or long, and byte. The odd programs have the numbers first.
                var is64 = operation % 4 == 3;
                yield return
                [
                    4, 4, (byte)(is64 ? 6 : 4), 1, (byte)(3 | ((operation & 1) << 7)),
                    .. Encode(Kind.StoreElement, is64 ? 0 : operation & 3, left: 2, constant: 1),
                    .. Encode(Kind.StoreField, operation, left: 2, constant: 1),
                    .. Encode(load, operation, left: 0, constant: load is Kind.LoadField && is64 ? 3 : 1),
                    .. Encode(Kind.CompareBranch, operation >> 1, left: 0, constant: '\\', isConstant: true),
                ];
            }
        }

        static byte[] Encode(Kind kind, int operation, int left, int constant, bool isConstant = false)
            => [(byte)(left | (isConstant ? 0x40 : 0)), (byte)kind, (byte)operation, (byte)constant];
    }

    /// <summary>
    /// Returns the instructions that did nothing (a bit for each one): they don't apply to the values, or give a value that has
    /// no expression on purpose. The program ends at an instruction that throws. The path to a branch doesn't tell this: another
    /// input takes the same path only when the same instructions before the branch did nothing.
    /// </summary>
    public int Run(FuzzInput input)
    {
        var values = new long[VariableCount];
        var is64 = new bool[VariableCount];
        var nodes = new int[VariableCount];
        for (var i = 0; i < VariableCount; i++)
        {
            (values[i], var width, var signed) = _types[i] switch
            {
                0 => (input.ReadSByte(), 8, true),
                1 => (input.ReadByte(), 8, false),
                2 => (input.ReadInt16(), 16, true),
                3 => (input.ReadUInt16(), 16, false),
                4 => (input.ReadInt32(), 32, true),
                5 => (unchecked((int)input.ReadUInt32()), 32, false),
                6 => (input.ReadInt64(), 64, true),
                _ => (unchecked((long)input.ReadUInt64()), 64, false),
            };
            is64[i] = width == 64;
            nodes[i] = Symbolic.CreateInputValue(i, width, signed, is64[i] ? 64 : 32);
        }

        var memory = new ConcolicMemory(input, VariableCount, ByteCount, _numbersFirst);
        Symbolic.SetArguments(nodes, MethodKey);
        _ = Symbolic.Enter(VariableCount, FrameSize, MethodKey);
        var skipped = 0;
        for (var i = 0; i < _instructions.Length; i++)
        {
            try
            {
                if (!Run(_instructions[i], site: i + 1, values, is64, memory))
                {
                    skipped |= 1 << i;
                }
            }
            catch (Exception ex) when (ex is ArithmeticException or ArgumentException) // ArgumentException: Math.Clamp when min > max
            {
                return skipped | (1 << i);
            }
        }

        return skipped;
    }

    /// <summary>The instructions up to the one of a branch, in the result of <see cref="Run(FuzzInput)"/>.</summary>
    public static int GetInstructionsTo(int site) => (1 << site) - 1;

    public override string ToString() => "Types: " + string.Join(", ", _types) + (_numbersFirst ? ", numbers first" : "") + "\n" + string.Join('\n', _instructions);

    private static bool Run(Instruction instruction, int site, long[] values, bool[] is64, ConcolicMemory memory)
    {
        var wide = is64[instruction.Left];
        var left = values[instruction.Left];
        Symbolic.Copy(instruction.Left, Stack);

        // The operands of an instruction have the same width
        var isConstant = instruction.IsConstant || is64[instruction.Right] != wide;
        var right = isConstant ? instruction.Constant : values[instruction.Right];
        if (!wide)
        {
            right = unchecked((int)right);
        }

        if (isConstant)
        {
            Symbolic.Clear(Stack + 1);
        }
        else
        {
            Symbolic.Copy(instruction.Right, Stack + 1);
        }

        var operation = instruction.Operation;
        var narrowLeft = unchecked((int)left);
        var narrowRight = unchecked((int)right);
        var resultIs64 = wide;
        long result;
        switch (instruction.Kind)
        {
            case Kind.Binary:
                var binary = GetInstruction(SymbolicInstruction.Add, SymbolicInstruction.Xor, operation);
                result = wide ? Symbolic.Binary64(left, right, Stack, binary) : Symbolic.Binary32(narrowLeft, narrowRight, Stack, binary);
                break;

            case Kind.Shift:
                // The amount is an int, that the C# compiler masks
                if (wide)
                {
                    narrowRight = Symbolic.Conv64To32(right, Stack + 1, (int)SymbolicInstruction.ConvI4);
                }

                Symbolic.Clear(Stack + 2);
                var amount = Symbolic.Binary32(narrowRight, wide ? 63 : 31, Stack + 1, (int)SymbolicInstruction.And);
                var shift = GetInstruction(SymbolicInstruction.Shl, SymbolicInstruction.ShrUn, operation);
                result = wide ? Symbolic.Shift64(left, amount, Stack, shift) : Symbolic.Shift32(narrowLeft, amount, Stack, shift);
                break;

            case Kind.Unary:
                var unary = GetInstruction(SymbolicInstruction.Neg, SymbolicInstruction.Not, operation);
                result = wide ? Symbolic.Unary64(left, Stack, unary) : Symbolic.Unary32(narrowLeft, Stack, unary);
                break;

            case Kind.Compare:
                var compare = GetInstruction(SymbolicInstruction.Ceq, SymbolicInstruction.CltUn, operation);
                result = wide ? Symbolic.Compare64(left, right, Stack, compare) : Symbolic.Compare32(narrowLeft, narrowRight, Stack, compare);
                resultIs64 = false;
                break;

            case Kind.CompareBranch:
                var compareBranch = GetInstruction(SymbolicInstruction.Beq, SymbolicInstruction.BgeUn, operation);
                _ = wide ? Symbolic.CompareBranch64(left, right, Stack, compareBranch, site) : Symbolic.CompareBranch32(narrowLeft, narrowRight, Stack, compareBranch, site);
                return true;

            case Kind.Branch:
                if (wide)
                {
                    Symbolic.Branch64(left, Stack, site);
                }
                else
                {
                    Symbolic.Branch32(narrowLeft, Stack, site);
                }

                return true;

            case Kind.Switch:
                if (!wide)
                {
                    Symbolic.Switch32(narrowLeft, Stack, site, (operation % 20) + 1);
                }

                return true;

            case Kind.Convert:
                var conversion = GetInstruction(SymbolicInstruction.ConvI1, SymbolicInstruction.ConvOvfU8Un, operation);
                resultIs64 = (SymbolicInstruction)conversion is SymbolicInstruction.ConvI8 or SymbolicInstruction.ConvU8
                    or SymbolicInstruction.ConvOvfI8 or SymbolicInstruction.ConvOvfU8 or SymbolicInstruction.ConvOvfI8Un or SymbolicInstruction.ConvOvfU8Un;
                result = (wide, resultIs64) switch
                {
                    (false, false) => Symbolic.Conv32To32(narrowLeft, Stack, conversion),
                    (false, true) => Symbolic.Conv32To64(narrowLeft, Stack, conversion),
                    (true, false) => Symbolic.Conv64To32(left, Stack, conversion),
                    (true, true) => Symbolic.Conv64To64(left, Stack, conversion),
                };
                break;

            case Kind.MinMax:
                var function = operation % (int)(SymbolicMathFunction.MaxUnsigned + 1);
                result = wide ? Symbolic.Math64(left, right, Stack, function, site) : Symbolic.Math32(narrowLeft, narrowRight, Stack, function, site);
                break;

            case Kind.Abs:
                result = wide ? Symbolic.Abs64(left, Stack, site) : Symbolic.Abs32(narrowLeft, Stack, site);
                break;

            case Kind.Clamp:
                var unsigned = operation & 1;
                Symbolic.Clear(Stack + 2);
                result = wide
                    ? Symbolic.Clamp64(left, right, unsigned != 0 ? -1 : long.MaxValue - operation, Stack, unsigned, site)
                    : Symbolic.Clamp32(narrowLeft, narrowRight, unsigned != 0 ? -1 : int.MaxValue - operation, Stack, unsigned, site);
                break;

            case Kind.LoadElement:
                result = memory.LoadElement(operation, instruction.Constant, Stack, out resultIs64);
                break;

            case Kind.StoreElement or Kind.StoreField:
                if (instruction.IsConstant)
                {
                    // The constant is the index
                    left = operation;
                    Symbolic.Clear(Stack);
                }

                if (instruction.Kind is Kind.StoreField)
                {
                    memory.StoreField(operation, instruction.Constant, left, wide, Stack);
                    return true;
                }

                memory.StoreElement(operation, instruction.Constant, left, wide, Stack);
                return true;

            case Kind.LoadField:
                result = memory.LoadField(operation, instruction.Constant, Stack, out resultIs64);
                break;

            case Kind.ReadInteger:
                result = memory.ReadInteger(operation, instruction.Constant, Stack, out resultIs64);
                break;

            case Kind.ReadCharacter:
                resultIs64 = false;
                if (!memory.TryReadCharacter(operation, instruction.Constant, Stack, out result))
                    return false;

                break;

            case Kind.Substring:
                return memory.TryAddSubstring(operation, instruction.Constant);

            case Kind.ParseNumber:
                resultIs64 = false;
                if (!memory.TryParseNumber(operation, instruction.Constant, Stack, out result))
                    return false;

                break;

            default:
                // A character is a 16-bit value. The ones that are not ASCII have no expression
                var character = wide ? Symbolic.Conv64To32(left, Stack, (int)SymbolicInstruction.ConvU2) : Symbolic.Conv32To32(narrowLeft, Stack, (int)SymbolicInstruction.ConvU2);
                if (character >= 0x80)
                    return false;

                resultIs64 = false;
                result = instruction.Kind is Kind.CharPredicate
                    ? Symbolic.CharPredicate(character, Stack, operation % (int)(SymbolicCharPredicate.IsControl + 1))
                    : Symbolic.CharCase(character, Stack, operation % 2, site);
                break;
        }

        Symbolic.Copy(Stack, instruction.Target);
        values[instruction.Target] = result;
        is64[instruction.Target] = resultIs64;
        return true;
    }

    private static int GetInstruction(SymbolicInstruction first, SymbolicInstruction last, byte operation) => (int)first + (operation % (last - first + 1));
}
