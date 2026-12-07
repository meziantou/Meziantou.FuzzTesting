using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;

namespace Meziantou.FuzzTesting.Metadata.IL;

/// <summary>Kind of operand that follows an opcode in the IL stream.</summary>
public enum ILOperandKind
{
    None,
    Int8,
    UInt8,
    Int32,
    Int64,
    Float32,
    Float64,
    Token,
    UserString,
    ShortBranch,
    Branch,
    Switch,
    ShortVariable,
    Variable,
}

/// <summary>How an opcode changes the control flow.</summary>
public enum ILFlowKind
{
    Next,
    Branch,
    ConditionalBranch,
    Call,
    Return,
    Throw,
    Meta,
}

/// <summary>Static description of one opcode: operand, flow and stack behavior.</summary>
public sealed class ILOpCodeInfo
{
    internal ILOpCodeInfo(ILOpCode code, string name, int size, ILOperandKind operand, ILFlowKind flow, int pop, int push, OpCode emitOpCode)
    {
        FlowControl = emitOpCode.FlowControl;
        StackBehaviourPop = emitOpCode.StackBehaviourPop;
        StackBehaviourPush = emitOpCode.StackBehaviourPush;
        IsPrefixType = emitOpCode.OpCodeType == OpCodeType.Prefix;
        Code = code;
        Name = name;
        Size = size;
        Operand = operand;
        Flow = flow;
        Pop = pop;
        Push = push;
    }

    public ILOpCode Code { get; }
    public string Name { get; }

    /// <summary>Size of the opcode itself (1 or 2 bytes), without the operand.</summary>
    public int Size { get; }
    public ILOperandKind Operand { get; }
    public ILFlowKind Flow { get; }

    /// <summary>Number of values popped, or -1 when it depends on a signature (calls, ret).</summary>
    public int Pop { get; }

    /// <summary>Number of values pushed, or -1 when it depends on a signature (calls).</summary>
    public int Push { get; }

    /// <summary>Flow control, as described by <see cref="OpCode.FlowControl"/> (<c>jmp</c> is a call there).</summary>
    public FlowControl FlowControl { get; }

    /// <summary>How the opcode pops the stack, as described by <see cref="OpCode.StackBehaviourPop"/>.</summary>
    public StackBehaviour StackBehaviourPop { get; }

    /// <summary>How the opcode pushes on the stack, as described by <see cref="OpCode.StackBehaviourPush"/>.</summary>
    public StackBehaviour StackBehaviourPush { get; }

    /// <summary>The opcode is a prefix (<see cref="OpCodeType.Prefix"/>): <c>constrained.</c>, <c>tail.</c>, <c>volatile.</c>...</summary>
    public bool IsPrefixType { get; }

    /// <summary>The instruction never falls through to the next one.</summary>
    public bool EndsBlock => Flow is ILFlowKind.Branch or ILFlowKind.Return or ILFlowKind.Throw;

    public bool IsPrefix => Flow == ILFlowKind.Meta;

    public override string ToString() => Name;
}

/// <summary>Opcode table. It's built from the <see cref="OpCodes"/> metadata shipped with the runtime.</summary>
public static class ILOpCodes
{
    private static readonly ILOpCodeInfo?[] OneByte = new ILOpCodeInfo?[256];
    private static readonly ILOpCodeInfo?[] TwoBytes = new ILOpCodeInfo?[256];

#pragma warning disable CA1810 // Initialize reference type static fields inline
    static ILOpCodes()
#pragma warning restore CA1810
    {
        foreach (var field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            var opCode = (OpCode)field.GetValue(null)!;
            var value = unchecked((ushort)opCode.Value);
            var info = new ILOpCodeInfo(
                (ILOpCode)value,
                opCode.Name ?? field.Name,
                opCode.Size,
                GetOperandKind(opCode),
                GetFlow(opCode),
                GetPop(opCode.StackBehaviourPop),
                GetPush(opCode.StackBehaviourPush),
                opCode);
            if (opCode.Size == 1)
            {
                OneByte[value] = info;
            }
            else
            {
                TwoBytes[value & 0xFF] = info;
            }
        }
    }

    public static ILOpCodeInfo Get(ILOpCode code)
    {
        var value = (ushort)code;
        var info = value <= 0xFF ? OneByte[value] : (value >> 8) == 0xFE ? TwoBytes[value & 0xFF] : null;
        return info ?? throw new BadImageFormatException($"Unknown opcode 0x{value:X4}");
    }

    public static bool TryGet(ushort value, out ILOpCodeInfo info)
    {
        var result = value <= 0xFF ? OneByte[value] : (value >> 8) == 0xFE ? TwoBytes[value & 0xFF] : null;
        info = result!;
        return result is not null;
    }

    /// <summary>Size of the operand in bytes (switch: header only, add 4 per target).</summary>
    public static int GetOperandSize(ILOperandKind kind) => kind switch
    {
        ILOperandKind.None => 0,
        ILOperandKind.Int8 or ILOperandKind.UInt8 or ILOperandKind.ShortBranch or ILOperandKind.ShortVariable => 1,
        ILOperandKind.Variable => 2,
        ILOperandKind.Int32 or ILOperandKind.Float32 or ILOperandKind.Token or ILOperandKind.UserString or ILOperandKind.Branch or ILOperandKind.Switch => 4,
        ILOperandKind.Int64 or ILOperandKind.Float64 => 8,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>Long form of a short branch (br.s → br, leave.s → leave).</summary>
    public static ILOpCode GetLongBranch(ILOpCode code)
    {
        if (code is >= ILOpCode.Br_s and <= ILOpCode.Blt_un_s)
            return code + (ILOpCode.Br - ILOpCode.Br_s);

        if (code == ILOpCode.Leave_s)
            return ILOpCode.Leave;

        return code;
    }

    /// <summary>Short form of a branch (br → br.s, leave → leave.s).</summary>
    public static ILOpCode GetShortBranch(ILOpCode code)
    {
        if (code is >= ILOpCode.Br and <= ILOpCode.Blt_un)
            return code - (ILOpCode.Br - ILOpCode.Br_s);

        if (code == ILOpCode.Leave)
            return ILOpCode.Leave_s;

        return code;
    }

    private static ILOperandKind GetOperandKind(OpCode opCode)
    {
        if (opCode.Value == OpCodes.Ldstr.Value)
            return ILOperandKind.UserString;

        return opCode.OperandType switch
        {
            OperandType.InlineNone => ILOperandKind.None,
            OperandType.ShortInlineI => opCode.Value == OpCodes.Ldc_I4_S.Value ? ILOperandKind.Int8 : ILOperandKind.UInt8, // unaligned.
            OperandType.InlineI => ILOperandKind.Int32,
            OperandType.InlineI8 => ILOperandKind.Int64,
            OperandType.ShortInlineR => ILOperandKind.Float32,
            OperandType.InlineR => ILOperandKind.Float64,
            OperandType.InlineBrTarget => ILOperandKind.Branch,
            OperandType.ShortInlineBrTarget => ILOperandKind.ShortBranch,
            OperandType.InlineSwitch => ILOperandKind.Switch,
            OperandType.InlineVar => ILOperandKind.Variable,
            OperandType.ShortInlineVar => ILOperandKind.ShortVariable,
            OperandType.InlineField or OperandType.InlineMethod or OperandType.InlineSig or OperandType.InlineTok or OperandType.InlineType => ILOperandKind.Token,
#pragma warning disable CS0618 // InlinePhi is obsolete
            OperandType.InlinePhi => throw new NotSupportedException("phi"),
#pragma warning restore CS0618
            OperandType.InlineString => ILOperandKind.UserString,
            _ => throw new NotSupportedException(opCode.OperandType.ToString()),
        };
    }

    private static ILFlowKind GetFlow(OpCode opCode) => opCode.FlowControl switch
    {
        FlowControl.Branch => ILFlowKind.Branch,
        FlowControl.Cond_Branch => ILFlowKind.ConditionalBranch,
        FlowControl.Call => opCode.Value == OpCodes.Jmp.Value ? ILFlowKind.Return : ILFlowKind.Call,
        FlowControl.Return => ILFlowKind.Return, // ret, endfinally, endfilter
        FlowControl.Throw => ILFlowKind.Throw,
        FlowControl.Meta => ILFlowKind.Meta,
        _ => ILFlowKind.Next,
    };

    private static int GetPop(StackBehaviour behaviour) => behaviour switch
    {
        StackBehaviour.Pop0 => 0,
        StackBehaviour.Pop1 or StackBehaviour.Popi or StackBehaviour.Popref => 1,
        StackBehaviour.Pop1_pop1 or StackBehaviour.Popi_pop1 or StackBehaviour.Popi_popi or StackBehaviour.Popi_popi8
            or StackBehaviour.Popi_popr4 or StackBehaviour.Popi_popr8 or StackBehaviour.Popref_pop1 or StackBehaviour.Popref_popi => 2,
        StackBehaviour.Popi_popi_popi or StackBehaviour.Popref_popi_popi or StackBehaviour.Popref_popi_popi8 or StackBehaviour.Popref_popi_popr4
            or StackBehaviour.Popref_popi_popr8 or StackBehaviour.Popref_popi_popref or StackBehaviour.Popref_popi_pop1 => 3,
        StackBehaviour.Varpop => -1,
        _ => 0,
    };

    private static int GetPush(StackBehaviour behaviour) => behaviour switch
    {
        StackBehaviour.Push0 => 0,
        StackBehaviour.Push1 or StackBehaviour.Pushi or StackBehaviour.Pushi8 or StackBehaviour.Pushr4 or StackBehaviour.Pushr8 or StackBehaviour.Pushref => 1,
        StackBehaviour.Push1_push1 => 2,
        StackBehaviour.Varpush => -1,
        _ => 0,
    };
}
