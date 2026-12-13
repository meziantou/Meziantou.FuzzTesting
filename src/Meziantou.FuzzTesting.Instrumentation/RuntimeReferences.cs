using System.Reflection.Metadata;
using Meziantou.FuzzTesting.Metadata;
using static Meziantou.FuzzTesting.Instrumentation.SignatureBlob;

namespace Meziantou.FuzzTesting.Instrumentation;

/// <summary>References to the hooks of Meziantou.FuzzTesting.Runtime, added to the instrumented module.</summary>
/// <remarks>
/// The references are built by name rather than imported from the loaded Runtime assembly, so the instrumented module
/// references its own core library (System.Runtime) instead of the instrumenter's (System.Private.CoreLib).
/// </remarks>
internal sealed class RuntimeReferences
{
    public const string RuntimeNamespace = "Meziantou.FuzzTesting.Runtime";

    private readonly RewriteContext _context;
    private readonly TypeReferenceHandle _cmpLogType;
    private TypeReferenceHandle _cmpLogJsonType;
    private readonly Dictionary<string, MemberReferenceHandle> _cmpLogMethods = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MethodSpecificationHandle> _cmpLogMethodSpecifications = new(StringComparer.Ordinal);

    public RuntimeReferences(RewriteContext context, bool traceBlocks, bool symbolic)
    {
        _context = context;
        var runtimeName = typeof(Runtime.Coverage).Assembly.GetName();
        var runtimeAssembly = context.FindAssemblyReference(runtimeName.Name!);
        if (runtimeAssembly.IsNil)
        {
            runtimeAssembly = context.AddAssemblyReference(runtimeName.Name!, runtimeName.Version!);
        }

        var coverageType = context.AddTypeReference(runtimeAssembly, RuntimeNamespace, "Coverage");
        CoverageHit = CreateStatic(coverageType, traceBlocks ? "HitTraced" : "Hit", ElementVoid, ElementInt32);
        StateTransition = CreateStatic(coverageType, "StateTransition", ElementVoid, ElementInt32, ElementInt32, ElementInt32);
        StateTransitionTo = CreateStatic(coverageType, "StateTransitionTo", ElementVoid, ElementInt32, ElementInt32, ElementInt32);
        Counter = CreateStatic(coverageType, "Counter", ElementVoid, ElementInt32, ElementInt32);

        _cmpLogType = context.AddTypeReference(runtimeAssembly, RuntimeNamespace, "CmpLog");
        Compare4 = CreateStatic(_cmpLogType, "Compare4", ElementVoid, ElementInt32, ElementInt32, ElementInt32, ElementInt32);
        Compare8 = CreateStatic(_cmpLogType, "Compare8", ElementVoid, ElementInt64, ElementInt64, ElementInt32, ElementInt32);
        CompareNative = CreateStatic(_cmpLogType, "CompareNative", ElementVoid, ElementIntPtr, ElementIntPtr, ElementInt32, ElementInt32);
        CompareFloat = CreateStatic(_cmpLogType, "CompareFloat", ElementVoid, ElementDouble, ElementDouble, ElementInt32, ElementInt32);
        Switch = CreateStatic(_cmpLogType, "Switch", ElementVoid, ElementInt32, ElementInt32, ElementInt32);

        var attributeType = context.AddTypeReference(runtimeAssembly, RuntimeNamespace, "FuzzingInstrumentedAttribute");
        InstrumentedAttributeConstructor = context.AddMemberReference(attributeType, ".ctor", Method(isInstance: true, ElementVoid));

        if (symbolic)
        {
            Symbolic = new SymbolicReferences(this, context.AddTypeReference(runtimeAssembly, RuntimeNamespace, "Symbolic"));
        }
    }

    /// <summary>The hooks used for concolic execution (only when instrumenting for it).</summary>
    public SymbolicReferences? Symbolic { get; }

    public MemberReferenceHandle CoverageHit { get; }

    /// <summary><c>Coverage.StateTransition(previous, value, variable)</c>.</summary>
    public MemberReferenceHandle StateTransition { get; }

    /// <summary><c>Coverage.StateTransitionTo(value, previous, variable)</c>.</summary>
    public MemberReferenceHandle StateTransitionTo { get; }

    /// <summary><c>Coverage.Counter(value, variable)</c>.</summary>
    public MemberReferenceHandle Counter { get; }

    public MemberReferenceHandle Compare4 { get; }

    public MemberReferenceHandle Compare8 { get; }

    public MemberReferenceHandle CompareNative { get; }

    public MemberReferenceHandle CompareFloat { get; }

    public MemberReferenceHandle Switch { get; }

    public MemberReferenceHandle InstrumentedAttributeConstructor { get; }

    /// <summary>A static method of CmpLog (or of CmpLogJson). The types of the signature must be in the scope of the module.</summary>
    public MemberReferenceHandle GetOrAddCmpLogMethod(string name, BlobBuilder signature, bool json = false)
    {
        var key = (json ? "json:" : "") + name + ":" + Convert.ToHexString(signature.ToArray());
        if (!_cmpLogMethods.TryGetValue(key, out var handle))
        {
            handle = _context.AddMemberReference(json ? GetCmpLogJsonType() : _cmpLogType, name, signature);
            _cmpLogMethods.Add(key, handle);
        }

        return handle;
    }

    /// <summary>An instantiation of a generic method of CmpLog. <paramref name="instantiation"/> is a MethodSpec blob.</summary>
    public MethodSpecificationHandle GetOrAddCmpLogMethodSpecification(MemberReferenceHandle method, byte[] instantiation)
    {
        var key = System.Reflection.Metadata.Ecma335.MetadataTokens.GetToken(method).ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + Convert.ToHexString(instantiation);
        if (!_cmpLogMethodSpecifications.TryGetValue(key, out var handle))
        {
            var builder = new BlobBuilder();
            builder.WriteBytes(instantiation);
            handle = _context.AddMethodSpecification(method, builder);
            _cmpLogMethodSpecifications.Add(key, handle);
        }

        return handle;
    }

    /// <summary>CmpLogJson, in Meziantou.FuzzTesting.Runtime.Json (referenced only by the modules calling System.Text.Json).</summary>
    private TypeReferenceHandle GetCmpLogJsonType()
    {
        if (_cmpLogJsonType.IsNil)
        {
            var assemblyName = typeof(Runtime.CmpLogJson).Assembly.GetName();
            var assembly = _context.FindAssemblyReference(assemblyName.Name!);
            if (assembly.IsNil)
            {
                assembly = _context.AddAssemblyReference(assemblyName.Name!, assemblyName.Version!);
            }

            _cmpLogJsonType = _context.AddTypeReference(assembly, RuntimeNamespace, "CmpLogJson");
        }

        return _cmpLogJsonType;
    }

    internal MemberReferenceHandle CreateStatic(EntityHandle declaringType, string name, byte returnType, params byte[] parameterTypes)
        => _context.AddMemberReference(declaringType, name, Method(isInstance: false, returnType, parameterTypes));

    internal MemberReferenceHandle CreateStatic(EntityHandle declaringType, string name, BlobBuilder signature)
        => _context.AddMemberReference(declaringType, name, signature);
}
