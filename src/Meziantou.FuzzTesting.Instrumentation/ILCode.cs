using System.Reflection.Metadata;
using Meziantou.FuzzTesting.Metadata.IL;

namespace Meziantou.FuzzTesting.Instrumentation;

/// <summary>Opcode helpers: the macro forms (<c>ldarg.0</c>, <c>ldloc.s</c>, <c>brtrue.s</c>...) are read as their canonical form.</summary>
internal static class ILCode
{
    /// <summary>The opcode with its macro form removed: <c>ldarg.0</c>/<c>ldarg.s</c> → <c>ldarg</c>, <c>ldc.i4.1</c> → <c>ldc.i4</c>, <c>br.s</c> → <c>br</c>.</summary>
    public static ILOpCode Canonical(ILOpCode code) => code switch
    {
        ILOpCode.Ldarg_0 or ILOpCode.Ldarg_1 or ILOpCode.Ldarg_2 or ILOpCode.Ldarg_3 or ILOpCode.Ldarg_s => ILOpCode.Ldarg,
        ILOpCode.Ldarga_s => ILOpCode.Ldarga,
        ILOpCode.Starg_s => ILOpCode.Starg,
        ILOpCode.Ldloc_0 or ILOpCode.Ldloc_1 or ILOpCode.Ldloc_2 or ILOpCode.Ldloc_3 or ILOpCode.Ldloc_s => ILOpCode.Ldloc,
        ILOpCode.Stloc_0 or ILOpCode.Stloc_1 or ILOpCode.Stloc_2 or ILOpCode.Stloc_3 or ILOpCode.Stloc_s => ILOpCode.Stloc,
        ILOpCode.Ldloca_s => ILOpCode.Ldloca,
        ILOpCode.Ldc_i4_m1 or ILOpCode.Ldc_i4_0 or ILOpCode.Ldc_i4_1 or ILOpCode.Ldc_i4_2 or ILOpCode.Ldc_i4_3 or ILOpCode.Ldc_i4_4
            or ILOpCode.Ldc_i4_5 or ILOpCode.Ldc_i4_6 or ILOpCode.Ldc_i4_7 or ILOpCode.Ldc_i4_8 or ILOpCode.Ldc_i4_s => ILOpCode.Ldc_i4,
        _ => ILOpCodes.GetLongBranch(code),
    };

    public static ILOpCode Canonical(ILInstruction instruction) => Canonical(instruction.OpCode);

    /// <summary>Index of the argument or local of <c>ldarg</c>/<c>starg</c>/<c>ldarga</c>/<c>ldloc</c>/<c>stloc</c>/<c>ldloca</c>, whatever the form.</summary>
    public static int GetVariableIndex(ILInstruction instruction) => instruction.OpCode switch
    {
        ILOpCode.Ldarg_0 or ILOpCode.Ldloc_0 or ILOpCode.Stloc_0 => 0,
        ILOpCode.Ldarg_1 or ILOpCode.Ldloc_1 or ILOpCode.Stloc_1 => 1,
        ILOpCode.Ldarg_2 or ILOpCode.Ldloc_2 or ILOpCode.Stloc_2 => 2,
        ILOpCode.Ldarg_3 or ILOpCode.Ldloc_3 or ILOpCode.Stloc_3 => 3,
        _ => (int)instruction.Operand!,
    };

    /// <summary>Value of a <c>ldc.i4</c>, whatever the form.</summary>
    public static bool TryGetInt32(ILInstruction instruction, out int value)
    {
        switch (instruction.OpCode)
        {
            case ILOpCode.Ldc_i4_m1:
                value = -1;
                return true;
            case >= ILOpCode.Ldc_i4_0 and <= ILOpCode.Ldc_i4_8:
                value = instruction.OpCode - ILOpCode.Ldc_i4_0;
                return true;
            case ILOpCode.Ldc_i4_s or ILOpCode.Ldc_i4:
                value = (int)instruction.Operand!;
                return true;
            default:
                value = 0;
                return false;
        }
    }

    public static ILInstruction Ldc(int value) => ILInstruction.LoadInt32(value);

    public static ILInstruction Call(EntityHandle method) => ILInstruction.Create(ILOpCode.Call, method);

    public static ILInstruction Dup() => ILInstruction.Create(ILOpCode.Dup);
}
