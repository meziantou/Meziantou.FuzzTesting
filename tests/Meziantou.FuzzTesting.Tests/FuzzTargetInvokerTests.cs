using System.Text;
using Meziantou.FuzzTesting.Core;

[assembly: Meziantou.FuzzTesting.FuzzValueProvider(typeof(Meziantou.FuzzTesting.Tests.AssemblyLevelProvider))]

namespace Meziantou.FuzzTesting.Tests;

public sealed record AssemblyProvided(int Value);

public sealed class AssemblyLevelProvider : IFuzzValueProvider<AssemblyProvided>
{
    public AssemblyProvided Read(FuzzInput input) => new(input.ReadByte() + 1000);
}

[FuzzValueProvider(typeof(TypeProvidedProvider))]
public sealed record TypeProvided(string Value);

public sealed class TypeProvidedProvider : IFuzzValueProvider<TypeProvided>
{
    public TypeProvided Read(FuzzInput input) => new("type:" + input.ReadByte());
}

public sealed class ParameterProvider : IFuzzValueProvider<int>
{
    public int Read(FuzzInput input) => -input.ReadByte();
}

public sealed class NotAProvider
{
}

public enum TestEnum { A = 3, B = 7 }

[Flags]
public enum TestFlags { None = 0, IgnoreCase = 1, MatchLeadingDot = 2 }

internal static class InvokerTargets
{
    public static object?[]? LastArguments { get; set; }

    [FuzzTarget]
    public static void AllTypes(
        bool a, byte b, sbyte c, short d, ushort e, int f, uint g, long h, ulong i, nint j, nuint k, Int128 l, UInt128 m,
        char n, Half o, float p, double q, decimal r, Guid s, DateTime t, DateTimeOffset u, TimeSpan v, DateOnly w, TimeOnly x,
        TestEnum y, int? z, string aa, byte[] ab, ReadOnlyMemory<byte> ac, Memory<byte> ad, int[] ae, List<string> af,
        IReadOnlyList<TestEnum?> ag, IEnumerable<long> ah, IList<byte> ai, ICollection<bool> aj, IReadOnlyCollection<char> ak, TestEnum[] al)
    {
        LastArguments = [a, b, c, d, e, f, g, h, i, j, k, l, m, n, o, p, q, r, s, t, u, v, w, x, y, z, aa, ab, ac, ad, ae, af, ag, ah, ai, aj, ak, al];
    }

    [FuzzTarget]
    public static void Span(int value, ReadOnlySpan<byte> rest) => LastArguments = [value, rest.ToArray()];

    [FuzzTarget]
    public static void SpanNotLast(ReadOnlySpan<byte> first, Span<byte> rest) => LastArguments = [first.ToArray(), rest.ToArray()];

    [FuzzTarget]
    public static void StringNotLast(string first, string last) => LastArguments = [first, last];

    [FuzzTarget]
    public static void StringThenFuzzInput(string first, FuzzInput input) => LastArguments = [first, input.ReadRemainingString()];

    [FuzzTarget]
    public static void OnlyFuzzInput(FuzzInput input) => LastArguments = [input.ReadInt32()];

    [FuzzTarget]
    public static void LastArray(byte first, short[] items) => LastArguments = [first, items];

    [FuzzTarget]
    public static void ArrayNotLast(byte[][] items, byte last) => LastArguments = [items, last];

    [FuzzTarget]
    public static void Nullable(int? value) => LastArguments = [value];

    [FuzzTarget]
    public static void Flags(TestFlags value, TestFlags[] values) => LastArguments = [value, values];

    [FuzzTarget]
    public static void Providers([FuzzValueProvider(typeof(ParameterProvider))] int parameter, TypeProvided type, AssemblyProvided assembly, TypeProvided[] types)
        => LastArguments = [parameter, type, assembly, types];

    [FuzzTarget]
    public static void Throws(int value) => throw new InvalidOperationException("sync " + value);

    [FuzzTarget]
    public static async Task ThrowsAsync(int value)
    {
        await Task.Yield();
        throw new InvalidOperationException("async " + value);
    }

    [FuzzTarget]
    public static async ValueTask ThrowsValueTask(int value)
    {
        await Task.Yield();
        throw new InvalidOperationException("valuetask " + value);
    }

    [FuzzTarget]
    public static ValueTask<int> ValueTaskOfT(int value) => ValueTask.FromResult(value);

    [FuzzTarget]
    public static int ReturnsInt(int value) => value;

    [FuzzTarget("CustomName")]
    private static void PrivateTarget(byte value) => LastArguments = [value];

    [FuzzTarget]
    public static string ReturnsString(string value) => value;

    // The largest generic call: 16 parameters, the last one a span
    [FuzzTarget]
    public static void SixteenParameters(byte a, byte b, byte c, byte d, byte e, byte f, byte g, byte h, byte i, byte j, byte k, byte l, byte m, byte n, byte o, ReadOnlySpan<byte> rest)
        => LastArguments = [a, b, c, d, e, f, g, h, i, j, k, l, m, n, o, rest.ToArray()];

    // More parameters than the generic calls: called with reflection
    [FuzzTarget]
    public static int SeventeenParameters(byte a, byte b, byte c, byte d, byte e, byte f, byte g, byte h, byte i, byte j, byte k, byte l, byte m, byte n, byte o, byte p, byte q)
        => q == 0xFF ? throw new InvalidOperationException("reflection " + a) : a + q;
}

internal static class InvalidTargets
{
    [FuzzTarget]
    public static void TwoFuzzInputs(FuzzInput a, FuzzInput b) { _ = a; _ = b; }

    [FuzzTarget]
    public static void FuzzInputNotLast(FuzzInput a, int b) { _ = a; _ = b; }

    [FuzzTarget]
    public static void Unsupported(object value) => _ = value;

    [FuzzTarget]
    public static void UnsupportedElement(object[] value) => _ = value;

    [FuzzTarget]
    public static void RefParameter(ref int value) => _ = value;

    [FuzzTarget]
    public static void Generic<T>(T value) => _ = value;

    [FuzzTarget]
    public static void WrongProvider([FuzzValueProvider(typeof(ParameterProvider))] string value) => _ = value;

    [FuzzTarget]
    public static void NotAProviderType([FuzzValueProvider(typeof(NotAProvider))] int value) => _ = value;

    [FuzzTarget]
    public static Span<byte> ReturnsSpan(int value) => new byte[value];

    [FuzzTarget]
    public static void SeventeenParametersWithSpan(byte a, byte b, byte c, byte d, byte e, byte f, byte g, byte h, byte i, byte j, byte k, byte l, byte m, byte n, byte o, byte p, ReadOnlySpan<byte> rest)
        => _ = rest.Length;
}

internal sealed class InstanceTargets
{
    [FuzzTarget]
    public void Instance(int value) => _ = value;
}

public sealed class FuzzTargetInvokerTests
{
    private static FuzzTargetInvoker Create(string name) => FuzzTargetInvoker.Create(FuzzTargetDiscovery.Find(typeof(FuzzTargetInvokerTests).Assembly, name));

    private static object?[] Invoke(string name, byte[] data)
    {
        InvokerTargets.LastArguments = null;
        Create("InvokerTargets." + name).InvokeAndWait(new FuzzInput(data));
        return InvokerTargets.LastArguments!;
    }

    [Fact]
    public void AllTypes_RandomInputs_NeverThrow()
    {
        var invoker = Create("InvokerTargets.AllTypes");
        var random = new Random(1);
        for (var iteration = 0; iteration < 2000; iteration++)
        {
            var data = new byte[random.Next(0, 512)];
            random.NextBytes(data);
            var input = new FuzzInput(data, trackReads: true);
            invoker.InvokeAndWait(input);

            var args = InvokerTargets.LastArguments!;
            Assert.Equal(38, args.Length);
            Assert.True(Enum.IsDefined((TestEnum)args[24]!));
            Assert.All((TestEnum[])args[37]!, value => Assert.True(Enum.IsDefined(value)));
            Assert.True(input.Position <= data.Length);
        }
    }

    [Fact]
    public void AllTypes_EmptyInput()
    {
        var args = Invoke("AllTypes", []);
        Assert.Equal(false, args[0]);
        Assert.Equal(0m, args[17]);
        Assert.Equal(TestEnum.A, args[24]);
        Assert.Null(args[25]);
        Assert.Equal("", args[26]);
        Assert.Empty((int[])args[30]!);
        Assert.Empty((TestEnum[])args[37]!);
    }

    [Fact]
    public void Decimal_AlwaysValid()
    {
        var random = new Random(2);
        for (var i = 0; i < 1000; i++)
        {
            var data = new byte[13];
            random.NextBytes(data);
            var value = new FuzzInput(data).ReadDecimal();
            Assert.Equal(value, decimal.Parse(value.ToString(System.Globalization.CultureInfo.InvariantCulture), System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    [Fact]
    public void LastSpan_TakesRemainingBytes()
    {
        var args = Invoke("Span", [1, 0, 0, 0, 5, 6, 7]);
        Assert.Equal(1, args[0]);
        Assert.Equal(new byte[] { 5, 6, 7 }, args[1]);
    }

    [Fact]
    public void SpanNotLast_UsesVariableLengthEncoding()
    {
        var args = Invoke("SpanNotLast", [1, 2, (byte)'\\', 0, 3, 4]);
        Assert.Equal(new byte[] { 1, 2 }, args[0]);
        Assert.Equal(new byte[] { 3, 4 }, args[1]);
    }

    [Fact]
    public void StringNotLast_UsesVariableLengthEncoding()
    {
        var args = Invoke("StringNotLast", Encoding.UTF8.GetBytes("abc\\0def\\ghi"));
        Assert.Equal("abc", args[0]);
        Assert.Equal("def\\ghi", args[1]);
    }

    [Fact]
    public void FuzzInputGetsRemainingBytes()
    {
        var args = Invoke("StringThenFuzzInput", Encoding.UTF8.GetBytes("abc\\0def"));
        Assert.Equal("abc", args[0]);
        Assert.Equal("def", args[1]);
    }

    [Fact]
    public void OnlyFuzzInput()
    {
        var args = Invoke("OnlyFuzzInput", [42, 0, 0, 0]);
        Assert.Equal(42, args[0]);
    }

    [Fact]
    public void LastArray_ReadsUntilExhausted()
    {
        var args = Invoke("LastArray", [9, 1, 0, 2, 0, 3]);
        Assert.Equal((byte)9, args[0]);
        Assert.Equal(new short[] { 1, 2, 3 }, args[1]);
    }

    [Fact]
    public void ArrayNotLast_IsLengthPrefixed()
    {
        var args = Invoke("ArrayNotLast", [2, 1, (byte)'\\', 0, 2, (byte)'\\', 0, 42]);
        Assert.Equal(new byte[][] { [1], [2] }, args[0]);
        Assert.Equal((byte)42, args[1]);
    }

    [Fact]
    public void FlagsEnum_DecodesCombinations()
    {
        // One byte per value: a bit mask of the defined flags (IgnoreCase, MatchLeadingDot)
        var args = Invoke("Flags", [3, 0, 1, 2, 3, 0xFF]);
        Assert.Equal(TestFlags.IgnoreCase | TestFlags.MatchLeadingDot, args[0]);
        Assert.Equal([TestFlags.None, TestFlags.IgnoreCase, TestFlags.MatchLeadingDot, TestFlags.IgnoreCase | TestFlags.MatchLeadingDot, TestFlags.IgnoreCase | TestFlags.MatchLeadingDot], (TestFlags[])args[1]!);
    }

    [Fact]
    public void Nullable_FalseIsNull()
    {
        Assert.Null(Invoke("Nullable", [0, 5, 0, 0, 0])[0]);
        Assert.Equal(5, Invoke("Nullable", [1, 5, 0, 0, 0])[0]);
    }

    [Fact]
    public void Providers_ParameterTypeAndAssembly()
    {
        var args = Invoke("Providers", [3, 4, 5, 6, 7]);
        Assert.Equal(-3, args[0]);
        Assert.Equal(new TypeProvided("type:4"), args[1]);
        Assert.Equal(new AssemblyProvided(1005), args[2]);
        Assert.Equal([new TypeProvided("type:6"), new TypeProvided("type:7")], (TypeProvided[])args[3]!);
    }

    [Fact]
    public void Exceptions_AreNotWrapped()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => Create("InvokerTargets.Throws").InvokeAndWait(new FuzzInput([1, 0, 0, 0])));
        Assert.Equal("sync 1", ex.Message);
    }

    [Fact]
    public void Exceptions_KeepTheFrameOfTheTarget()
    {
        // The target is called through its function pointer: it is not inlined into the call, even when it is small
        var ex = Assert.Throws<InvalidOperationException>(() => Create("InvokerTargets.Throws").InvokeAndWait(new FuzzInput([1, 0, 0, 0])));
        Assert.Contains("InvokerTargets.Throws(", ex.StackTrace, StringComparison.Ordinal);
        Assert.Contains("Meziantou.FuzzTesting.Core.FuzzTargetInvoker.", ex.StackTrace, StringComparison.Ordinal);
    }

    [Fact]
    public void SixteenParameters_WithSpan()
    {
        var args = Invoke("SixteenParameters", [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 99, 100]);
        Assert.Equal([(byte)1, (byte)2, (byte)3, (byte)4, (byte)5, (byte)6, (byte)7, (byte)8, (byte)9, (byte)10, (byte)11, (byte)12, (byte)13, (byte)14, (byte)15], args[..15]);
        Assert.Equal([(byte)99, (byte)100], (byte[])args[15]!);
    }

    [Fact]
    public void SeventeenParameters_CalledWithReflection()
    {
        var invoker = Create("InvokerTargets.SeventeenParameters");
        Assert.Equal(1 + 0x10, invoker.Invoke(new FuzzInput([1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x10])));

        var ex = Assert.Throws<InvalidOperationException>(() => invoker.InvokeAndWait(new FuzzInput([7, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0xFF])));
        Assert.Equal("reflection 7", ex.Message);
    }

    [Fact]
    public void ReferenceTypeResult_IsReturned()
    {
        Assert.Equal("abc", Create("InvokerTargets.ReturnsString").Invoke(new FuzzInput("abc"u8.ToArray())));
    }

    [Fact]
    public void AsyncTask_IsAwaited()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => Create("InvokerTargets.ThrowsAsync").InvokeAndWait(new FuzzInput([2, 0, 0, 0])));
        Assert.Equal("async 2", ex.Message);
    }

    [Fact]
    public void ValueTask_IsAwaited()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => Create("InvokerTargets.ThrowsValueTask").InvokeAndWait(new FuzzInput([3, 0, 0, 0])));
        Assert.Equal("valuetask 3", ex.Message);
    }

    [Fact]
    public async Task ValueTaskOfT_IsConvertedToTask()
    {
        var result = Create("InvokerTargets.ValueTaskOfT").Invoke(new FuzzInput([4, 0, 0, 0]));
        var task = Assert.IsType<Task<int>>(result);
        Assert.Equal(4, await task);
    }

    [Fact]
    public void ReturnValue_IsBoxed()
    {
        Assert.Equal(5, Create("InvokerTargets.ReturnsInt").Invoke(new FuzzInput([5, 0, 0, 0])));
    }

    [Fact]
    public void PrivateTarget_WithCustomName()
    {
        InvokerTargets.LastArguments = null;
        Create("CustomName").InvokeAndWait(new FuzzInput([8]));
        Assert.Equal((byte)8, InvokerTargets.LastArguments![0]);
    }

    [Theory]
    [InlineData("TwoFuzzInputs", "Only one is allowed")]
    [InlineData("FuzzInputNotLast", "must be the last parameter")]
    [InlineData("Unsupported", "is not supported")]
    [InlineData("UnsupportedElement", "is not supported")]
    [InlineData("RefParameter", "must not be ref")]
    [InlineData("Generic", "must not be generic")]
    [InlineData("WrongProvider", "must implement IFuzzValueProvider<System.String>")]
    [InlineData("NotAProviderType", "must implement IFuzzValueProvider<System.Int32>")]
    [InlineData("ReturnsSpan", "is not supported")]
    [InlineData("SeventeenParametersWithSpan", "can't have a span parameter")]
    public void InvalidTargets_AreRejected(string name, string expectedMessage)
    {
        var ex = Assert.Throws<FuzzTargetException>(() => Create("InvalidTargets." + name));
        Assert.Contains(expectedMessage, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void InstanceTarget_IsRejected()
    {
        var ex = Assert.Throws<FuzzTargetException>(() => Create("InstanceTargets.Instance"));
        Assert.Contains("must be static", ex.Message, StringComparison.Ordinal);
    }
}
