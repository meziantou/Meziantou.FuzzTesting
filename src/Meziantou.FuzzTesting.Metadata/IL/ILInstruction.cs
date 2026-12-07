using System.Globalization;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;

namespace Meziantou.FuzzTesting.Metadata.IL;

/// <summary>One IL instruction. Branch operands reference other instructions, not offsets.</summary>
/// <remarks>
/// Operand types: <see cref="int"/> for int8/uint8/int32 constants, tokens and variable indexes, <see cref="long"/>,
/// <see cref="float"/>, <see cref="double"/>, <see cref="string"/> for <c>ldstr</c>, <see cref="ILInstruction"/> for
/// branches and <see cref="ILInstruction"/>[] for <c>switch</c>.
/// </remarks>
public sealed class ILInstruction
{
    private ILInstruction(ILOpCode opCode, object? operand, int originalOffset)
    {
        OpCode = opCode;
        Operand = operand;
        OriginalOffset = originalOffset;
    }

    public ILOpCode OpCode { get; set; }

    public object? Operand { get; set; }

    /// <summary>Offset in the original body, or -1 for an inserted instruction.</summary>
    public int OriginalOffset { get; }

    public bool IsInserted => OriginalOffset < 0;

    public ILOpCodeInfo Info => ILOpCodes.Get(OpCode);

    /// <summary>Index in the instruction list while the body is encoded.</summary>
    internal int Index { get; set; }

    /// <summary>Offset in the encoded body (valid after encoding).</summary>
    public int Offset { get; internal set; } = -1;

    public int Token => (int)Operand!;

    public EntityHandle TokenHandle => MetadataTokens.EntityHandle((int)Operand!);

    public ILInstruction BranchTarget => (ILInstruction)Operand!;

    public ILInstruction[] SwitchTargets => (ILInstruction[])Operand!;

    internal static ILInstruction Decoded(ILOpCode opCode, object? operand, int offset) => new(opCode, operand, offset);

    public static ILInstruction Create(ILOpCode opCode) => Validate(new(opCode, operand: null, -1), ILOperandKind.None);

    public static ILInstruction Create(ILOpCode opCode, int operand)
    {
        var kind = ILOpCodes.Get(opCode).Operand;
        if (kind is ILOperandKind.Int8 && operand is < sbyte.MinValue or > sbyte.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(operand));

        if (kind is ILOperandKind.UInt8 or ILOperandKind.ShortVariable && operand is < 0 or > byte.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(operand));

        if (kind is ILOperandKind.Variable && operand is < 0 or > ushort.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(operand));

        if (kind is not (ILOperandKind.Int8 or ILOperandKind.UInt8 or ILOperandKind.Int32 or ILOperandKind.Token or ILOperandKind.ShortVariable or ILOperandKind.Variable))
            throw new ArgumentException($"{opCode} doesn't take an int operand", nameof(opCode));

        return new(opCode, operand, -1);
    }

    public static ILInstruction Create(ILOpCode opCode, EntityHandle token) => Validate(new(opCode, MetadataTokens.GetToken(token), -1), ILOperandKind.Token);

    public static ILInstruction Create(ILOpCode opCode, long operand) => Validate(new(opCode, operand, -1), ILOperandKind.Int64);

    public static ILInstruction Create(ILOpCode opCode, float operand) => Validate(new(opCode, operand, -1), ILOperandKind.Float32);

    public static ILInstruction Create(ILOpCode opCode, double operand) => Validate(new(opCode, operand, -1), ILOperandKind.Float64);

    public static ILInstruction Create(ILOpCode opCode, string operand) => Validate(new(opCode, operand, -1), ILOperandKind.UserString);

    public static ILInstruction Create(ILOpCode opCode, ILInstruction target)
    {
        var kind = ILOpCodes.Get(opCode).Operand;
        if (kind is not (ILOperandKind.Branch or ILOperandKind.ShortBranch))
            throw new ArgumentException($"{opCode} isn't a branch", nameof(opCode));

        return new(opCode, target, -1);
    }

    public static ILInstruction Create(ILOpCode opCode, ILInstruction[] targets) => Validate(new(opCode, targets, -1), ILOperandKind.Switch);

    /// <summary>Shortest form of <c>ldc.i4</c>.</summary>
    public static ILInstruction LoadInt32(int value) => value switch
    {
        -1 => Create(ILOpCode.Ldc_i4_m1),
        >= 0 and <= 8 => Create((ILOpCode)((int)ILOpCode.Ldc_i4_0 + value)),
        >= sbyte.MinValue and <= sbyte.MaxValue => Create(ILOpCode.Ldc_i4_s, value),
        _ => Create(ILOpCode.Ldc_i4, value),
    };

    /// <summary>Shortest form of <c>ldloc</c>.</summary>
    public static ILInstruction LoadLocal(int index) => index switch
    {
        <= 3 => Create((ILOpCode)((int)ILOpCode.Ldloc_0 + index)),
        <= byte.MaxValue => Create(ILOpCode.Ldloc_s, index),
        _ => Create(ILOpCode.Ldloc, index),
    };

    /// <summary>Shortest form of <c>stloc</c>.</summary>
    public static ILInstruction StoreLocal(int index) => index switch
    {
        <= 3 => Create((ILOpCode)((int)ILOpCode.Stloc_0 + index)),
        <= byte.MaxValue => Create(ILOpCode.Stloc_s, index),
        _ => Create(ILOpCode.Stloc, index),
    };

    /// <summary>Size of the instruction in bytes when encoded with <paramref name="opCode"/>.</summary>
    internal int GetSize(ILOpCode opCode)
    {
        var info = ILOpCodes.Get(opCode);
        var size = info.Size + ILOpCodes.GetOperandSize(info.Operand);
        if (info.Operand == ILOperandKind.Switch)
        {
            size += 4 * SwitchTargets.Length;
        }

        return size;
    }

    public override string ToString()
    {
        var prefix = IsInserted ? "IL_new" : "IL_" + OriginalOffset.ToString("X4", CultureInfo.InvariantCulture);
        var operand = Operand switch
        {
            null => "",
            ILInstruction target => " " + Describe(target),
            ILInstruction[] targets => " (" + string.Join(", ", targets.Select(Describe)) + ")",
            string value => " \"" + value + "\"",
            int value when Info.Operand == ILOperandKind.Token => " 0x" + value.ToString("X8", CultureInfo.InvariantCulture),
            IFormattable value => " " + value.ToString(format: null, CultureInfo.InvariantCulture),
            _ => " " + Operand,
        };
        return prefix + ": " + Info.Name + operand;

        static string Describe(ILInstruction target) => target.IsInserted ? "IL_new" : "IL_" + target.OriginalOffset.ToString("X4", CultureInfo.InvariantCulture);
    }

    private static ILInstruction Validate(ILInstruction instruction, ILOperandKind expected)
    {
        var actual = ILOpCodes.Get(instruction.OpCode).Operand;
        if (actual != expected && !(expected == ILOperandKind.UserString && actual == ILOperandKind.UserString))
            throw new ArgumentException($"{instruction.OpCode} expects a {actual} operand, not {expected}", nameof(instruction));

        return instruction;
    }
}
