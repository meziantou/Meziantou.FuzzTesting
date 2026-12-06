using Mono.Cecil;

namespace Meziantou.FuzzTesting.Instrumentation;

/// <summary>References to the hooks of <c>Meziantou.FuzzTesting.Runtime.Symbolic</c>, in the scope of the instrumented module.</summary>
internal sealed class SymbolicReferences
{
    private readonly TypeReference _type;
    private readonly TypeSystem _types;

    public SymbolicReferences(ModuleDefinition module, AssemblyNameReference runtimeAssembly)
    {
        _type = new TypeReference(RuntimeReferences.RuntimeNamespace, "Symbolic", module, runtimeAssembly);
        _types = module.TypeSystem;
        var i32 = _types.Int32;
        var i64 = _types.Int64;
        var obj = _types.Object;
        var v = _types.Void;

        Enter = Create("Enter", i32, i32, i32, i32);
        Restore = Create("Restore", v, i32);
        Return = Create("Return", v, i32);
        Leave = Create("Leave", v);
        PrepareCall = Create("PrepareCall", v, i32, i32, i32);
        AfterCall = Create("AfterCall", v, i32, i32, i32);
        InputRead = Create("InputRead", v, i32, i32, i32, i32);
        InputBytes = Create("InputBytes", v, obj);
        Copy = Create("Copy", v, i32, i32);
        Clear = Create("Clear", v, i32);
        LoadField = Create("LoadField", v, obj, i32, i32);
        StoreField = Create("StoreField", v, obj, i32, i32);
        LoadStaticField = Create("LoadStaticField", v, i32, i32);
        StoreStaticField = Create("StoreStaticField", v, i32, i32);
        Binary32 = Create("Binary32", i32, i32, i32, i32, i32);
        Binary64 = Create("Binary64", i64, i64, i64, i32, i32);
        Shift32 = Create("Shift32", i32, i32, i32, i32, i32);
        Shift64 = Create("Shift64", i64, i64, i32, i32, i32);
        Unary32 = Create("Unary32", i32, i32, i32, i32);
        Unary64 = Create("Unary64", i64, i64, i32, i32);
        Compare32 = Create("Compare32", i32, i32, i32, i32, i32);
        Compare64 = Create("Compare64", i32, i64, i64, i32, i32);
        CompareBranch32 = Create("CompareBranch32", i32, i32, i32, i32, i32, i32);
        CompareBranch64 = Create("CompareBranch64", i32, i64, i64, i32, i32, i32);
        Branch32 = Create("Branch32", v, i32, i32, i32);
        Branch64 = Create("Branch64", v, i64, i32, i32);
        Switch32 = Create("Switch32", v, i32, i32, i32, i32);
        Conv32To32 = Create("Conv32To32", i32, i32, i32, i32);
        Conv32To64 = Create("Conv32To64", i64, i32, i32, i32);
        Conv64To32 = Create("Conv64To32", i32, i64, i32, i32);
        Conv64To64 = Create("Conv64To64", i64, i64, i32, i32);
        LoadElement32 = Create("LoadElement32", i32, obj, i32, i32, i32);
        LoadElement64 = Create("LoadElement64", i64, obj, i32, i32, i32);
        StoreElement32 = Create("StoreElement32", v, obj, i32, i32, i32, i32);
        StoreElement64 = Create("StoreElement64", v, obj, i32, i64, i32, i32);
    }

    public MethodReference Enter { get; }
    public MethodReference Restore { get; }
    public MethodReference Return { get; }
    public MethodReference Leave { get; }
    public MethodReference PrepareCall { get; }
    public MethodReference AfterCall { get; }
    public MethodReference InputRead { get; }
    public MethodReference InputBytes { get; }
    public MethodReference Copy { get; }
    public MethodReference Clear { get; }
    public MethodReference LoadField { get; }
    public MethodReference StoreField { get; }
    public MethodReference LoadStaticField { get; }
    public MethodReference StoreStaticField { get; }
    public MethodReference Binary32 { get; }
    public MethodReference Binary64 { get; }
    public MethodReference Shift32 { get; }
    public MethodReference Shift64 { get; }
    public MethodReference Unary32 { get; }
    public MethodReference Unary64 { get; }
    public MethodReference Compare32 { get; }
    public MethodReference Compare64 { get; }
    public MethodReference CompareBranch32 { get; }
    public MethodReference CompareBranch64 { get; }
    public MethodReference Branch32 { get; }
    public MethodReference Branch64 { get; }
    public MethodReference Switch32 { get; }
    public MethodReference Conv32To32 { get; }
    public MethodReference Conv32To64 { get; }
    public MethodReference Conv64To32 { get; }
    public MethodReference Conv64To64 { get; }
    public MethodReference LoadElement32 { get; }
    public MethodReference LoadElement64 { get; }
    public MethodReference StoreElement32 { get; }
    public MethodReference StoreElement64 { get; }

    public TypeReference Int32 => _types.Int32;

    public TypeReference Int64 => _types.Int64;

    private MethodReference Create(string name, TypeReference returnType, params TypeReference[] parameterTypes)
    {
        var method = new MethodReference(name, returnType, _type) { HasThis = false };
        foreach (var parameterType in parameterTypes)
        {
            method.Parameters.Add(new ParameterDefinition(parameterType));
        }

        return method;
    }
}
