using System.Collections.Immutable;
using System.Reflection.Metadata;
using Meziantou.FuzzTesting.Metadata;
using Meziantou.FuzzTesting.Metadata.IL;

namespace Meziantou.FuzzTesting.Instrumentation;

/// <summary>
/// Records the transitions of the state variables: before each store to a field or a local whose type is an enum (not a
/// <c>[Flags]</c> enum), a call to <c>Coverage.StateTransition(previous, value, variable)</c>. Like SGFuzz, a parser that
/// keeps its state in an enum gets a feature for each transition: an input that drives it through a new transition is
/// kept, even when it runs no new code (a loop over tokens, a table-driven state machine).
/// </summary>
internal sealed class StateInstrumenter(InstrumentedMethod method)
{
    public void Instrument(InstrumentationMap map)
    {
        var body = method.Body;
        var references = method.References;
        int? temporary = null;
        foreach (var instruction in method.Original)
        {
            if (method.IsPrefixed(instruction))
                continue;

            switch (instruction.OpCode)
            {
                case ILOpCode.Stloc or ILOpCode.Stloc_s or ILOpCode.Stloc_0 or ILOpCode.Stloc_1 or ILOpCode.Stloc_2 or ILOpCode.Stloc_3:
                {
                    var index = ILCode.GetVariableIndex(instruction);
                    if (!method.IsStateLocal(index))
                    {
                        if (IsIncrement(instruction, index))
                        {
                            // [value] → dup → [value value], call → [value]
                            var counterId = InstrumentationIds.Create(method.Mvid, method.Token, index, InstrumentationIds.StateSalt);
                            body.InsertBefore(instruction, redirectReferences: true, ILCode.Dup(), ILCode.Ldc(counterId), ILCode.Call(references.Counter));
                            map.States.Add(method.CreatePoint(counterId, instruction.OriginalOffset, kind: "Counter"));
                        }

                        continue;
                    }

                    // [value] → dup, ldloc → [value value previous]
                    var id = InstrumentationIds.Create(method.Mvid, method.Token, index, InstrumentationIds.StateSalt);
                    body.InsertBefore(instruction, redirectReferences: true, ILCode.Dup(), ILInstruction.LoadLocal(index), ILCode.Ldc(id), ILCode.Call(references.StateTransitionTo));
                    Add(map, id, instruction);
                    break;
                }

                case ILOpCode.Stsfld:
                {
                    var field = instruction.TokenHandle;
                    if (!method.States.IsStateField(field))
                        continue;

                    // [value] → dup, ldsfld → [value value previous]
                    var id = GetFieldId(field);
                    body.InsertBefore(instruction, redirectReferences: true, ILCode.Dup(), ILInstruction.Create(ILOpCode.Ldsfld, field), ILCode.Ldc(id), ILCode.Call(references.StateTransitionTo));
                    Add(map, id, instruction);
                    break;
                }

                case ILOpCode.Stfld:
                {
                    var field = instruction.TokenHandle;
                    if (!method.States.IsStateField(field))
                        continue;

                    // [object value] → stloc tmp, dup, ldfld, ldloc tmp → [object object.field value], call, ldloc tmp → [object value]
                    temporary ??= body.AddLocal(e => e.Int32());
                    var id = GetFieldId(field);
                    body.InsertBefore(
                        instruction,
                        redirectReferences: true,
                        ILInstruction.StoreLocal(temporary.Value),
                        ILCode.Dup(),
                        ILInstruction.Create(ILOpCode.Ldfld, field),
                        ILInstruction.LoadLocal(temporary.Value),
                        ILCode.Ldc(id),
                        ILCode.Call(references.StateTransition),
                        ILInstruction.LoadLocal(temporary.Value));
                    Add(map, id, instruction);
                    break;
                }
            }
        }
    }

    /// <summary>
    /// The store of <c>x++</c> to an <c>int</c> local: <c>ldloc x, [dup,] ldc.i4.1, add, stloc x</c>. A counter like the
    /// position in a sequence of keywords: the values it reaches show the progress, where the code that runs is the same.
    /// </summary>
    private bool IsIncrement(ILInstruction store, int index)
    {
        if (method.GetLocalType(index) != StackType.Int32)
            return false;

        var add = method.GetOriginalPrevious(store);
        if (add is null || add.OpCode is not (ILOpCode.Add or ILOpCode.Add_ovf))
            return false;

        var one = method.GetOriginalPrevious(add);
        if (one is null || !ILCode.TryGetInt32(one, out var value) || value != 1)
            return false;

        var load = method.GetOriginalPrevious(one);
        if (load is { OpCode: ILOpCode.Dup })
        {
            load = method.GetOriginalPrevious(load);
        }

        return load is not null && ILCode.Canonical(load) == ILOpCode.Ldloc && ILCode.GetVariableIndex(load) == index;
    }

    /// <summary>The id of a field is the same in every method that writes it: the transitions are those of the field, not of a store.</summary>
    private int GetFieldId(EntityHandle field) => InstrumentationIds.Create(method.Mvid, System.Reflection.Metadata.Ecma335.MetadataTokens.GetToken(field), 0, InstrumentationIds.StateSalt);

    private void Add(InstrumentationMap map, int id, ILInstruction instruction)
        => map.States.Add(method.CreatePoint(id, instruction.OriginalOffset, kind: "State"));
}

/// <summary>Finds the state variables: the fields and locals of an enum type (8 to 32 bits), except the <c>[Flags]</c> enums.</summary>
internal sealed class StateTypeProvider(MetadataReader reader, MetadataTypeResolver? resolver) : ISignatureTypeProvider<bool, object?>
{
    private const byte RawValueType = 0x11;

    private readonly Dictionary<EntityHandle, bool> _types = [];
    private readonly Dictionary<EntityHandle, bool> _fields = [];

    public bool IsStateField(EntityHandle field)
    {
        if (resolver is null)
            return false;

        if (_fields.TryGetValue(field, out var result))
            return result;

        result = field.Kind switch
        {
            HandleKind.FieldDefinition => reader.GetFieldDefinition((FieldDefinitionHandle)field).DecodeSignature(this, genericContext: null),
            HandleKind.MemberReference => reader.GetMemberReference((MemberReferenceHandle)field).DecodeFieldSignature(this, genericContext: null),
            _ => false,
        };
        _fields[field] = result;
        return result;
    }

    public ImmutableArray<bool> GetStateLocals(StandaloneSignatureHandle signature)
        => resolver is null || signature.IsNil ? [] : reader.GetStandaloneSignature(signature).DecodeLocalSignature(this, genericContext: null);

    public bool GetPrimitiveType(PrimitiveTypeCode typeCode) => false;

    public bool GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) => rawTypeKind == RawValueType && IsStateEnum(handle);

    public bool GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) => rawTypeKind == RawValueType && IsStateEnum(handle);

    public bool GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind) => false;

    public bool GetSZArrayType(bool elementType) => false;

    public bool GetArrayType(bool elementType, ArrayShape shape) => false;

    public bool GetByReferenceType(bool elementType) => false;

    public bool GetPointerType(bool elementType) => false;

    public bool GetFunctionPointerType(MethodSignature<bool> signature) => false;

    public bool GetGenericInstantiation(bool genericType, ImmutableArray<bool> typeArguments) => false;

    public bool GetGenericMethodParameter(object? genericContext, int index) => false;

    public bool GetGenericTypeParameter(object? genericContext, int index) => false;

    public bool GetModifiedType(bool modifier, bool unmodifiedType, bool isRequired) => !isRequired && unmodifiedType;

    public bool GetPinnedType(bool elementType) => false;

    private bool IsStateEnum(EntityHandle type)
    {
        if (_types.TryGetValue(type, out var result))
            return result;

        result = resolver!.GetValueTypeInfo(reader, type) is { EnumUnderlyingType: SignatureTypeCode.SByte or SignatureTypeCode.Byte or SignatureTypeCode.Int16 or SignatureTypeCode.UInt16 or SignatureTypeCode.Int32 or SignatureTypeCode.UInt32 }
            && resolver.Resolve(reader, type) is { } resolved
            && !HasFlagsAttribute(resolved);
        _types[type] = result;
        return result;
    }

    private static bool HasFlagsAttribute(ResolvedType type)
    {
        var reader = type.Reader;
        foreach (var handle in type.Definition.GetCustomAttributes())
        {
            var constructor = reader.GetCustomAttribute(handle).Constructor;
            var attributeType = constructor.Kind switch
            {
                HandleKind.MemberReference => reader.GetMemberReference((MemberReferenceHandle)constructor).Parent,
                HandleKind.MethodDefinition => reader.GetMethodDefinition((MethodDefinitionHandle)constructor).GetDeclaringType(),
                _ => default,
            };

            var (ns, name) = attributeType.Kind switch
            {
                HandleKind.TypeReference => (reader.GetTypeReference((TypeReferenceHandle)attributeType).Namespace, reader.GetTypeReference((TypeReferenceHandle)attributeType).Name),
                HandleKind.TypeDefinition => (reader.GetTypeDefinition((TypeDefinitionHandle)attributeType).Namespace, reader.GetTypeDefinition((TypeDefinitionHandle)attributeType).Name),
                _ => (default, default),
            };

            if (!name.IsNil && reader.StringComparer.Equals(name, "FlagsAttribute") && reader.StringComparer.Equals(ns, "System"))
                return true;
        }

        return false;
    }
}
