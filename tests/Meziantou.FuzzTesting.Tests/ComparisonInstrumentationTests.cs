using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Meziantou.FuzzTesting.Instrumentation;
using Meziantou.FuzzTesting.Runtime;
using Mono.Cecil;
using Samples.Targets;

namespace Meziantou.FuzzTesting.Tests;

[Collection(RuntimeCollection.Name)]
public sealed unsafe class ComparisonInstrumentationTests : IClassFixture<InstrumentedSamples>, IDisposable
{
    private const int MapSize = FuzzRuntime.DefaultCoverageSize;
    private readonly InstrumentedSamples _samples;
    private readonly byte* _coverage;
    private readonly byte* _cmpLogRegion;
    private readonly CmpLogHeader* _cmpLog;

    public ComparisonInstrumentationTests(InstrumentedSamples samples)
    {
        _samples = samples;
        _coverage = (byte*)NativeMemory.AllocZeroed(MapSize);
        _cmpLogRegion = (byte*)NativeMemory.AllocZeroed((nuint)CmpLogHeader.GetRegionSize(CmpLogHeader.DefaultSlotCount));
        CmpLogHeader.Initialize(_cmpLogRegion, CmpLogHeader.DefaultSlotCount);
        _cmpLog = (CmpLogHeader*)_cmpLogRegion;
        _cmpLog->Enabled = 1;
        FuzzRuntime.Attach(_coverage, MapSize, _cmpLog);
    }

    public void Dispose()
    {
        FuzzRuntime.Detach();
        NativeMemory.Free(_coverage);
        NativeMemory.Free(_cmpLogRegion);
    }

    private List<CmpLogEntry> Run(string methodName, object argument)
    {
        CmpLogHeader.Reset(_cmpLog);
        var method = _samples.Assembly.GetType(typeof(InstrumentationSamples).FullName!)!.GetMethod(methodName)!;
        method.Invoke(null, [argument]);
        return CmpLogHeader.ReadEntries(_cmpLog);
    }

    [Fact]
    public void Map_ContainsComparisons()
    {
        Assert.True(_samples.Result.ComparisonCount > 10);
        var map = InstrumentationMap.Load(_samples.MapPath);
        Assert.Contains(map.Comparisons, c => c.Kind == "Equal" && c.Method.Contains("Comparisons", StringComparison.Ordinal));
        Assert.Contains(map.Comparisons, c => c.Kind == "Switch");
        Assert.Contains(map.Comparisons, c => c.Kind == "String.op_Equality");
        Assert.All(map.Comparisons, c => Assert.NotEqual(0, c.Id));
        Assert.Equal(map.Comparisons.Count, map.Comparisons.Select(c => c.Id).Distinct().Count());
    }

    [Fact]
    public void IntegerComparisons_AreRecorded()
    {
        var entries = Run(nameof(InstrumentationSamples.Comparisons), 12);

        // l > 1_000_000_000_000 (long). Release builds branch on the opposite condition (l <= 1_000_000_000_000): the
        // kind depends on the compiler, the result is always the one of the kind.
        var longCompare = Assert.Single(entries, e => e.IntegerSize == 8 && e.Integer2 == 1_000_000_000_000);
        Assert.Equal(12, longCompare.Integer1);
        Assert.True(longCompare.Kind is CmpKind.GreaterThan or CmpKind.LessThanOrEqual, longCompare.Kind.ToString());
        Assert.Equal(longCompare.Kind == CmpKind.GreaterThan ? 0 : 1, longCompare.Result);

        // value >= 7, value != 3, value == 4
        Assert.Contains(entries, e => e.IntegerSize == 4 && (int)e.Integer1 == 12 && (int)e.Integer2 == 7);
        Assert.Contains(entries, e => e.IntegerSize == 4 && (int)e.Integer1 == 12 && (int)e.Integer2 == 3);
        Assert.Contains(entries, e => e.IntegerSize == 4 && (int)e.Integer1 == 12 && (int)e.Integer2 == 4 && ((e.Kind == CmpKind.Equal && e.Result == 0) || (e.Kind == CmpKind.NotEqual && e.Result == 1)));

        // (nint)value < 2
        Assert.Contains(entries, e => e.IntegerSize == 8 && e.Integer1 == 12 && e.Integer2 == 2);
    }

    [Fact]
    public void UnsignedComparison_UsesUnsignedKind()
    {
        var entries = Run(nameof(InstrumentationSamples.Comparisons), -1);
        var entry = Assert.Single(entries, e => e.IntegerSize == 4 && (int)e.Integer2 == 10 && e.Kind is CmpKind.GreaterThanUnsigned or CmpKind.LessThanOrEqualUnsigned);
        Assert.Equal(-1, (int)entry.Integer1);

        // (uint)-1 > 10
        Assert.Equal(entry.Kind == CmpKind.GreaterThanUnsigned ? 1 : 0, entry.Result);
    }

    [Fact]
    public void StringAndSpanComparisons_AreRecorded()
    {
        var entries = Run(nameof(InstrumentationSamples.Comparisons), 12);
        Assert.Contains(entries, e => e.Kind == CmpKind.StringEquals && Text(e.GetOperand1()) == "12" && Text(e.GetOperand2()) == "12" && e.Result == 1);
        Assert.Contains(entries, e => e.Kind == CmpKind.StringStartsWith && Text(e.GetOperand2()) == "1" && e.Result == 1);
        Assert.Contains(entries, e => e.Kind == CmpKind.StringEquals && Text(e.GetOperand1()) == "12" && Text(e.GetOperand2()) == "13" && e.Result == 0);
        Assert.Contains(entries, e => e.Kind == CmpKind.MemoryEquals && e.GetOperand2().AsSpan().SequenceEqual(new byte[] { 14, 0, 0, 0 }) && e.GetOperand1().AsSpan().SequenceEqual(new byte[] { 12, 0, 0, 0 }));
    }

    [Fact]
    public void Switch_IsRecorded()
    {
        var entries = Run(nameof(InstrumentationSamples.Switch), 3);
        var entry = Assert.Single(entries, e => e.Kind == CmpKind.Switch && e.Integer2 == 6);
        Assert.Equal(3, entry.Integer1);
        Assert.Equal(1, entry.Result);

        // The string switch compares the value with the cases (Debug), or switches on its first character (Release:
        // the length, then a switch on value[0] - '1' with 8 cases)
        Assert.Contains(entries, e => (e.Kind == CmpKind.StringEquals && Text(e.GetOperand1()) == "3") || (e.Kind == CmpKind.Switch && e.Integer1 == 2 && e.Integer2 == 8));
    }

    [Fact]
    public void Disabled_RecordsNothing()
    {
        _cmpLog->Enabled = 0;
        var entries = Run(nameof(InstrumentationSamples.Comparisons), 12);
        Assert.Empty(entries);
    }

    [Fact]
    public void WithoutComparisons_OnlyBlocksAreInstrumented()
    {
        var directory = Directory.CreateTempSubdirectory("fuzz-nocmp-").FullName;
        try
        {
            var output = Path.Combine(directory, "Samples.Targets.dll");
            var options = new InstrumentationOptions { InstrumentComparisons = false };
            var result = new AssemblyInstrumenter().InstrumentAssembly(typeof(InstrumentationSamples).Assembly.Location, output, options);
            Assert.True(result.IsInstrumented);
            Assert.Equal(0, result.ComparisonCount);
            Assert.True(result.BlockCount > 100);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("System.String", "op_Equality", false, new[] { "System.String", "System.String" }, "StringEquals")]
    [InlineData("System.String", "StartsWith", true, new[] { "System.String", "System.StringComparison" }, "StringStartsWithComparison")]
    [InlineData("System.String", "StartsWith", true, new[] { "System.Char" }, null)]
    [InlineData("System.String", "Concat", false, new[] { "System.String", "System.String" }, null)]
    [InlineData("System.Object", "Equals", true, new[] { "System.Object" }, null)]
    public void GetWrapperName(string type, string name, bool hasThis, string[] parameters, string? expected)
    {
        using var module = ModuleDefinition.CreateModule("test", ModuleKind.Dll);
        var declaringType = new TypeReference(type.Split('.')[0], type.Split('.')[1], module, module.TypeSystem.CoreLibrary);
        var method = new MethodReference(name, module.TypeSystem.Boolean, declaringType) { HasThis = hasThis };
        foreach (var parameter in parameters)
        {
            var parameterType = new TypeReference(parameter.Split('.')[0], parameter.Split('.')[1], module, module.TypeSystem.CoreLibrary);
            method.Parameters.Add(new ParameterDefinition(parameterType));
        }

        Assert.Equal(expected, ComparisonInstrumenter.GetWrapperName(method));
    }

    [Fact]
    public void InstrumentedTarget_StillThrowsSameExceptions()
    {
        // Comparisons on strings redirected to wrappers keep the null behavior of instance methods
        var method = _samples.Assembly.GetType(typeof(InstrumentationSamples).FullName!)!.GetMethod(nameof(InstrumentationSamples.Comparisons))!;
        var exception = Record.Exception(() => method.Invoke(null, [int.MinValue]));
        Assert.Null(exception);
    }

    private static string Text(byte[] bytes) => Encoding.UTF8.GetString(bytes);
}
