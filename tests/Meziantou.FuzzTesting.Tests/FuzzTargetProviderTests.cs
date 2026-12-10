using System.Reflection;
using System.Reflection.Emit;
using Meziantou.FuzzTesting.Core;

namespace Meziantou.FuzzTesting.Tests;

public sealed class FuzzTargetProviderTests
{
    private static readonly Assembly Assembly = typeof(FuzzTargetProviderTests).Assembly;

    [Fact]
    public void Discover_FindsTheTargetsOfTheProviders()
    {
        var targets = FuzzTargetDiscovery.Discover(Assembly);

        var span = Assert.Single(targets, t => t.Name == "provided-span");
        Assert.Equal("Meziantou.FuzzTesting.Tests.ProvidedTargets.provided-span", span.FullName);
        Assert.Equal("ProvidedTargets.provided-span", span.ShortName);
        Assert.NotNull(span.Definition);

        // A static method is a provider too
        Assert.Single(targets, t => t.FullName == "Meziantou.FuzzTesting.Tests.ProvidedTargets.provided-by-method");

        // The methods with [FuzzTarget] are still found
        Assert.Contains(targets, t => t.FullName == "Meziantou.FuzzTesting.Tests.InvokerTargets.Span");
    }

    [Theory]
    [InlineData("provided-span")]
    [InlineData("ProvidedTargets.provided-span")]
    [InlineData("Meziantou.FuzzTesting.Tests.ProvidedTargets.provided-span")]
    public void Find_ProvidedTarget(string name)
    {
        Assert.Equal("provided-span", FuzzTargetDiscovery.Find(Assembly, name).Name);
    }

    [Fact]
    public void Invoker_CallsTheCallbackWithTheWholeInput()
    {
        var invoker = FuzzTargetInvoker.Create(FuzzTargetDiscovery.Find(Assembly, "provided-span"));
        var input = new FuzzInput([1, 2, 3], trackReads: true);

        invoker.InvokeAndWait(input);

        Assert.Equal([1, 2, 3], ProvidedTargets.LastInput);
        var read = Assert.Single(input.Reads.ToArray());
        Assert.Equal(new FuzzInputRead(0, 3, FuzzInputReadKind.RemainingBytes), read);

        // Like a ReadOnlySpan<byte> parameter: no argument to decode
        Assert.False(invoker.TryDecodeArguments(new FuzzInput([1]), out _, out _));
    }

    [Fact]
    public void TargetInfo_HasTheSettingsOfTheDefinition()
    {
        var target = FuzzTargetDiscovery.Find(Assembly, "provided-settings");
        var info = FuzzTargetInfo.Create(target);

        Assert.Equal("provided-settings", info.Name);
        Assert.Equal("Meziantou.FuzzTesting.Tests.ProvidedTargets.provided-settings", info.FullName);
        Assert.Equal("(ReadOnlySpan<byte>)", info.Parameters);
        Assert.Equal(128, info.MaxLength);
        Assert.Equal(500, info.TimeoutMs);
        Assert.Equal(64, info.MemoryLimitMB);
        Assert.Equal(16, info.MallocLimitMB);
        Assert.Equal(2048, info.StackSizeKB);
        Assert.Equal(["System.FormatException"], info.IgnoredExceptions);
        Assert.Equal([[1], [2, 3]], info.Seeds);
        Assert.Equal([[(byte)'k', (byte)'e', (byte)'y']], info.Dictionary);
        Assert.Null(info.CustomMutator);

        Assert.True(target.IsIgnoredException(new FormatException()));
        Assert.False(target.IsIgnoredException(new InvalidOperationException()));
        Assert.Null(CustomMutator.Create(target));
    }

    [Fact]
    public void TargetInfo_WithoutInputs_DoesNotEnumerateTheSeeds()
    {
        var target = FuzzTargetDiscovery.Find(Assembly, "provided-lazy");
        var info = FuzzTargetInfo.Create(target, includeInputs: false);

        Assert.Empty(info.Seeds);
        Assert.Empty(info.Dictionary);
        Assert.Equal(0, ProvidedTargets.LazySeedsEnumerations);
    }

    [Fact]
    public void Discover_ProviderReturningAnotherType_Throws()
    {
        var assembly = CreateAssembly(typeof(int), il =>
        {
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ret);
        });

        var ex = Assert.Throws<FuzzTargetException>(() => FuzzTargetDiscovery.Discover(assembly));
        Assert.Contains("must return IEnumerable<FuzzTargetDefinition>", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Discover_ProviderWithParameters_Throws()
    {
        var assembly = CreateAssembly(typeof(IEnumerable<FuzzTargetDefinition>), il =>
        {
            il.Emit(OpCodes.Ldnull);
            il.Emit(OpCodes.Ret);
        }, parameterTypes: [typeof(int)]);

        var ex = Assert.Throws<FuzzTargetException>(() => FuzzTargetDiscovery.Discover(assembly));
        Assert.Contains("must be a static method without parameters", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Discover_ProviderThatThrows_Throws()
    {
        var assembly = CreateAssembly(typeof(IEnumerable<FuzzTargetDefinition>), il =>
        {
            il.Emit(OpCodes.Ldstr, "The provider failed");
            il.Emit(OpCodes.Newobj, typeof(InvalidOperationException).GetConstructor([typeof(string)])!);
            il.Emit(OpCodes.Throw);
        });

        var ex = Assert.Throws<FuzzTargetException>(() => FuzzTargetDiscovery.Discover(assembly));
        Assert.Contains("Providers.GetTargets", ex.Message, StringComparison.Ordinal);
        Assert.Contains("The provider failed", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Definition_RequiresANameAndACallback()
    {
        Assert.Throws<ArgumentException>(() => new FuzzTargetDefinition(" ", _ => { }));
        Assert.Throws<ArgumentNullException>(() => new FuzzTargetDefinition("name", null!));
    }

    [Theory]
    [InlineData("json.parse")]
    [InlineData("json/parse")]
    [InlineData("json\\parse")]
    [InlineData("json:parse")]
    [InlineData(" json")]
    [InlineData("json\t")]
    [InlineData("a\nb")]
    public void Definition_NameThatBreaksTheFolders_Throws(string name)
    {
        var ex = Assert.Throws<ArgumentException>(() => new FuzzTargetDefinition(name, _ => { }));
        Assert.Contains("is part of the names of its folders", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("yaml-deserialize-typed")]
    [InlineData("csv_reader 2")]
    public void Definition_ValidName(string name)
    {
        Assert.Equal(name, new FuzzTargetDefinition(name, _ => { }).Name);
    }

    [Fact]
    public void Discover_ProviderReturningTheSameNameTwice_Throws()
    {
        var assembly = CreateAssembly(typeof(IEnumerable<FuzzTargetDefinition>), il =>
        {
            // return DuplicateTargets.Get()
            il.Emit(OpCodes.Call, typeof(DuplicateTargets).GetMethod(nameof(DuplicateTargets.Get))!);
            il.Emit(OpCodes.Ret);
        });

        var ex = Assert.Throws<FuzzTargetException>(() => FuzzTargetDiscovery.Discover(assembly));
        Assert.Contains("returned the target 'twice', but 'Providers' already has a target with this name", ex.Message, StringComparison.Ordinal);
    }

    // An assembly with a type "Providers" whose method "GetTargets" is a provider: the invalid providers can't be in this
    // assembly, the other tests discover its targets
    private static AssemblyBuilder CreateAssembly(Type returnType, Action<ILGenerator> body, Type[]? parameterTypes = null)
    {
        var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("Providers" + Guid.NewGuid().ToString("N")), AssemblyBuilderAccess.Run);
        var type = assembly.DefineDynamicModule("Providers").DefineType("Providers", TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed);
        var method = type.DefineMethod("GetTargets", MethodAttributes.Public | MethodAttributes.Static, returnType, parameterTypes ?? Type.EmptyTypes);
        method.SetCustomAttribute(new CustomAttributeBuilder(typeof(FuzzTargetProviderAttribute).GetConstructor(Type.EmptyTypes)!, []));
        body(method.GetILGenerator());
        type.CreateType();
        return assembly;
    }
}

// Not a provider: called by the provider of an assembly that a test builds (public, so that it can call it)
public static class DuplicateTargets
{
    public static FuzzTargetDefinition[] Get() => [new("twice", _ => { }), new("twice", _ => { })];
}

internal static class ProvidedTargets
{
    [ThreadStatic]
    private static byte[]? s_lastInput;

    private static int s_lazySeedsEnumerations;

    public static byte[]? LastInput => s_lastInput;

    public static int LazySeedsEnumerations => Volatile.Read(ref s_lazySeedsEnumerations);

    [FuzzTargetProvider]
    public static IEnumerable<FuzzTargetDefinition> Targets =>
    [
        new FuzzTargetDefinition("provided-span", data => s_lastInput = data.ToArray()),
        new FuzzTargetDefinition("provided-settings", _ => { })
        {
            MaxLength = 128,
            TimeoutMs = 500,
            MemoryLimitMB = 64,
            MallocLimitMB = 16,
            StackSizeKB = 2048,
            IgnoredExceptions = [typeof(FormatException)],
            Seeds = [[1], [2, 3]],
            Dictionary = ["key"u8.ToArray()],
        },
        new FuzzTargetDefinition("provided-lazy", _ => { }) { Seeds = GetLazySeeds() },
    ];

    [FuzzTargetProvider]
    private static List<FuzzTargetDefinition> GetTargets() => [new FuzzTargetDefinition("provided-by-method", _ => { })];

    private static IEnumerable<byte[]> GetLazySeeds()
    {
        Interlocked.Increment(ref s_lazySeedsEnumerations);
        yield return [1];
    }
}
