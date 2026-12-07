using System.Collections.Immutable;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using Meziantou.FuzzTesting.Metadata;
using Meziantou.FuzzTesting.Metadata.IL;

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
    /// can't be analyzed (unexpected IL). Must be called on the original body.
    /// </summary>
    public static Dictionary<ILInstruction, StackType[]>? Analyze(InstrumentedMethod method)
    {
        var body = method.Body;
        var states = new Dictionary<ILInstruction, StackType[]>(ReferenceEqualityComparer.Instance);
        var work = new Stack<ILInstruction>();

        Merge(method.Original[0], []);
        foreach (var region in body.ExceptionRegions)
        {
            switch (region.Kind)
            {
                case ExceptionRegionKind.Catch:
                    Merge(region.HandlerStart, [StackType.Other]);
                    break;
                case ExceptionRegionKind.Filter:
                    Merge(region.FilterStart, [StackType.Other]);
                    Merge(region.HandlerStart, [StackType.Other]);
                    break;
                default:
                    Merge(region.HandlerStart, []);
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

            var next = method.GetOriginalNext(instruction);
            switch (instruction.Info.FlowControl)
            {
                case FlowControl.Branch:
                    if (instruction.OpCode is ILOpCode.Leave or ILOpCode.Leave_s)
                    {
                        Merge(instruction.BranchTarget, []);
                    }
                    else
                    {
                        Merge(instruction.BranchTarget, [.. stack]);
                    }

                    break;

                case FlowControl.Cond_Branch:
                    if (instruction.Operand is ILInstruction[] targets)
                    {
                        foreach (var target in targets)
                        {
                            Merge(target, [.. stack]);
                        }
                    }
                    else
                    {
                        Merge(instruction.BranchTarget, [.. stack]);
                    }

                    Merge(next, [.. stack]);
                    break;

                case FlowControl.Return or FlowControl.Throw:
                    break;

                default:
                    Merge(next, [.. stack]);
                    break;
            }
        }

        return states;

        void Merge(ILInstruction? target, StackType[] incoming)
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

    private static bool Apply(InstrumentedMethod method, ILInstruction instruction, List<StackType> stack)
    {
        var popCount = GetPopCount(method, instruction, stack.Count);
        if (popCount < 0 || popCount > stack.Count)
            return false;

        var popped = stack.GetRange(stack.Count - popCount, popCount); // Bottom first
        stack.RemoveRange(stack.Count - popCount, popCount);

        var info = instruction.Info;
        switch (info.StackBehaviourPush)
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
                stack.Add(GetPushiType(instruction.OpCode));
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
                var call = method.GetCall(instruction);
                if (call is null)
                    return false;

                if (instruction.OpCode == ILOpCode.Newobj)
                {
                    stack.Add(call.DeclaringType);
                }
                else if (call.ReturnsValue)
                {
                    stack.Add(call.ReturnType);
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
    private static StackType GetPushiType(ILOpCode code) => code switch
    {
        ILOpCode.Isinst or ILOpCode.Ldloca or ILOpCode.Ldloca_s or ILOpCode.Ldarga or ILOpCode.Ldarga_s or ILOpCode.Ldflda or ILOpCode.Ldsflda or ILOpCode.Ldelema or ILOpCode.Unbox
            or ILOpCode.Ldtoken or ILOpCode.Refanyval or ILOpCode.Refanytype or ILOpCode.Arglist => StackType.Other,
        ILOpCode.Ldind_i or ILOpCode.Ldelem_i or ILOpCode.Ldlen or ILOpCode.Ldftn or ILOpCode.Ldvirtftn or ILOpCode.Localloc
            or ILOpCode.Conv_i or ILOpCode.Conv_u or ILOpCode.Conv_ovf_i or ILOpCode.Conv_ovf_u or ILOpCode.Conv_ovf_i_un or ILOpCode.Conv_ovf_u_un => StackType.NativeInt,
        _ => StackType.Int32,
    };

    internal static int GetPopCount(InstrumentedMethod method, ILInstruction instruction, int stackSize)
    {
        // leave empties the evaluation stack (the opcode table of System.Reflection.Emit says "pop0")
        if (instruction.OpCode is ILOpCode.Leave or ILOpCode.Leave_s)
            return stackSize;

        switch (instruction.Info.StackBehaviourPop)
        {
            case StackBehaviour.Pop0:
                return 0;
            case StackBehaviour.Pop1 or StackBehaviour.Popi or StackBehaviour.Popref:
                return 1;
            case StackBehaviour.Pop1_pop1 or StackBehaviour.Popi_pop1 or StackBehaviour.Popi_popi or StackBehaviour.Popi_popi8
                or StackBehaviour.Popi_popr4 or StackBehaviour.Popi_popr8 or StackBehaviour.Popref_pop1 or StackBehaviour.Popref_popi:
                return 2;
            case StackBehaviour.Popi_popi_popi or StackBehaviour.Popref_popi_popi or StackBehaviour.Popref_popi_popi8
                or StackBehaviour.Popref_popi_popr4 or StackBehaviour.Popref_popi_popr8 or StackBehaviour.Popref_popi_popref or StackBehaviour.Popref_popi_pop1:
                return 3;
            case StackBehaviour.Varpop:
                if (instruction.OpCode == ILOpCode.Ret)
                    return method.ReturnsValue ? 1 : 0;

                var call = method.GetCall(instruction);
                if (call is null)
                    return -1;

                if (instruction.OpCode == ILOpCode.Calli)
                    return call.ParameterCount + (call.HasThis ? 1 : 0) + 1; // + function pointer

                return call.ParameterCount + (call.HasThis && instruction.OpCode != ILOpCode.Newobj ? 1 : 0);
            default:
                return -1;
        }
    }

    private static StackType GetPush1Type(InstrumentedMethod method, ILInstruction instruction, List<StackType> popped)
    {
        switch (ILCode.Canonical(instruction))
        {
            case ILOpCode.Ldarg:
                return method.GetArgumentType(ILCode.GetVariableIndex(instruction));

            case ILOpCode.Ldloc:
                return method.GetLocalType(ILCode.GetVariableIndex(instruction));

            case ILOpCode.Ldfld or ILOpCode.Ldsfld:
                return method.Types.GetFieldType(instruction.TokenHandle);

            case ILOpCode.Ldobj or ILOpCode.Ldelem or ILOpCode.Unbox_any:
                return method.Types.FromTypeToken(instruction.TokenHandle);

            case ILOpCode.Add or ILOpCode.Sub or ILOpCode.Mul or ILOpCode.Div or ILOpCode.Div_un or ILOpCode.Rem or ILOpCode.Rem_un or ILOpCode.And or ILOpCode.Or or ILOpCode.Xor
                or ILOpCode.Add_ovf or ILOpCode.Add_ovf_un or ILOpCode.Sub_ovf or ILOpCode.Sub_ovf_un or ILOpCode.Mul_ovf or ILOpCode.Mul_ovf_un:
                return popped.Count == 2 ? Combine(popped[0], popped[1]) : StackType.Unknown;

            case ILOpCode.Shl or ILOpCode.Shr or ILOpCode.Shr_un:
                return popped.Count == 2 ? popped[0] : StackType.Unknown;

            case ILOpCode.Neg or ILOpCode.Not:
                return popped.Count == 1 ? popped[0] : StackType.Unknown;

            case ILOpCode.Ckfinite:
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
}

/// <summary>Decodes signatures directly into <see cref="StackType"/>.</summary>
/// <remarks>
/// Enums are resolved to their underlying type; other value types are <see cref="StackType.Other"/>, and value types that
/// can't be resolved are <see cref="StackType.Unknown"/>. Generic parameters are <see cref="StackType.Unknown"/>.
/// </remarks>
internal sealed class StackTypeProvider(MetadataReader reader, MetadataTypeResolver? resolver) : ISignatureTypeProvider<StackType, object?>
{
    private const byte RawValueType = 0x11;
    private const byte RawClass = 0x12;

    private readonly Dictionary<EntityHandle, StackType> _valueTypes = [];
    private readonly Dictionary<EntityHandle, StackType> _fieldTypes = [];
    private readonly Dictionary<EntityHandle, StackType> _tokenTypes = [];

    public MetadataReader Reader => reader;

    public static StackType FromTypeCode(SignatureTypeCode typeCode) => typeCode switch
    {
        SignatureTypeCode.Boolean or SignatureTypeCode.Char or SignatureTypeCode.SByte or SignatureTypeCode.Byte or SignatureTypeCode.Int16
            or SignatureTypeCode.UInt16 or SignatureTypeCode.Int32 or SignatureTypeCode.UInt32 => StackType.Int32,
        SignatureTypeCode.Int64 or SignatureTypeCode.UInt64 => StackType.Int64,
        SignatureTypeCode.IntPtr or SignatureTypeCode.UIntPtr => StackType.NativeInt,
        SignatureTypeCode.Single or SignatureTypeCode.Double => StackType.Float,
        _ => StackType.Other,
    };

    /// <summary>Type of a FieldDef or field MemberRef (not substituted for generic instances, like Cecil's <c>FieldReference.FieldType</c>).</summary>
    public StackType GetFieldType(EntityHandle field)
    {
        if (_fieldTypes.TryGetValue(field, out var result))
            return result;

        result = field.Kind switch
        {
            HandleKind.FieldDefinition => reader.GetFieldDefinition((FieldDefinitionHandle)field).DecodeSignature(this, genericContext: null),
            HandleKind.MemberReference => reader.GetMemberReference((MemberReferenceHandle)field).DecodeFieldSignature(this, genericContext: null),
            _ => StackType.Unknown,
        };
        _fieldTypes[field] = result;
        return result;
    }

    /// <summary>Type of a TypeDef/TypeRef/TypeSpec token (<c>ldobj</c>, <c>unbox.any</c>, the declaring type of a constructor...).</summary>
    public StackType FromTypeToken(EntityHandle type)
    {
        if (_tokenTypes.TryGetValue(type, out var result))
            return result;

        result = type.Kind switch
        {
            HandleKind.TypeDefinition or HandleKind.TypeReference => FromTypeHandle(type, rawTypeKind: 0),
            HandleKind.TypeSpecification => reader.GetTypeSpecification((TypeSpecificationHandle)type).DecodeSignature(this, genericContext: null),
            _ => StackType.Other,
        };
        _tokenTypes[type] = result;
        return result;
    }

    /// <summary>The primitive type of a TypeRef/TypeSpec token, if it is one (<c>[System.Runtime]System.Int32</c>, or a TypeSpec <c>int32</c>).</summary>
    public bool TryGetPrimitive(EntityHandle type, out SignatureTypeCode typeCode)
    {
        switch (type.Kind)
        {
            case HandleKind.TypeReference:
                return TryGetPrimitiveReference((TypeReferenceHandle)type, out typeCode);

            case HandleKind.TypeSpecification:
                var blob = reader.GetBlobReader(reader.GetTypeSpecification((TypeSpecificationHandle)type).Signature);
                typeCode = blob.ReadSignatureTypeCode();
                return blob.RemainingBytes == 0 && typeCode is >= SignatureTypeCode.Void and <= SignatureTypeCode.String or SignatureTypeCode.IntPtr or SignatureTypeCode.UIntPtr or SignatureTypeCode.Object or SignatureTypeCode.TypedReference;

            default:
                typeCode = default;
                return false;
        }
    }

    public StackType GetPrimitiveType(PrimitiveTypeCode typeCode) => FromTypeCode((SignatureTypeCode)typeCode);

    public StackType GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) => FromTypeHandle(handle, rawTypeKind);

    public StackType GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) => FromTypeHandle(handle, rawTypeKind);

    public StackType GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind)
        => reader.GetTypeSpecification(handle).DecodeSignature(this, genericContext);

    public StackType GetSZArrayType(StackType elementType) => StackType.Other;

    public StackType GetArrayType(StackType elementType, ArrayShape shape) => StackType.Other;

    public StackType GetByReferenceType(StackType elementType) => StackType.Other;

    public StackType GetPointerType(StackType elementType) => StackType.NativeInt;

    public StackType GetFunctionPointerType(MethodSignature<StackType> signature) => StackType.NativeInt;

    public StackType GetGenericInstantiation(StackType genericType, ImmutableArray<StackType> typeArguments) => StackType.Other;

    public StackType GetGenericMethodParameter(object? genericContext, int index) => StackType.Unknown;

    public StackType GetGenericTypeParameter(object? genericContext, int index) => StackType.Unknown;

    public StackType GetModifiedType(StackType modifier, StackType unmodifiedType, bool isRequired) => unmodifiedType;

    public StackType GetPinnedType(StackType elementType) => elementType;

    private StackType FromTypeHandle(EntityHandle handle, byte rawTypeKind)
    {
        // A reference to System.Int32 (e.g. "unbox.any [System.Runtime]System.Int32") is the primitive type
        if (handle.Kind == HandleKind.TypeReference && TryGetPrimitiveReference((TypeReferenceHandle)handle, out var typeCode))
            return FromTypeCode(typeCode);

        if (rawTypeKind == RawValueType)
            return FromValueType(handle);

        // A type not encoded as a value type can still be one (e.g. a token of ldobj, or a definition encoded as a class)
        if (rawTypeKind == RawClass && handle.Kind != HandleKind.TypeDefinition)
            return StackType.Other;

        return resolver?.GetValueTypeInfo(reader, handle) is { IsValueType: true } ? FromValueType(handle) : StackType.Other;
    }

    private StackType FromValueType(EntityHandle handle)
    {
        if (_valueTypes.TryGetValue(handle, out var result))
            return result;

        var info = resolver?.GetValueTypeInfo(reader, handle);
        result = info is null ? StackType.Unknown : info.Value.EnumUnderlyingType is { } underlying ? FromTypeCode(underlying) : StackType.Other;
        _valueTypes[handle] = result;
        return result;
    }

    private bool TryGetPrimitiveReference(TypeReferenceHandle handle, out SignatureTypeCode typeCode)
    {
        typeCode = default;
        var reference = reader.GetTypeReference(handle);
        if (reference.ResolutionScope.Kind != HandleKind.AssemblyReference || !reader.StringComparer.Equals(reference.Namespace, "System"))
            return false;

        typeCode = reader.GetString(reference.Name) switch
        {
            "Void" => SignatureTypeCode.Void,
            "Boolean" => SignatureTypeCode.Boolean,
            "Char" => SignatureTypeCode.Char,
            "SByte" => SignatureTypeCode.SByte,
            "Byte" => SignatureTypeCode.Byte,
            "Int16" => SignatureTypeCode.Int16,
            "UInt16" => SignatureTypeCode.UInt16,
            "Int32" => SignatureTypeCode.Int32,
            "UInt32" => SignatureTypeCode.UInt32,
            "Int64" => SignatureTypeCode.Int64,
            "UInt64" => SignatureTypeCode.UInt64,
            "Single" => SignatureTypeCode.Single,
            "Double" => SignatureTypeCode.Double,
            "String" => SignatureTypeCode.String,
            "TypedReference" => SignatureTypeCode.TypedReference,
            "IntPtr" => SignatureTypeCode.IntPtr,
            "UIntPtr" => SignatureTypeCode.UIntPtr,
            "Object" => SignatureTypeCode.Object,
            _ => default,
        };
        return typeCode != default;
    }
}
