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

    private static FuzzTargetInvoker CreateTyped(Delegate method)
        => FuzzTargetInvoker.Create(FuzzTargetDescriptor.FromDefinition(typeof(FuzzTargetProviderTests), new FuzzTargetDefinition("typed", method)));

    private static object?[]? s_arguments;

    // The same signatures, decoded by a [FuzzTarget] method (InvokerTargets) and by a definition
    private static void Reader(byte dialect, TestEnum mode, string name, string text) => s_arguments = [dialect, mode, name, text];

    private static void WithSpan(int value, ReadOnlySpan<byte> rest) => s_arguments = [value, rest.ToArray()];

    private static void WithFuzzInput(string name, FuzzInput input) => s_arguments = [name, input.ReadRemainingString()];

    private static void WithProviders([FuzzValueProvider(typeof(ParameterProvider))] int a, TypeProvided b, AssemblyProvided c) => s_arguments = [a, b, c];

    private static void Throws(int value) => throw new InvalidOperationException("static " + value);

    private static void GenericMethod<T>(T value) => s_arguments = [typeof(T), value];

    private static async Task ThrowsAsync(int value)
    {
        await Task.Yield();
        throw new InvalidOperationException("async " + value);
    }

    [Fact]
    public void TypedDefinition_DecodesTheParameters()
    {
        // As users write it: the type of the delegate is the natural type of the method group
        FuzzTargetDefinition definition = new("typed", Reader) { MaxLength = 10 };
        Assert.Null(definition.Callback);
        var target = FuzzTargetDescriptor.FromDefinition(typeof(FuzzTargetProviderTests), definition);
        Assert.Equal("(byte, TestEnum, string, string)", FuzzTargetInfo.Create(target).Parameters);
        Assert.Equal(nameof(Reader), target.Method.Name);
        Assert.Equal(typeof(FuzzTargetProviderTests), target.DeclaringType);

        var invoker = FuzzTargetInvoker.Create(target);
        var input = new FuzzInput([7, 1, .. "ab\\0"u8, .. "c\\d"u8], trackReads: true);
        invoker.InvokeAndWait(input);
        Assert.Equal([(byte)7, TestEnum.B, "ab", "c\\d"], s_arguments);
        Assert.Equal([FuzzInputReadKind.Byte, FuzzInputReadKind.Enum, FuzzInputReadKind.String, FuzzInputReadKind.RemainingString], input.Reads.ToArray().Select(read => read.Kind));

        s_arguments = null;
        Assert.True(invoker.TryDecodeArguments(new FuzzInput([7, 1, .. "ab"u8]), out var arguments, out _));
        Assert.Equal([(byte)7, TestEnum.B, "ab", ""], arguments);
        Assert.Null(s_arguments);
        invoker.InvokeAndWait(arguments);
        Assert.Equal([(byte)7, TestEnum.B, "ab", ""], s_arguments);
    }

    [Fact]
    public void TypedDefinition_SpanFuzzInputAndProviders()
    {
        CreateTyped(WithSpan).InvokeAndWait(new FuzzInput([1, 0, 0, 0, 5, 6]));
        Assert.Equal([1, new byte[] { 5, 6 }], s_arguments);
        Assert.False(CreateTyped(WithSpan).TryDecodeArguments(new FuzzInput([1]), out _, out _));

        CreateTyped(WithFuzzInput).InvokeAndWait(new FuzzInput("abc\\0def"u8.ToArray()));
        Assert.Equal(["abc", "def"], s_arguments);

        CreateTyped(WithProviders).InvokeAndWait(new FuzzInput([3, 4, 5]));
        Assert.Equal([-3, new TypeProvided("type:4"), new AssemblyProvided(1005)], s_arguments);
    }

    [Fact]
    public void TypedDefinition_LambdasClosuresAndInstanceMethods()
    {
        // Not a FuzzTargetCallback: the lambda has no captured variable, but is an instance method
        CreateTyped((byte a, string text) => s_arguments = [a, text]).InvokeAndWait(new FuzzInput("1abc"u8.ToArray()));
        Assert.Equal([(byte)'1', "abc"], s_arguments);

        var results = new List<object>();
        CreateTyped((int a, ReadOnlySpan<byte> rest) =>
        {
            results.Add(a);
            results.Add(rest.Length);
        }).InvokeAndWait(new FuzzInput([1, 0, 0, 0, 5, 6]));
        Assert.Equal([1, 2], results);

        var closure = CreateTyped((byte a) => a + results.Count);
        Assert.Equal(5 + 2, closure.Invoke(new FuzzInput([5])));
        Assert.True(closure.TryDecodeArguments(new FuzzInput([5]), out var arguments, out _));
        closure.InvokeAndWait(arguments);

        var names = new List<string>();
        CreateTyped(names.Add).InvokeAndWait(new FuzzInput("abc"u8.ToArray()));
        Assert.Equal(["abc"], names);

        CreateTyped(GenericMethod<string>).InvokeAndWait(new FuzzInput("abc"u8.ToArray()));
        Assert.Equal([typeof(string), "abc"], s_arguments);

        var expression = ((System.Linq.Expressions.Expression<Func<string, int>>)(text => text.Length)).Compile();
        Assert.Equal(3, CreateTyped(expression).Invoke(new FuzzInput("abc"u8.ToArray())));

        // An extension method on an instance: the first parameter of the method is not one of the target
        Func<int, int[]> extension = new[] { 1, 2, 3 }.TakeLastItems;
        Assert.Equal([2, 3], (int[])CreateTyped(extension).Invoke(new FuzzInput([2, 0, 0, 0]))!);
    }

    [Fact]
    public void TypedDefinition_ManyParameters()
    {
        var sixteen = CreateTyped((byte a, byte b, byte c, byte d, byte e, byte f, byte g, byte h, byte i, byte j, byte k, byte l, byte m, byte n, byte o, byte p) => a + p);
        Assert.Equal(1 + 16, sixteen.Invoke(new FuzzInput([1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 16])));
        var seventeen = CreateTyped((byte a, byte b, byte c, byte d, byte e, byte f, byte g, byte h, byte i, byte j, byte k, byte l, byte m, byte n, byte o, byte p, byte q) => a + q);
        Assert.Equal(1 + 17, seventeen.Invoke(new FuzzInput([1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 17])));
        CreateTyped(() => { }).InvokeAndWait(new FuzzInput([]));
    }

    [Fact]
    public void TypedDefinition_ExceptionsAndAsync()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => CreateTyped(Throws).InvokeAndWait(new FuzzInput([1, 0, 0, 0])));
        Assert.Contains("FuzzTargetProviderTests.Throws(", exception.StackTrace, StringComparison.Ordinal);

        // The lambda stays a frame of the stack trace once the code is optimized: its signature doesn't change
        var lambda = CreateTyped((int value) => ThrowHelper(value));
        for (var i = 0; i < 200; i++)
        {
            exception = Assert.Throws<InvalidOperationException>(() => lambda.InvokeAndWait(new FuzzInput([1, 0, 0, 0])));
            Assert.Contains("b__", exception.StackTrace, StringComparison.Ordinal);
        }

        Assert.Equal("async 2", Assert.Throws<InvalidOperationException>(() => CreateTyped(ThrowsAsync).InvokeAndWait(new FuzzInput([2, 0, 0, 0]))).Message);
        Assert.Equal("async 3", Assert.Throws<InvalidOperationException>(() => CreateTyped(async (int value) => await ThrowsAsync(value)).InvokeAndWait(new FuzzInput([3, 0, 0, 0]))).Message);
        Assert.Equal("async 4", Assert.Throws<InvalidOperationException>(() => CreateTyped(ValueTask<int> (int value) => new(ThrowsAsync(value).ContinueWith(task => { task.GetAwaiter().GetResult(); return 1; }, TaskScheduler.Default))).InvokeAndWait(new FuzzInput([4, 0, 0, 0]))).Message);

        static void ThrowHelper(int value) => throw new InvalidOperationException("lambda " + value);
    }

    public static TheoryData<Delegate, string> InvalidMethods => new()
    {
        { (FuzzInput a, FuzzInput b) => { }, "Only one is allowed" },
        { (FuzzInput a, int b) => { }, "must be the last parameter" },
        { (object value) => { }, "is not supported. Use [FuzzValueProvider]" },
        { (ref int value) => { }, "must not be ref" },
        { ([FuzzValueProvider(typeof(ParameterProvider))] string value) => { }, "must implement IFuzzValueProvider<System.String>" },
        { Span<byte> (int value) => default, "is not supported" },
        { (Action<string>)Delegate.Combine((string value) => { }, (string value) => { }), "must call a single method" },
        { typeof(string).GetMethod(nameof(string.Trim), [])!.CreateDelegate<Func<string, string>>(), "must be bound to an instance" },
    };

    [Theory]
    [MemberData(nameof(InvalidMethods), DisableDiscoveryEnumeration = true)]
    public void TypedDefinition_InvalidMethod_IsRejectedWhenTheTargetIsLoaded(Delegate method, string expectedMessage)
    {
        var exception = Assert.Throws<FuzzTargetException>(() => CreateTyped(method));
        Assert.Contains(expectedMessage, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Definition_TheWholeInput_IsStillACallback()
    {
        static void Run(ReadOnlySpan<byte> data) => _ = data.Length;
        static int Count(ReadOnlySpan<byte> data) => data.Length;

        // The overload with a FuzzTargetCallback is the better one for all of them
        Assert.NotNull(new FuzzTargetDefinition("name", Run).Callback);
        Assert.NotNull(new FuzzTargetDefinition("name", data => Run(data)).Callback);
        Assert.NotNull(new FuzzTargetDefinition("name", (ReadOnlySpan<byte> data) => Run(data)).Callback);
        Assert.NotNull(new FuzzTargetDefinition("name", (ReadOnlySpan<byte> data) => Count(data)).Callback);
        Assert.NotNull(new FuzzTargetDefinition("name", data => { }).Callback);

        // Also given as a delegate, or as another delegate type
        Assert.NotNull(new FuzzTargetDefinition("name", (Delegate)(FuzzTargetCallback)Run).Callback);
        Action<ReadOnlySpan<byte>> action = Run;
        var target = FuzzTargetDescriptor.FromDefinition(typeof(FuzzTargetProviderTests), new FuzzTargetDefinition("name", action));
        Assert.Equal("(ReadOnlySpan<byte>)", FuzzTargetInfo.Create(target).Parameters);
        var input = new FuzzInput([1, 2], trackReads: true);
        FuzzTargetInvoker.Create(target).InvokeAndWait(input);
        Assert.Equal(new FuzzInputRead(0, 2, FuzzInputReadKind.RemainingBytes), Assert.Single(input.Reads.ToArray()));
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

internal static class ArrayExtensions
{
    public static int[] TakeLastItems(this int[] values, int count) => values[^count..];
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
