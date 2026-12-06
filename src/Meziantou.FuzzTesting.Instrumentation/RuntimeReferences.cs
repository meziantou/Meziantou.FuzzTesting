using Mono.Cecil;

namespace Meziantou.FuzzTesting.Instrumentation;

/// <summary>References to the hooks of Meziantou.FuzzTesting.Runtime, created in the scope of the instrumented module.</summary>
/// <remarks>
/// The references are built by name rather than imported from the loaded Runtime assembly, so the instrumented module
/// references its own core library (System.Runtime) instead of the instrumenter's (System.Private.CoreLib).
/// </remarks>
internal sealed class RuntimeReferences
{
    public const string RuntimeNamespace = "Meziantou.FuzzTesting.Runtime";

    private readonly ModuleDefinition _module;
    private readonly AssemblyNameReference _runtimeAssembly;
    private readonly TypeReference _cmpLogType;

    public RuntimeReferences(ModuleDefinition module, bool traceBlocks = false)
    {
        _module = module;
        var runtimeName = typeof(Runtime.Coverage).Assembly.GetName();
        _runtimeAssembly = module.AssemblyReferences.FirstOrDefault(r => r.Name == runtimeName.Name)
            ?? new AssemblyNameReference(runtimeName.Name, runtimeName.Version);
        if (!module.AssemblyReferences.Contains(_runtimeAssembly))
        {
            module.AssemblyReferences.Add(_runtimeAssembly);
        }

        var coverageType = new TypeReference(RuntimeNamespace, "Coverage", module, _runtimeAssembly);
        CoverageHit = CreateStatic(coverageType, traceBlocks ? "HitTraced" : "Hit", module.TypeSystem.Void, module.TypeSystem.Int32);

        _cmpLogType = new TypeReference(RuntimeNamespace, "CmpLog", module, _runtimeAssembly);
        Compare4 = CreateStatic(_cmpLogType, "Compare4", module.TypeSystem.Void, module.TypeSystem.Int32, module.TypeSystem.Int32, module.TypeSystem.Int32, module.TypeSystem.Int32);
        Compare8 = CreateStatic(_cmpLogType, "Compare8", module.TypeSystem.Void, module.TypeSystem.Int64, module.TypeSystem.Int64, module.TypeSystem.Int32, module.TypeSystem.Int32);
        CompareNative = CreateStatic(_cmpLogType, "CompareNative", module.TypeSystem.Void, module.TypeSystem.IntPtr, module.TypeSystem.IntPtr, module.TypeSystem.Int32, module.TypeSystem.Int32);
        Switch = CreateStatic(_cmpLogType, "Switch", module.TypeSystem.Void, module.TypeSystem.Int32, module.TypeSystem.Int32, module.TypeSystem.Int32);

        var attributeType = new TypeReference(RuntimeNamespace, "FuzzingInstrumentedAttribute", module, _runtimeAssembly);
        InstrumentedAttributeConstructor = new MethodReference(".ctor", module.TypeSystem.Void, attributeType) { HasThis = true };
    }

    private SymbolicReferences? _symbolic;

    /// <summary>The hooks used for concolic execution.</summary>
    public SymbolicReferences Symbolic => _symbolic ??= new SymbolicReferences(_module, _runtimeAssembly);

    public MethodReference CoverageHit { get; }

    public MethodReference Compare4 { get; }

    public MethodReference Compare8 { get; }

    public MethodReference CompareNative { get; }

    public MethodReference Switch { get; }

    public MethodReference InstrumentedAttributeConstructor { get; }

    /// <summary>Creates a reference to a static method of CmpLog. Parameter types must be in the scope of the module.</summary>
    public MethodReference CreateCmpLogMethod(string name, TypeReference returnType, params TypeReference[] parameterTypes) => CreateStatic(_cmpLogType, name, returnType, parameterTypes);

    public TypeReference CreateCoreLibType(string ns, string name, bool isValueType)
    {
        return new TypeReference(ns, name, _module, _module.TypeSystem.CoreLibrary, isValueType);
    }

    private static MethodReference CreateStatic(TypeReference declaringType, string name, TypeReference returnType, params TypeReference[] parameterTypes)
    {
        var method = new MethodReference(name, returnType, declaringType) { HasThis = false };
        foreach (var parameterType in parameterTypes)
        {
            method.Parameters.Add(new ParameterDefinition(parameterType));
        }

        return method;
    }
}
