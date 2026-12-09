using System.Reflection;
using System.Runtime.InteropServices;
using Meziantou.FuzzTesting.Instrumentation;
using Meziantou.FuzzTesting.Runtime;
using Samples.Targets;

namespace Meziantou.FuzzTesting.Tests;

[Collection(RuntimeCollection.Name)]
public sealed unsafe class InstrumentationTests : IClassFixture<InstrumentedSamples>, IDisposable
{
    private const int MapSize = FuzzRuntime.DefaultCoverageSize;
    private static readonly int[] Inputs = [.. Enumerable.Range(-8, 30), 100, 1_000_000, int.MinValue, int.MaxValue];

    private readonly InstrumentedSamples _samples;
    private readonly byte* _coverage;

    public InstrumentationTests(InstrumentedSamples samples)
    {
        _samples = samples;
        _coverage = (byte*)NativeMemory.AllocZeroed(MapSize);
        FuzzRuntime.Attach(_coverage, MapSize, null);
    }

    public void Dispose()
    {
        FuzzRuntime.Detach();
        NativeMemory.Free(_coverage);
    }

    public static TheoryData<string> MethodNames => new(InstrumentationSamples.AllMethodNames);

    [Fact]
    public void AssemblyIsInstrumented()
    {
        Assert.True(_samples.Result.IsInstrumented);
        Assert.True(_samples.Result.BlockCount > 100);
        Assert.Contains(_samples.Assembly.GetCustomAttributesData(), a => a.AttributeType == typeof(FuzzingInstrumentedAttribute));
    }

    [Theory]
    [MemberData(nameof(MethodNames))]
    public void InstrumentedMethod_BehavesLikeOriginal(string methodName)
    {
        var original = typeof(InstrumentationSamples).GetMethod(methodName)!;
        var instrumented = _samples.Assembly.GetType(typeof(InstrumentationSamples).FullName!)!.GetMethod(methodName)!;
        foreach (var input in Inputs)
        {
            var expected = InvokeAndCapture(original, input);
            var actual = InvokeAndCapture(instrumented, input);
            Assert.Equal(expected, actual);
        }
    }

    private static string? InvokeAndCapture(MethodInfo method, int input)
    {
        try
        {
            return (string?)method.Invoke(null, [input]);
        }
        catch (TargetInvocationException ex)
        {
            return "exception:" + ex.InnerException!.GetType().FullName + ":" + ex.InnerException.Message;
        }
    }

    [Theory]
    [MemberData(nameof(MethodNames))]
    public void InstrumentedMethod_RecordsCoverage(string methodName)
    {
        var instrumented = _samples.Assembly.GetType(typeof(InstrumentationSamples).FullName!)!.GetMethod(methodName)!;
        FuzzRuntime.ResetCoverage();
        instrumented.Invoke(null, [3]);
        Assert.Contains(FuzzRuntime.CoverageMapSpan.ToArray(), b => b != 0);
    }

    [Fact]
    public void OriginalMethod_DoesNotRecordCoverage()
    {
        FuzzRuntime.ResetCoverage();
        InstrumentationSamples.Branches(3);
        Assert.DoesNotContain(FuzzRuntime.CoverageMapSpan.ToArray(), b => b != 0);
    }

    [Theory]
    [InlineData(nameof(InstrumentationSamples.Branches), -1, 0)]
    [InlineData(nameof(InstrumentationSamples.Branches), 12, 13)]
    [InlineData(nameof(InstrumentationSamples.Switch), 1, 2)]
    [InlineData(nameof(InstrumentationSamples.Exceptions), -1, -2)]
    [InlineData(nameof(InstrumentationSamples.Exceptions), 5, 6)]
    [InlineData(nameof(InstrumentationSamples.Patterns), -1, 0)]
    [InlineData(nameof(InstrumentationSamples.Iterator), 1, 4)]
    [InlineData(nameof(InstrumentationSamples.Lambdas), 4, 5)]
    [InlineData(nameof(InstrumentationSamples.Async), 0, 3)]
    public void DifferentPaths_GiveDifferentMaps(string methodName, int input1, int input2)
    {
        var instrumented = _samples.Assembly.GetType(typeof(InstrumentationSamples).FullName!)!.GetMethod(methodName)!;
        var first = Run(instrumented, input1);
        var second = Run(instrumented, input2);
        Assert.NotEqual(first, second);
    }

    [Fact]
    public void StateTransitions_AreExtraFeatures()
    {
        var map = InstrumentationMap.Load(_samples.MapPath);
        var states = map.States.Where(s => s.Method.EndsWith("InstrumentationSamples::States", StringComparison.Ordinal)).ToList();

        // The local (and the temporaries of the switch expression), the field of the class, the field of the struct and
        // the static field. A field has the same id at each store; the [Flags] enum is not a state.
        Assert.True(states.Select(s => s.Id).Distinct().Count() >= 4);
        Assert.Contains(map.States, s => s.Method.EndsWith("InstrumentationSamples::States", StringComparison.Ordinal) && states.Count(o => o.Id == s.Id) > 1);

        var instrumented = _samples.Assembly.GetType(typeof(InstrumentationSamples).FullName!)!.GetMethod(nameof(InstrumentationSamples.States))!;
        var extra = (byte*)NativeMemory.AllocZeroed(MapSize + FuzzRuntime.DefaultExtraFeatureSize);
        try
        {
            FuzzRuntime.Attach(extra, MapSize, null, FuzzRuntime.DefaultExtraFeatureSize);
            var short1 = RunExtra(instrumented, 2);
            var long1 = RunExtra(instrumented, 4);
            var odd = RunExtra(instrumented, 3);
            Assert.Equal(RunExtra(instrumented, 2), short1);

            // Idle → Running → Paused: more transitions; Running → Stopped: other transitions
            Assert.True(long1.Count(b => b != 0) > short1.Count(b => b != 0));
            Assert.NotEqual(long1, odd);
        }
        finally
        {
            FuzzRuntime.Attach(_coverage, MapSize, null);
            NativeMemory.Free(extra);
        }

        static byte[] RunExtra(MethodInfo method, int input)
        {
            // The static field keeps its value from the previous call: its first transition would depend on it
            method.DeclaringType!.GetField("s_lastPhase", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, Enum.ToObject(method.DeclaringType.GetField("s_lastPhase", BindingFlags.NonPublic | BindingFlags.Static)!.FieldType, 0));
            FuzzRuntime.ResetCoverage();
            method.Invoke(null, [input]);
            return FuzzRuntime.ExtraFeatureSpan.ToArray();
        }
    }

    [Fact]
    public void SamePath_GivesSameMap()
    {
        var instrumented = _samples.Assembly.GetType(typeof(InstrumentationSamples).FullName!)!.GetMethod(nameof(InstrumentationSamples.Branches))!;
        Assert.Equal(Run(instrumented, 2), Run(instrumented, 3));
    }

    [Fact]
    public void LoopIterationCount_ChangesHitCounts()
    {
        var instrumented = _samples.Assembly.GetType(typeof(InstrumentationSamples).FullName!)!.GetMethod(nameof(InstrumentationSamples.Recursion))!;
        var first = Run(instrumented, 3);
        var second = Run(instrumented, 10);
        Assert.Equal(first.Select(b => b != 0), second.Select(b => b != 0));
        Assert.NotEqual(first, second);
    }

    [Fact]
    public void Map_DescribesBlocks()
    {
        var map = InstrumentationMap.Load(_samples.MapPath);
        Assert.Equal("Samples.Targets", map.AssemblyName);
        Assert.Equal(_samples.Result.BlockCount, map.Blocks.Count);
        Assert.Equal(map.Blocks.Count, map.Blocks.Select(b => b.Id).Distinct().Count());
        Assert.Contains(map.Blocks, b => b.Method.EndsWith("InstrumentationSamples::Branches", StringComparison.Ordinal) && b.ILOffset == 0);
        Assert.Contains(map.Blocks, b => b.Document is not null && b.Document.EndsWith("InstrumentationSamples.cs", StringComparison.Ordinal) && b.Line > 0);
    }

    [Fact]
    public void RecordedEdges_MatchMapIds()
    {
        var map = InstrumentationMap.Load(_samples.MapPath);
        var branchesBlockIds = map.Blocks.Where(b => b.Method.EndsWith("InstrumentationSamples::Branches", StringComparison.Ordinal) && b.ILOffset == 0).Select(b => b.Id).ToList();
        var entryId = Assert.Single(branchesBlockIds);
        var instrumented = _samples.Assembly.GetType(typeof(InstrumentationSamples).FullName!)!.GetMethod(nameof(InstrumentationSamples.Branches))!;
        var coverage = Run(instrumented, 3);
        Assert.NotEqual(0, coverage[entryId & (MapSize - 1)]);
    }

    [Fact]
    public void StackTraces_KeepLineNumbers()
    {
        var instrumented = _samples.Assembly.GetType(typeof(InstrumentationSamples).FullName!)!.GetMethod(nameof(InstrumentationSamples.Recursion))!;
        var ex = Assert.Throws<TargetInvocationException>(() => instrumented.Invoke(null, [int.MinValue]));
        Assert.Contains("InstrumentationSamples.cs:line", ex.InnerException!.StackTrace, StringComparison.Ordinal);
    }

    [Fact]
    public void InstrumentingTwice_GivesSameIds()
    {
        var output = Path.Combine(_samples.Directory, "second", "Samples.Targets.dll");
        new AssemblyInstrumenter().InstrumentAssembly(typeof(InstrumentationSamples).Assembly.Location, output);
        var first = InstrumentationMap.Load(_samples.MapPath);
        var second = InstrumentationMap.Load(Path.ChangeExtension(output, null) + InstrumentationMap.FileExtension);
        Assert.Equal(first.Blocks.Select(b => b.Id), second.Blocks.Select(b => b.Id));
    }

    [Fact]
    public void AlreadyInstrumentedAssembly_IsNotInstrumentedAgain()
    {
        var output = Path.Combine(_samples.Directory, "twice", "Samples.Targets.dll");
        var result = new AssemblyInstrumenter().InstrumentAssembly(_samples.InstrumentedPath, output);
        Assert.False(result.IsInstrumented);
    }

    [Fact]
    public void NativeFile_IsNotInstrumented()
    {
        var input = Path.Combine(_samples.Directory, "native.dll");
        File.WriteAllBytes(input, [0x4D, 0x5A, 1, 2, 3]);
        var result = new AssemblyInstrumenter().InstrumentAssembly(input, Path.Combine(_samples.Directory, "native-out.dll"));
        Assert.False(result.IsInstrumented);
    }

    [Fact]
    public void ReferenceAssembly_IsNotInstrumented()
    {
        // <dotnet>/shared/Microsoft.NETCore.App/<version>/System.Private.CoreLib.dll => <dotnet>/packs/Microsoft.NETCore.App.Ref
        var dotnetRoot = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "..", "..", ".."));
        var packs = Path.Combine(dotnetRoot, "packs", "Microsoft.NETCore.App.Ref");
        var referenceAssembly = Directory.Exists(packs) ? Directory.GetFiles(packs, "System.Runtime.dll", SearchOption.AllDirectories).FirstOrDefault() : null;
        Assert.SkipUnless(referenceAssembly is not null, "Reference assemblies not found");
        var result = new AssemblyInstrumenter().InstrumentAssembly(referenceAssembly, Path.Combine(_samples.Directory, "ref", "System.Runtime.dll"));
        Assert.False(result.IsInstrumented);
    }

    [Fact]
    public void BranchOutcomeMap_GivesTheEdgesThatCoverageRecords()
    {
        // The concolic instrumentation records the coverage edge of each outcome of its branches: they must be the edges the
        // coverage instrumentation records when the outcome is taken
        using var symbolic = new SymbolicInstrumentedSamples();
        var branches = new Dictionary<int, BranchBlocks>();
        BranchOutcomeMap.Load(Path.ChangeExtension(symbolic.InstrumentedPath, null) + BranchOutcomeMap.FileExtension, branches);
        var sites = InstrumentationMap.Load(symbolic.MapPath).Comparisons
            .Where(p => p.Method == "Samples.Targets.SymbolicSamples::CoupledEquations")
            .Select(p => p.Id)
            .ToArray();
        Assert.Equal(2, sites.Length);

        var edges = sites.SelectMany(site => new[] { branches[site].GetEdge(0, MapSize - 1), branches[site].GetEdge(1, MapSize - 1) }).ToArray();
        Assert.Equal(4, edges.Distinct().Count());

        var method = _samples.Assembly.GetType(typeof(SymbolicSamples).FullName!)!.GetMethod(nameof(SymbolicSamples.CoupledEquations))!;
        int[] HitEdges(int a, int b)
        {
            FuzzRuntime.ResetCoverage();
            method.Invoke(null, [a, b]);
            var map = FuzzRuntime.CoverageMapSpan.ToArray();
            return [.. edges.Where(e => map[e] != 0)];
        }

        var first = HitEdges(5, 7); // The first condition is false
        var second = HitEdges(0x1234567 + 1, 0xFEDCBA - 1); // The first is true, the second false
        var third = HitEdges(0x1234567, 0xFEDCBA); // Both are true
        Assert.Single(first);
        Assert.Equal(2, second.Length);
        Assert.Equal(2, third.Length);
        Assert.Equal(4, first.Concat(second).Concat(third).Distinct().Count());
    }

    private static byte[] Run(MethodInfo method, int input)
    {
        FuzzRuntime.ResetCoverage();
        method.Invoke(null, [input]);
        return FuzzRuntime.CoverageMapSpan.ToArray();
    }
}
