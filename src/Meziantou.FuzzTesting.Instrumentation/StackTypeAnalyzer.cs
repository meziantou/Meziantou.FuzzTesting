using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Meziantou.FuzzTesting.Instrumentation;

/// <summary>The type of a value on the evaluation stack, as far as comparisons are concerned.</summary>
internal enum StackType : byte
{
    Unknown,
    Int32,
    Int64,
    NativeInt,
    Float,

    /// <summary>Object reference, managed pointer or value type.</summary>
    Other,
}

/// <summary>
/// Computes the types on the evaluation stack before each instruction, by abstract interpretation over the control flow.
/// Only the categories needed to instrument comparisons are tracked.
/// </summary>
internal static class StackTypeAnalyzer
{
    /// <summary>
    /// Returns the stack (bottom first) before each reachable instruction, or <see langword="null"/> if the method
    /// can't be analyzed (unexpected IL).
    /// </summary>
    public static Dictionary<Instruction, StackType[]>? Analyze(MethodDefinition method)
    {
        var body = method.Body;
        var states = new Dictionary<Instruction, StackType[]>();
        var work = new Stack<Instruction>();

        Merge(body.Instructions[0], []);
        foreach (var handler in body.ExceptionHandlers)
        {
            switch (handler.HandlerType)
            {
                case ExceptionHandlerType.Catch:
                    Merge(handler.HandlerStart, [StackType.Other]);
                    break;
                case ExceptionHandlerType.Filter:
                    Merge(handler.FilterStart, [StackType.Other]);
                    Merge(handler.HandlerStart, [StackType.Other]);
                    break;
                default:
                    Merge(handler.HandlerStart, []);
                    break;
            }
        }

        var stack = new List<StackType>();
        while (work.Count > 0)
        {
            var instruction = work.Pop();
            stack.Clear();
            stack.AddRange(states[instruction]);
            if (!Apply(method, instruction, stack))
                return null;

            var flow = instruction.OpCode.FlowControl;
            switch (flow)
            {
                case FlowControl.Branch:
                    if (instruction.OpCode.Code is Code.Leave or Code.Leave_S)
                    {
                        Merge((Instruction)instruction.Operand, []);
                    }
                    else
                    {
                        Merge((Instruction)instruction.Operand, [.. stack]);
                    }

                    break;

                case FlowControl.Cond_Branch:
                    if (instruction.Operand is Instruction[] targets)
                    {
                        foreach (var target in targets)
                        {
                            Merge(target, [.. stack]);
                        }
                    }
                    else
                    {
                        Merge((Instruction)instruction.Operand, [.. stack]);
                    }

                    if (instruction.Next is not null)
                    {
                        Merge(instruction.Next, [.. stack]);
                    }

                    break;

                case FlowControl.Return or FlowControl.Throw:
                    break;

                default:
                    if (instruction.Next is not null)
                    {
                        Merge(instruction.Next, [.. stack]);
                    }

                    break;
            }
        }

        return states;

        void Merge(Instruction? target, StackType[] incoming)
        {
            if (target is null)
                return;

            if (!states.TryGetValue(target, out var existing))
            {
                states[target] = incoming;
                work.Push(target);
                return;
            }

            if (existing.Length != incoming.Length)
            {
                // Invalid IL or unsupported construct: forget the types at this point
                var unknown = new StackType[Math.Min(existing.Length, incoming.Length)];
                if (!existing.AsSpan().SequenceEqual(unknown))
                {
                    states[target] = unknown;
                    work.Push(target);
                }

                return;
            }

            var changed = false;
            var merged = existing.ToArray();
            for (var i = 0; i < merged.Length; i++)
            {
                if (merged[i] != incoming[i] && merged[i] != StackType.Unknown)
                {
                    merged[i] = StackType.Unknown;
                    changed = true;
                }
            }

            if (changed)
            {
                states[target] = merged;
                work.Push(target);
            }
        }
    }

    private static bool Apply(MethodDefinition method, Instruction instruction, List<StackType> stack)
    {
        var popCount = GetPopCount(method, instruction, stack.Count);
        if (popCount < 0 || popCount > stack.Count)
            return false;

        var popped = stack.GetRange(stack.Count - popCount, popCount); // Bottom first
        stack.RemoveRange(stack.Count - popCount, popCount);

        var opCode = instruction.OpCode;
        switch (opCode.StackBehaviourPush)
        {
            case StackBehaviour.Push0:
                break;

            case StackBehaviour.Push1_push1: // dup
                if (popped.Count != 1)
                    return false;

                stack.Add(popped[0]);
                stack.Add(popped[0]);
                break;

            case StackBehaviour.Pushi:
                stack.Add(GetPushiType(opCode.Code));
                break;

            case StackBehaviour.Pushi8:
                stack.Add(StackType.Int64);
                break;

            case StackBehaviour.Pushr4 or StackBehaviour.Pushr8:
                stack.Add(StackType.Float);
                break;

            case StackBehaviour.Pushref:
                stack.Add(StackType.Other);
                break;

            case StackBehaviour.Push1:
                stack.Add(GetPush1Type(method, instruction, popped));
                break;

            case StackBehaviour.Varpush:
                if (instruction.Operand is MethodReference called)
                {
                    if (opCode.Code == Code.Newobj)
                    {
                        stack.Add(FromType(called.DeclaringType));
                    }
                    else if (called.ReturnType.MetadataType != MetadataType.Void)
                    {
                        stack.Add(FromType(called.ReturnType));
                    }
                }
                else if (instruction.Operand is CallSite callSite)
                {
                    if (callSite.ReturnType.MetadataType != MetadataType.Void)
                    {
                        stack.Add(FromType(callSite.ReturnType));
                    }
                }
                else
                {
                    return false;
                }

                break;

            default:
                return false;
        }

        return true;
    }

    /// <summary>
    /// The type pushed by an instruction declared as pushing a "native int" in the opcode table. The table predates
    /// the distinction: object references (<c>isinst</c>), managed pointers (<c>ldloca</c>, <c>ldflda</c>, ...) and
    /// handles (<c>ldtoken</c>) are also declared that way.
    /// </summary>
    private static StackType GetPushiType(Code code) => code switch
    {
        Code.Isinst or Code.Ldloca or Code.Ldloca_S or Code.Ldarga or Code.Ldarga_S or Code.Ldflda or Code.Ldsflda or Code.Ldelema or Code.Unbox
            or Code.Ldtoken or Code.Refanyval or Code.Refanytype or Code.Arglist => StackType.Other,
        Code.Ldind_I or Code.Ldelem_I or Code.Ldlen or Code.Ldftn or Code.Ldvirtftn or Code.Localloc
            or Code.Conv_I or Code.Conv_U or Code.Conv_Ovf_I or Code.Conv_Ovf_U or Code.Conv_Ovf_I_Un or Code.Conv_Ovf_U_Un => StackType.NativeInt,
        _ => StackType.Int32,
    };

    internal static int GetPopCount(MethodDefinition method, Instruction instruction, int stackSize)
    {
        var opCode = instruction.OpCode;
        switch (opCode.StackBehaviourPop)
        {
            case StackBehaviour.Pop0:
                return 0;
            case StackBehaviour.Pop1 or StackBehaviour.Popi or StackBehaviour.Popref:
                return 1;
            case StackBehaviour.Pop1_pop1 or StackBehaviour.Popi_pop1 or StackBehaviour.Popi_popi or StackBehaviour.Popi_popi8
                or StackBehaviour.Popi_popr4 or StackBehaviour.Popi_popr8 or StackBehaviour.Popref_pop1 or StackBehaviour.Popref_popi:
                return 2;
            case StackBehaviour.Popi_popi_popi or StackBehaviour.Popref_popi_popi or StackBehaviour.Popref_popi_popi8
                or StackBehaviour.Popref_popi_popr4 or StackBehaviour.Popref_popi_popr8 or StackBehaviour.Popref_popi_popref:
                return 3;
            case StackBehaviour.PopAll:
                return stackSize;
            case StackBehaviour.Varpop:
                if (opCode.Code == Code.Ret)
                    return method.ReturnType.MetadataType == MetadataType.Void ? 0 : 1;

                if (instruction.Operand is MethodReference called)
                    return called.Parameters.Count + (called.HasThis && opCode.Code != Code.Newobj ? 1 : 0);

                if (instruction.Operand is CallSite callSite)
                    return callSite.Parameters.Count + (callSite.HasThis ? 1 : 0) + 1; // + function pointer

                return -1;
            default:
                return -1;
        }
    }

    private static StackType GetPush1Type(MethodDefinition method, Instruction instruction, List<StackType> popped)
    {
        switch (instruction.OpCode.Code)
        {
            case Code.Ldarg:
                {
                    var parameter = (ParameterDefinition)instruction.Operand;
                    return parameter == method.Body.ThisParameter ? StackType.Other : FromType(parameter.ParameterType);
                }

            case Code.Ldloc:
                return FromType(((VariableDefinition)instruction.Operand).VariableType);

            case Code.Ldfld or Code.Ldsfld:
                return FromType(((FieldReference)instruction.Operand).FieldType);

            case Code.Ldobj or Code.Ldelem_Any or Code.Unbox_Any:
                return FromType((TypeReference)instruction.Operand);

            case Code.Add or Code.Sub or Code.Mul or Code.Div or Code.Div_Un or Code.Rem or Code.Rem_Un or Code.And or Code.Or or Code.Xor
                or Code.Add_Ovf or Code.Add_Ovf_Un or Code.Sub_Ovf or Code.Sub_Ovf_Un or Code.Mul_Ovf or Code.Mul_Ovf_Un:
                return popped.Count == 2 ? Combine(popped[0], popped[1]) : StackType.Unknown;

            case Code.Shl or Code.Shr or Code.Shr_Un:
                return popped.Count == 2 ? popped[0] : StackType.Unknown;

            case Code.Neg or Code.Not:
                return popped.Count == 1 ? popped[0] : StackType.Unknown;

            case Code.Ckfinite:
                return StackType.Float;

            default:
                return StackType.Other;
        }
    }

    private static StackType Combine(StackType a, StackType b)
    {
        if (a == b)
            return a;

        if (a is StackType.Unknown || b is StackType.Unknown)
            return StackType.Unknown;

        // int32 + native int = native int (pointer arithmetic)
        if ((a == StackType.NativeInt && b == StackType.Int32) || (a == StackType.Int32 && b == StackType.NativeInt))
            return StackType.NativeInt;

        // Managed pointer arithmetic
        if (a == StackType.Other || b == StackType.Other)
            return StackType.Other;

        return StackType.Unknown;
    }

    internal static StackType FromType(TypeReference type)
    {
        switch (type)
        {
            case ByReferenceType:
                return StackType.Other;
            case PointerType or FunctionPointerType:
                return StackType.NativeInt;
            case RequiredModifierType required:
                return FromType(required.ElementType);
            case OptionalModifierType optional:
                return FromType(optional.ElementType);
            case PinnedType pinned:
                return FromType(pinned.ElementType);
            case GenericParameter:
                return StackType.Unknown;
        }

        switch (type.MetadataType)
        {
            case MetadataType.Boolean or MetadataType.Char or MetadataType.SByte or MetadataType.Byte or MetadataType.Int16
                or MetadataType.UInt16 or MetadataType.Int32 or MetadataType.UInt32:
                return StackType.Int32;
            case MetadataType.Int64 or MetadataType.UInt64:
                return StackType.Int64;
            case MetadataType.IntPtr or MetadataType.UIntPtr:
                return StackType.NativeInt;
            case MetadataType.Single or MetadataType.Double:
                return StackType.Float;
            case MetadataType.Var or MetadataType.MVar:
                return StackType.Unknown;
            case MetadataType.ValueType:
                return FromValueType(type);
            case MetadataType.Class:
                // A type reference not encoded as a value type can still be an enum (e.g. in a field signature)
                return type.IsValueType ? FromValueType(type) : StackType.Other;
            default:
                return StackType.Other;
        }
    }

    private static StackType FromValueType(TypeReference type)
    {
        TypeDefinition? definition;
        try
        {
            definition = type.Resolve();
        }
        catch (AssemblyResolutionException)
        {
            return StackType.Unknown;
        }

        if (definition is null)
            return StackType.Unknown;

        if (definition.IsEnum)
        {
            var valueField = definition.Fields.FirstOrDefault(f => !f.IsStatic);
            return valueField is null ? StackType.Unknown : FromType(valueField.FieldType);
        }

        return StackType.Other;
    }
}
