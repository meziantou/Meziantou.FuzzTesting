using System.Collections.Immutable;
using System.Reflection.Metadata;
using Meziantou.FuzzTesting.Instrumentation;

namespace Meziantou.FuzzTesting.Tests;

/// <summary>
/// Type names keep the format of Mono.Cecil's <c>FullName</c>: the field keys of concolic execution are hashes of these
/// names, and the comparison wrappers are found by them.
/// </summary>
public sealed class TypeNameProviderTests
{
    private static readonly TypeNameProvider Provider = TypeNameProvider.Instance;

    [Fact]
    public void GenericParameters_WithoutContext_AreNormalized()
    {
        Assert.Equal("T", Provider.GetGenericTypeParameter(genericContext: null, 0));
        Assert.Equal("T", Provider.GetGenericMethodParameter(genericContext: null, 1));
    }

    [Fact]
    public void GenericParameters_WithContext_HaveTheirDeclaredNames()
    {
        var names = new GenericParameterNames(["TKey", "TValue"], ["TResult"]);
        Assert.Equal("TValue", Provider.GetGenericTypeParameter(names, 1));
        Assert.Equal("TResult", Provider.GetGenericMethodParameter(names, 0));

        // Out of the scope of the method: unbound, as Cecil names them
        Assert.Equal("!2", Provider.GetGenericTypeParameter(names, 2));
        Assert.Equal("!!1", Provider.GetGenericMethodParameter(names, 1));

        var instance = Provider.GetGenericInstantiation("System.Collections.Generic.Dictionary`2", [Provider.GetGenericTypeParameter(names, 0), Provider.GetPrimitiveType(PrimitiveTypeCode.Int32)]);
        Assert.Equal("System.Collections.Generic.Dictionary`2<TKey,System.Int32>", instance);
    }

    [Fact]
    public void Arrays()
    {
        Assert.Equal("System.Int32[]", Provider.GetSZArrayType("System.Int32"));

        // C# int[,]: rank 2, lower bounds 0, no size
        Assert.Equal("System.Int32[0...,0...]", Provider.GetArrayType("System.Int32", new ArrayShape(2, [], [0, 0])));
        Assert.Equal("System.Int32[,]", Provider.GetArrayType("System.Int32", new ArrayShape(2, [], [])));
        Assert.Equal("System.Int32[1...3]", Provider.GetArrayType("System.Int32", new ArrayShape(1, [3], [1])));
    }

    [Fact]
    public void ModifiersAndPointers()
    {
        Assert.Equal("System.Void modreq(System.Runtime.CompilerServices.IsExternalInit)", Provider.GetModifiedType("System.Runtime.CompilerServices.IsExternalInit", "System.Void", isRequired: true));
        Assert.Equal("System.Byte*", Provider.GetPointerType("System.Byte"));
        Assert.Equal("System.Byte&", Provider.GetByReferenceType("System.Byte"));
        Assert.Equal("method System.Void *(System.Int32)", Provider.GetFunctionPointerType(new MethodSignature<string>(default, "System.Void", 1, 0, ImmutableArray.Create("System.Int32"))));
    }
}
