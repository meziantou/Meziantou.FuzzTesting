using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using Meziantou.FuzzTesting.Metadata;
using Meziantou.FuzzTesting.Metadata.IL;

namespace Meziantou.FuzzTesting.Instrumentation;

/// <summary>Stack effect of a call/callvirt/newobj/calli operand, with the types the analysis needs.</summary>
internal sealed record CallInfo(int ParameterCount, bool HasThis, bool ReturnsValue, StackType ReturnType, StackType DeclaringType);

/// <summary>A method being instrumented: its body, its signature and what the instrumenters need to know about it.</summary>
internal sealed class InstrumentedMethod
{
    private readonly Dictionary<ILInstruction, int> _originalIndexes = new(ReferenceEqualityComparer.Instance);
    private readonly ModuleState _module;
    private readonly ImmutableArray<StackType> _parameterTypes;
    private ImmutableArray<StackType>? _localTypes;
    private ImmutableArray<bool>? _stateLocals;
    private List<SequencePoint>? _sequencePoints;

    public InstrumentedMethod(ModuleState module, ILMethodBody body)
    {
        _module = module;
        Body = body;
        Handle = body.Method;
        Definition = Reader.GetMethodDefinition(Handle);
        Token = MetadataTokens.GetToken(Handle);
        Name = Reader.GetString(Definition.Name);
        FullName = TypeNameProvider.GetFullName(Reader, Definition.GetDeclaringType()) + "::" + Name;

        var signature = Definition.DecodeSignature(Types, genericContext: null);
        _parameterTypes = signature.ParameterTypes;
        HasThis = signature.Header.IsInstance;
        ReturnType = signature.ReturnType;
        ReturnsValue = CallSignature.Decode(Reader.GetBlobReader(Definition.Signature)).ReturnsValue;

        Original = [.. body.Instructions];
        for (var i = 0; i < Original.Length; i++)
        {
            _originalIndexes.Add(Original[i], i);
        }
    }

    public RewriteContext Context => _module.Context;

    public MetadataReader Reader => _module.Context.Reader;

    public StackTypeProvider Types => _module.Types;

    public StateTypeProvider States => _module.States;

    public RuntimeReferences References => _module.References;

    public Guid Mvid => _module.Mvid;

    public ILMethodBody Body { get; }

    public MethodDefinitionHandle Handle { get; }

    public MethodDefinition Definition { get; }

    public int Token { get; }

    public string Name { get; }

    /// <summary><c>Namespace.Type/Nested::Method</c>, the name used in the instrumentation map.</summary>
    public string FullName { get; }

    public bool HasThis { get; }

    public int ParameterCount => _parameterTypes.Length;

    public bool ReturnsValue { get; }

    public StackType ReturnType { get; }

    /// <summary>The instructions of the original body, in order (the body itself changes as code is inserted).</summary>
    public ImmutableArray<ILInstruction> Original { get; }

    public int OriginalLocalCount => Body.OriginalLocalCount;

    public static bool CanInstrument(MethodDefinition method, ILMethodBody body)
    {
        var implementation = method.ImplAttributes;
        return body.Instructions.Count > 0
            && !method.Attributes.HasFlag(MethodAttributes.Abstract)
            && !method.Attributes.HasFlag(MethodAttributes.PinvokeImpl)
            && (implementation & MethodImplAttributes.CodeTypeMask) == MethodImplAttributes.IL
            && !implementation.HasFlag(MethodImplAttributes.InternalCall);
    }

    public ILInstruction? GetOriginalNext(ILInstruction instruction)
    {
        var index = _originalIndexes[instruction] + 1;
        return index < Original.Length ? Original[index] : null;
    }

    public ILInstruction? GetOriginalPrevious(ILInstruction instruction)
    {
        var index = _originalIndexes[instruction] - 1;
        return index >= 0 ? Original[index] : null;
    }

    /// <summary>The instruction follows a prefix (<c>constrained.</c>, <c>volatile.</c>...). Nothing is ever inserted between a prefix and its instruction.</summary>
    public bool IsPrefixed(ILInstruction instruction) => GetOriginalPrevious(instruction) is { Info.IsPrefixType: true };

    /// <summary>Type of an argument by IL index (<c>this</c> is 0 for an instance method).</summary>
    public StackType GetArgumentType(int index)
    {
        if (HasThis)
        {
            if (index == 0)
                return StackType.Other;

            index--;
        }

        return index >= 0 && index < _parameterTypes.Length ? _parameterTypes[index] : StackType.Unknown;
    }

    public StackType GetLocalType(int index)
    {
        _localTypes ??= Body.OriginalLocalSignature.IsNil ? [] : Reader.GetStandaloneSignature(Body.OriginalLocalSignature).DecodeLocalSignature(Types, genericContext: null);
        return index >= 0 && index < _localTypes.Value.Length ? _localTypes.Value[index] : StackType.Unknown;
    }

    /// <summary>The local is a state variable: its type is an enum (see <see cref="StateInstrumenter"/>).</summary>
    public bool IsStateLocal(int index)
    {
        _stateLocals ??= _module.States.GetStateLocals(Body.OriginalLocalSignature);
        return index >= 0 && index < _stateLocals.Value.Length && _stateLocals.Value[index];
    }

    /// <summary>The method called by a call/callvirt/newobj/calli, or <see langword="null"/> for other instructions.</summary>
    public CallInfo? GetCall(ILInstruction instruction) => instruction.OpCode switch
    {
        ILOpCode.Call or ILOpCode.Callvirt or ILOpCode.Newobj or ILOpCode.Calli => _module.GetCall(instruction.TokenHandle),
        _ => null,
    };

    /// <summary>Creates an entry of the instrumentation map, with the source line of the IL offset when the PDB is available.</summary>
    public InstrumentationPoint CreatePoint(int id, int ilOffset, string? kind)
    {
        var point = new InstrumentationPoint { Id = id, Method = FullName, ILOffset = ilOffset, Kind = kind };
        _sequencePoints ??= [.. Context.GetSequencePoints(Handle).Where(p => !p.IsHidden)];
        SequencePoint? best = null;
        foreach (var sequencePoint in _sequencePoints)
        {
            if (sequencePoint.Offset > ilOffset)
                continue;

            if (best is null || sequencePoint.Offset > best.Value.Offset)
            {
                best = sequencePoint;
            }
        }

        if (best is { } found && Context.PdbReader is { } pdb)
        {
            point.Document = pdb.GetString(pdb.GetDocument(found.Document).Name);
            point.Line = found.StartLine;
        }

        return point;
    }
}

/// <summary>What is shared by the methods of the module being instrumented.</summary>
internal sealed class ModuleState
{
    private readonly Dictionary<EntityHandle, CallInfo?> _calls = [];

    public ModuleState(RewriteContext context, RuntimeReferences references)
    {
        Context = context;
        References = references;
        Types = new StackTypeProvider(context.Reader, context.TypeResolver);
        States = new StateTypeProvider(context.Reader, context.TypeResolver);
        Mvid = context.Reader.GetGuid(context.Reader.GetModuleDefinition().Mvid);
    }

    public RewriteContext Context { get; }

    public RuntimeReferences References { get; }

    public StackTypeProvider Types { get; }

    public StateTypeProvider States { get; }

    public Guid Mvid { get; }

    public CallInfo? GetCall(EntityHandle handle)
    {
        if (_calls.TryGetValue(handle, out var result))
            return result;

        var reader = Context.Reader;
        if (handle.Kind == HandleKind.StandaloneSignature)
        {
            var blob = reader.GetBlobReader(reader.GetStandaloneSignature((StandaloneSignatureHandle)handle).Signature);
            result = Create(blob, StackType.Other);
        }
        else if (CalledMethod.Get(reader, handle) is { } called)
        {
            result = Create(reader.GetBlobReader(called.Signature), Types.FromTypeToken(called.DeclaringType));
        }

        _calls[handle] = result;
        return result;

        CallInfo? Create(BlobReader blob, StackType declaringType)
        {
            var copy = blob;
            var signature = new SignatureDecoder<StackType, object?>(Types, reader, genericContext: null).DecodeMethodSignature(ref copy);
            var stackEffect = CallSignature.Decode(blob);
            return new CallInfo(signature.ParameterTypes.Length, signature.Header.IsInstance, stackEffect.ReturnsValue, signature.ReturnType, declaringType);
        }
    }
}
