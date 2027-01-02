using System.Buffers.Binary;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Meziantou.FuzzTesting.Engine.Fuzzing;
using Meziantou.FuzzTesting.Runtime;
using Meziantou.FuzzTesting.Solver;
using Samples.Targets;

namespace Meziantou.FuzzTesting.Tests;

/// <summary>Runs the samples instrumented for concolic execution in-process, and explores them with <see cref="ConcolicExplorer"/>.</summary>
[Collection(RuntimeCollection.Name)]
public sealed unsafe class SymbolicExecutionTests : IClassFixture<SymbolicInstrumentedSamples>, IDisposable
{
    private const int NodeCapacity = 64 * 1024;
    private const int BranchCapacity = 4 * 1024;
    private static readonly int[] Inputs = [.. Enumerable.Range(-8, 30), 100, 1_000_000, int.MinValue, int.MaxValue];

    private readonly SymbolicInstrumentedSamples _samples;
    private readonly byte* _region;

    public SymbolicExecutionTests(SymbolicInstrumentedSamples samples)
    {
        _samples = samples;
        var size = SymbolicTraceHeader.GetRegionSize(NodeCapacity, BranchCapacity);
        _region = (byte*)NativeMemory.AllocZeroed((nuint)size);
        SymbolicTraceHeader.Initialize(_region, NodeCapacity, BranchCapacity);
        Symbolic.Attach((SymbolicTraceHeader*)_region);
    }

    private SymbolicTraceHeader* Header => (SymbolicTraceHeader*)_region;

    public void Dispose()
    {
        Symbolic.EndExecution();
        Symbolic.Detach();
        NativeMemory.Free(_region);
    }

    public static TheoryData<string> InstrumentationMethodNames => new(InstrumentationSamples.AllMethodNames);

    [Fact]
    public void CheckedUnsignedOperations_OperandsWithTheHighBit()
    {
        Assert.Equal(-54, Symbolic.Binary32(-16, 38, 0, (int)SymbolicInstruction.SubOvfUn));
        Assert.Equal(-15, Symbolic.Binary32(-16, 1, 0, (int)SymbolicInstruction.AddOvfUn));
        Assert.Equal(-16, Symbolic.Binary32(-16, 1, 0, (int)SymbolicInstruction.MulOvfUn));
        Assert.Equal(-54, Symbolic.Binary64(-16, 38, 0, (int)SymbolicInstruction.SubOvfUn));
        Assert.Equal(-15, Symbolic.Binary64(-16, 1, 0, (int)SymbolicInstruction.AddOvfUn));
        Assert.Equal(-16, Symbolic.Binary64(-16, 1, 0, (int)SymbolicInstruction.MulOvfUn));

        Assert.Throws<OverflowException>(() => Symbolic.Binary32(1, -1, 0, (int)SymbolicInstruction.SubOvfUn));
        Assert.Throws<OverflowException>(() => Symbolic.Binary32(-1, 1, 0, (int)SymbolicInstruction.AddOvfUn));
        Assert.Throws<OverflowException>(() => Symbolic.Binary64(-1, 2, 0, (int)SymbolicInstruction.MulOvfUn));
    }

    [Fact]
    public void AssemblyIsInstrumented()
    {
        Assert.True(_samples.Result.IsInstrumented);
    }

    [Theory]
    [MemberData(nameof(InstrumentationMethodNames))]
    public void InstrumentedMethod_BehavesLikeOriginal_WhenNotRecording(string methodName)
    {
        var original = typeof(InstrumentationSamples).GetMethod(methodName)!;
        var instrumented = GetInstrumented(typeof(InstrumentationSamples), methodName);
        foreach (var input in Inputs)
        {
            Assert.Equal(InvokeAndCapture(original, input), InvokeAndCapture(instrumented, input));
        }
    }

    [Theory]
    [MemberData(nameof(InstrumentationMethodNames))]
    public void InstrumentedMethod_BehavesLikeOriginal_WhenRecording(string methodName)
    {
        var original = typeof(InstrumentationSamples).GetMethod(methodName)!;
        var instrumented = GetInstrumented(typeof(InstrumentationSamples), methodName);
        foreach (var input in Inputs)
        {
            var expected = InvokeAndCapture(original, input);
            Symbolic.BeginExecution();
            try
            {
                var node = Symbolic.CreateInputValue(0, 32, signed: true, stackWidth: 32);
                Symbolic.SetArguments([node], Symbolic.GetMethodKey(methodName, 1));
                Assert.Equal(expected, InvokeAndCapture(instrumented, input));
            }
            finally
            {
                Symbolic.EndExecution();
            }

            Assert.Equal(0, Header->Overflow);
        }
    }

    // The other samples lose the link with the input: boxing, pointers, iterator state
    // machines, or code running on another thread after an await
    public static TheoryData<string> TrackedMethodNames => new(
    [
        nameof(InstrumentationSamples.Branches), nameof(InstrumentationSamples.Loops), nameof(InstrumentationSamples.Switch), nameof(InstrumentationSamples.Exceptions),
        nameof(InstrumentationSamples.LoopWithTryFinally), nameof(InstrumentationSamples.Lambdas), nameof(InstrumentationSamples.Patterns), nameof(InstrumentationSamples.Using),
        nameof(InstrumentationSamples.Comparisons),
    ]);

    [Theory]
    [MemberData(nameof(TrackedMethodNames))]
    public void InstrumentedMethod_RecordsBranchesOnTheInput(string methodName)
    {
        var trace = Record(typeof(InstrumentationSamples), methodName, [new IntegerValue(FuzzInputReadKind.Int32, 3)], out _);
        Assert.NotEmpty(trace.Branches);
        Assert.All(trace.Branches, b => Assert.InRange(b.Node, 1, trace.Nodes.Length - 1));
    }

    [Fact]
    public void NotRecording_DoesNotWriteTheTrace()
    {
        SymbolicTraceHeader.Reset(Header);
        InvokeAndCapture(GetInstrumented(typeof(InstrumentationSamples), nameof(InstrumentationSamples.Branches)), 3);
        Assert.Equal(1, Header->NodeCount);
        Assert.Equal(0, Header->BranchCount);
    }

    [Fact]
    public void Trace_DescribesTheCondition()
    {
        var trace = Record(typeof(SymbolicSamples), nameof(SymbolicSamples.CoupledEquations), [new IntegerValue(FuzzInputReadKind.Int32, 5), new IntegerValue(FuzzInputReadKind.Int32, 7)], out var reads);
        var branch = Assert.Single(trace.Branches);
        Assert.Equal(SymbolicBranchKind.Condition, branch.Kind);

        var explorer = new ConcolicExplorer();
        var target = Assert.Single(explorer.GetTargets(trace, Encode(reads, 5, 7), reads));
        Assert.Equal(branch.Site, target.Site);
        Assert.Equal("(v0 + v1) == 0x2222221", target.Problem.Constraints[0].ToString());
        Assert.Equal(2, target.Problem.Variables.Count);
        Assert.Equal(new ConcolicVariable(0, -1), target.Variables[0]);
        Assert.Equal(new ConcolicVariable(1, -1), target.Variables[1]);
    }

    [Fact]
    public void Explorer_DoesNotTargetTheSameOutcomeTwice()
    {
        var explorer = new ConcolicExplorer();
        var values = new[] { new IntegerValue(FuzzInputReadKind.Int32, 5), new IntegerValue(FuzzInputReadKind.Int32, 7) };
        var trace = Record(typeof(SymbolicSamples), nameof(SymbolicSamples.CoupledEquations), values, out var reads);
        var input = Encode(reads, 5, 7);
        for (var i = 0; i < ConcolicExplorer.MaxAttempts; i++)
        {
            Assert.Single(explorer.GetTargets(trace, input, reads));
        }

        Assert.Empty(explorer.GetTargets(trace, input, reads));
    }

    [Fact]
    public void Explorer_TargetsTheOutcomesThatOnlyLookCovered_TheSecondTime()
    {
        // Two edges can share an entry of the coverage map: the outcome looks covered, but no trace takes it
        var explorer = new ConcolicExplorer { IsCovered = (_, _, _) => true };
        var trace = Record(typeof(SymbolicSamples), nameof(SymbolicSamples.CoupledEquations), [new IntegerValue(FuzzInputReadKind.Int32, 5), new IntegerValue(FuzzInputReadKind.Int32, 7)], out var reads);
        var input = Encode(reads, 5, 7);

        var skipped = new List<(int Site, int Outcome, int Occurrence)>();
        Assert.Empty(explorer.GetTargets(trace, input, reads, skipped));
        Assert.Equal(1, explorer.CoveredOutcomeCount);
        var outcome = Assert.Single(skipped);
        Assert.True(explorer.IsMissing(outcome));

        var target = Assert.Single(explorer.GetTargets(trace, input, reads));
        Assert.Equal((outcome.Site, outcome.Outcome), (target.Site, target.Outcome));

        // A trace that takes the outcome: it was covered
        var trace2 = Record(typeof(SymbolicSamples), nameof(SymbolicSamples.CoupledEquations), [new IntegerValue(FuzzInputReadKind.Int32, 0x2222221), new IntegerValue(FuzzInputReadKind.Int32, 0)], out var reads2);
        _ = explorer.GetTargets(trace2, Encode(reads2, 0x2222221, 0), reads2, skipped);
        Assert.False(explorer.IsMissing(outcome));
    }

    [Fact]
    public void Explorer_DoesNotTargetSeenOutcomes()
    {
        var explorer = new ConcolicExplorer();
        var trace1 = Record(typeof(SymbolicSamples), nameof(SymbolicSamples.Calls), [new IntegerValue(FuzzInputReadKind.Int32, 1)], out var reads1);
        var trace2 = Record(typeof(SymbolicSamples), nameof(SymbolicSamples.Calls), [new IntegerValue(FuzzInputReadKind.Int32, Solve3x7(0x12345))], out var reads2);
        var branch = Assert.Single(trace2.Branches);
        var target = Assert.Single(explorer.GetTargets(trace2, Encode(reads2, Solve3x7(0x12345)), reads2));
        Assert.NotEqual(branch.Outcome, target.Outcome);
        Assert.Empty(explorer.GetTargets(trace1, Encode(reads1, 1), reads1));
    }

    public static TheoryData<string, long[], int> IntegerSamples => new()
    {
        { nameof(SymbolicSamples.CoupledEquations), [5, 7], 2 },
        { nameof(SymbolicSamples.Calls), [1], 1 },
        { nameof(SymbolicSamples.Fields), [1], 1 },
        { nameof(SymbolicSamples.Statics), [1], 1 },
        { nameof(SymbolicSamples.Switch), [0], 4 },
        { nameof(SymbolicSamples.Arrays), [1], 1 },
        { nameof(SymbolicSamples.Narrowing), [0], 2 },
        { nameof(SymbolicSamples.Long), [0, 0], 2 },
        { nameof(SymbolicSamples.MathFunctions), [0, 0], 3 },
    };

    [Theory]
    [MemberData(nameof(IntegerSamples))]
    public void Explore_ReachesTheDeepestPath(string methodName, long[] seed, int expected)
    {
        var original = typeof(SymbolicSamples).GetMethod(methodName)!;
        var kinds = original.GetParameters().Select(p => p.ParameterType == typeof(long) ? FuzzInputReadKind.Int64 : FuzzInputReadKind.Int32).ToArray();
        var reached = Explore(seed.Select((v, i) => new IntegerValue(kinds[i], v)).ToArray(), values =>
        {
            var trace = Record(typeof(SymbolicSamples), methodName, values, out var reads);
            var result = (int)original.Invoke(null, ToArguments(original, values))!;
            return (trace, reads, result);
        });

        Assert.Contains(expected, reached);
    }

    [Fact]
    public void Explore_ByteArray() => Assert.Contains(2, ExploreArray(nameof(SymbolicSamples.Bytes), length: 4, solver: null));

    private HashSet<int> ExploreArray(string methodName, int length, IConstraintSolver? solver)
    {
        var original = typeof(SymbolicSamples).GetMethod(methodName)!;
        var instrumented = GetInstrumented(typeof(SymbolicSamples), methodName);
        var reached = ExploreBytes(new byte[length], data =>
        {
            var reads = new[] { new FuzzInputRead(0, data.Length, FuzzInputReadKind.RemainingBytes) };
            var array = data.ToArray();
            Symbolic.BeginExecution();
            try
            {
                Symbolic.RegisterInputBytes(array, 0);
                Symbolic.SetArguments([0], Symbolic.GetMethodKey(methodName, 1));
                instrumented.Invoke(null, [array]);
            }
            finally
            {
                Symbolic.EndExecution();
            }

            return (ConcolicTrace.Read(Header)!, reads, (int)original.Invoke(null, [data.ToArray()])!);
        }, solver);

        return reached;
    }

    [Fact]
    public void Explore_FuzzInputReads()
    {
        var original = typeof(SymbolicSamples).GetMethod(nameof(SymbolicSamples.Reads))!;
        var instrumented = GetInstrumented(typeof(SymbolicSamples), nameof(SymbolicSamples.Reads));
        var reached = ExploreBytes(new byte[6], data =>
        {
            var input = new FuzzInput(data.ToArray(), trackReads: true);
            Symbolic.BeginExecution(() => input.Reads.Length);
            try
            {
                Symbolic.SetArguments([0], Symbolic.GetMethodKey(nameof(SymbolicSamples.Reads), 1));
                instrumented.Invoke(null, [input]);
            }
            finally
            {
                Symbolic.EndExecution();
            }

            return (ConcolicTrace.Read(Header)!, input.Reads.ToArray(), (int)original.Invoke(null, [new FuzzInput(data.ToArray())])!);
        });

        Assert.Contains(2, reached);
    }

    [Theory]
    [InlineData(new byte[] { (byte)'a', (byte)'b', (byte)':', (byte)'c', (byte)'d' })]
    [InlineData(new byte[] { 0xFF, 0xFF, (byte)':', (byte)'c', (byte)'d', 0xC3, 0xA9 })] // Invalid UTF-8 bytes (one U+FFFD each), and "é" (2 bytes, not symbolic)
    [InlineData(new byte[] { 0xC3, 0xA9, (byte)'b', (byte)':', (byte)'c', (byte)'d' })] // key[0] is "é" (2 bytes): written back as one byte
    [InlineData(new byte[] { 0xC3, 0x83, (byte)'b', (byte)':', 0x1E, (byte)'d' })] // key[0] + value[0] == 'k' + 'v' already, with "Ã" (2 bytes) for key[0]
    public void Explore_StringCharacters(byte[] seed)
    {
        var original = typeof(SymbolicSamples).GetMethod(nameof(SymbolicSamples.Strings))!;
        var instrumented = GetInstrumented(typeof(SymbolicSamples), nameof(SymbolicSamples.Strings));
        var reached = ExploreBytes(seed, data =>
        {
            var input = new FuzzInput(data.ToArray(), trackReads: true);
            Symbolic.BeginExecution(() => input.Reads.Length);
            try
            {
                Symbolic.SetArguments([0], Symbolic.GetMethodKey(nameof(SymbolicSamples.Strings), 1));
                instrumented.Invoke(null, [input]);
            }
            finally
            {
                Symbolic.EndExecution();
            }

            return (ConcolicTrace.Read(Header)!, input.Reads.ToArray(), (int)original.Invoke(null, [new FuzzInput(data.ToArray())])!);
        });

        Assert.Contains(2, reached);
    }

    [Theory]
    [InlineData(nameof(SymbolicSamples.Span), new byte[] { 1, 2, 3 })]
    [InlineData(nameof(SymbolicSamples.DecodedText), new byte[] { (byte)'a', (byte)'b', (byte)'c', (byte)'1' })]
    public void Explore_Spans(string methodName, byte[] seed)
        => Assert.Contains(2, ExploreSpan(methodName, seed, solver: null));

    [Fact]
    public void Explore_IntegersReadFromASpan()
    {
        // The integers are equations on up to 8 bytes: the built-in solver can't split them, Z3 does
        Assert.SkipUnless(Z3Solver.IsAvailable(out _), "Z3 is not available");
        Assert.Contains(4, ExploreSpan(nameof(SymbolicSamples.BinaryIntegers), new byte[24], ConstraintSolvers.Create(SolverKind.Auto, out _)));
    }

    [Fact]
    public void Explore_CharactersWithConvertedCase()
    {
        Assert.SkipUnless(Z3Solver.IsAvailable(out _), "Z3 is not available");
        Assert.Contains(2, ExploreSpan(nameof(SymbolicSamples.CharCase), [1, 2], ConstraintSolvers.Create(SolverKind.Auto, out _)));
    }

    [Fact]
    public void Explore_IntegersReadFromAnArray()
    {
        Assert.SkipUnless(Z3Solver.IsAvailable(out _), "Z3 is not available");
        Assert.Contains(2, ExploreArray(nameof(SymbolicSamples.ByteArrayIntegers), length: 8, ConstraintSolvers.Create(SolverKind.Auto, out _)));
    }

    private HashSet<int> ExploreSpan(string methodName, byte[] seed, IConstraintSolver? solver)
    {
        // As the agent runs a ReadOnlySpan<byte> target: the input buffer is registered, the target reads a span of it
        var original = typeof(SymbolicSamples).GetMethod(methodName)!;
        var instrumented = GetInstrumented(typeof(SymbolicSamples), methodName);
        var invoke = instrumented.CreateDelegate<SpanTarget>();
        var invokeOriginal = original.CreateDelegate<SpanTarget>();
        var reached = ExploreBytes(seed, data =>
        {
            var buffer = new byte[data.Length + 8];
            data.CopyTo(buffer, 4);
            var input = new FuzzInput(buffer.AsMemory(4, data.Length), trackReads: true);
            Symbolic.BeginExecution(() => input.Reads.Length);
            try
            {
                Symbolic.RegisterInputMemory(buffer, 4, data.Length, offset =>
                {
                    var read = input.Reads[0];
                    return offset >= read.Offset && offset < read.Offset + read.Length ? offset - read.Offset : -1;
                });
                invoke(input.ReadRemainingBytesAsSpan());
            }
            finally
            {
                Symbolic.EndExecution();
            }

            return (ConcolicTrace.Read(Header)!, input.Reads.ToArray(), invokeOriginal(data));
        }, solver);

        return reached;
    }

    private delegate int SpanTarget(ReadOnlySpan<byte> data);

    [Fact]
    public void Explore_ParsedNumbers()
    {
        var reached = ExploreBytes("1000,2000"u8.ToArray(), RunParsedNumbers);
        Assert.Contains(1, reached);
        Assert.DoesNotContain(-2, reached);
    }

    [Fact]
    public void Explore_ParsedNumbers_OfAnotherLength()
    {
        // b has one digit in "5555,0": the solution (4321, 1234) is written with more digits
        var reached = ExploreBytes("5555,0"u8.ToArray(), RunParsedNumbers);
        Assert.Contains(1, reached);
        Assert.DoesNotContain(-2, reached);
    }

    [Fact]
    public void ApplyModel_WritesParsedNumbersAsText()
    {
        var (trace, reads, _) = RunParsedNumbers("5555,0"u8.ToArray());
        var explorer = new ConcolicExplorer();
        var target = explorer.GetTargets(trace, "5555,0"u8, reads).First(target => target.Variables.Count == 2);
        Assert.All(target.Variables.Values, variable => Assert.True(variable.DigitCount > 0));
        var a = target.Variables.Single(pair => pair.Value.ByteIndex == 0).Key;
        var b = target.Variables.Single(pair => pair.Value.ByteIndex == 5).Key;

        var candidate = ConcolicExplorer.ApplyModel("5555,0"u8, reads, target, new Dictionary<int, ulong> { [a] = 7, [b] = 123456 });
        Assert.Equal("7,123456", Encoding.UTF8.GetString(candidate!));
    }

    private (ConcolicTrace Trace, FuzzInputRead[] Reads, int Result) RunParsedNumbers(byte[] data)
    {
        var original = typeof(SymbolicSamples).GetMethod(nameof(SymbolicSamples.ParsedNumbers))!;
        var instrumented = GetInstrumented(typeof(SymbolicSamples), nameof(SymbolicSamples.ParsedNumbers));
        var input = new FuzzInput(data.ToArray(), trackReads: true);
        Symbolic.BeginExecution(() => input.Reads.Length);
        try
        {
            Symbolic.SetArguments([0], Symbolic.GetMethodKey(nameof(SymbolicSamples.ParsedNumbers), 1));
            instrumented.Invoke(null, [input]);
        }
        finally
        {
            Symbolic.EndExecution();
        }

        int result;
        try
        {
            result = (int)original.Invoke(null, [new FuzzInput(data.ToArray())])!;
        }
        catch (TargetInvocationException)
        {
            result = -2; // int.Parse failed: a solution that isn't a number
        }

        return (ConcolicTrace.Read(Header)!, input.Reads.ToArray(), result);
    }

    [Fact]
    public void Explore_InvalidByteOfAString()
    {
        // 0xF6 is read as U+FFFD: its value in the problem is the one of the character, not of the byte
        byte[] data = [0xF6];
        var (trace, reads) = Run(data);
        var target = Assert.Single(new ConcolicExplorer().GetTargets(trace, data, reads));
        Assert.Equal(0xFFFDUL, Assert.Single(target.Problem.Variables).CurrentValue);

        var solution = new BuiltInSolver(deterministic: true).Solve(target.Problem, TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var result = ConcolicExplorer.ApplyModel(data, reads, target, solution.Model!);
        Assert.Equal(1, Assert.Single(Run(result!).Trace.Branches).Outcome);

        (ConcolicTrace Trace, FuzzInputRead[] Reads) Run(byte[] data)
        {
            var input = new FuzzInput(data, trackReads: true);
            var text = input.ReadRemainingString();
            Symbolic.Attach(Header);
            Symbolic.BeginExecution();
            try
            {
                Symbolic.RegisterInputString(text, 0);
                Symbolic.Enter(0, 2, 0);
                var c = Symbolic.StringChar(text, 0, 0);
                Symbolic.CompareBranch32(c, 0x100, 0, (int)SymbolicInstruction.Blt, site: 1);
            }
            finally
            {
                Symbolic.EndExecution();
            }

            return (ConcolicTrace.Read(Header)!, input.Reads.ToArray());
        }
    }

    [Fact]
    public void StringReadLayout_MapsTheCharactersOfOneByte()
    {
        // "a", "é" (2 bytes), 0xFF (invalid: U+FFFD), "😀" (4 bytes: 2 chars), "b"
        byte[] data = [(byte)'a', 0xC3, 0xA9, 0xFF, 0xF0, 0x9F, 0x98, 0x80, (byte)'b'];
        var layout = StringReadLayout.Decode(data, new FuzzInputRead(0, data.Length, FuzzInputReadKind.RemainingString));
        Assert.Equal(new FuzzInput(data).ReadRemainingString(), layout.Text);
        Assert.Equal(new[] { 0, -1, 3, -1, -1, 8 }, layout.ByteIndexes);
    }

    [Fact]
    public void StringReadLayout_LosslessString()
    {
        // "a", 0xFF (invalid: one char), U+D800 as 3 bytes (1 char), "😀" (4 bytes: 2 chars), a truncated sequence (2 chars), "b"
        byte[] data = [(byte)'a', 0xFF, 0xED, 0xA0, 0x80, 0xF0, 0x9F, 0x98, 0x80, 0xE2, 0x82, (byte)'b'];
        var input = new FuzzInput(data, trackReads: true);
        var text = input.ReadRemainingString(LosslessUtf8Encoding.Instance);
        var read = Assert.Single(input.Reads.ToArray());
        Assert.Equal(FuzzInputReadKind.RemainingString, read.Kind);

        var layout = StringReadLayout.Decode(data, read);
        Assert.Equal("a\uDCFF\uD800😀\uDCE2\uDC82b".ToCharArray(), text.ToCharArray());
        Assert.Equal(text.ToCharArray(), layout.Text.ToCharArray());
        Assert.Equal(new[] { 0, 1, -1, -1, -1, 9, 10, 11 }, layout.ByteIndexes);
    }

    [Fact]
    public void StringReadLayout_UnescapesBackslashes()
    {
        // ReadString: "\\" is one backslash, "\" followed by another byte ends the string
        byte[] data = [0, (byte)'a', (byte)'\\', (byte)'\\', (byte)'b', (byte)'\\', (byte)'x', (byte)'c'];
        var input = new FuzzInput(data, trackReads: true);
        input.ReadByte();
        var text = input.ReadString();
        var layout = StringReadLayout.Decode(data, input.Reads[1]);
        Assert.Equal("a\\b", text);
        Assert.Equal(text, layout.Text);
        Assert.Equal(new[] { 0, -1, 3 }, layout.ByteIndexes);
    }


    [Fact]
    public void StringReadLayout_ByteRanges()
    {
        // ReadString: "a", "\\" (escaped: 2 bytes), "é" (2 bytes), "😀" (4 bytes: 2 chars), then the terminator
        byte[] data = [(byte)'a', (byte)'\\', (byte)'\\', 0xC3, 0xA9, 0xF0, 0x9F, 0x98, 0x80, (byte)'\\', 0];
        var layout = StringReadLayout.Decode(data, new FuzzInputRead(0, data.Length, FuzzInputReadKind.String));
        Assert.Equal("a\\\u00E9\U0001F600", layout.Text);
        Assert.Equal(new (int, int)[] { (0, 1), (1, 2), (3, 2), (5, 4), (-1, 0) }, layout.ByteRanges);
    }
    [Fact]
    public void ApplyModel_WritesIntegerAndBytes()
    {
        var reads = new[]
        {
            new FuzzInputRead(0, 4, FuzzInputReadKind.Int32),
            new FuzzInputRead(4, 3, FuzzInputReadKind.Bytes),
        };

        var problem = new SolverProblem();
        problem.Variables.Add(new SolverVariable(0, 32));
        problem.Variables.Add(new SolverVariable(1, 8));
        var target = CreateTarget(problem, new Dictionary<int, ConcolicVariable> { [0] = new(0, -1), [1] = new(1, 2) });
        var result = ConcolicExplorer.ApplyModel(new byte[7], reads, target, new Dictionary<int, ulong> { [0] = 0xFFFFFFFE, [1] = 0x42 });
        Assert.Equal(new byte[] { 0xFE, 0xFF, 0xFF, 0xFF, 0, 0, 0x42 }, result);
    }

    [Fact]
    public void ApplyModel_ExtendsAShortInput()
    {
        var reads = new[] { new FuzzInputRead(0, 1, FuzzInputReadKind.Int32) };
        var problem = new SolverProblem();
        problem.Variables.Add(new SolverVariable(0, 32));
        var target = CreateTarget(problem, new Dictionary<int, ConcolicVariable> { [0] = new(0, -1) });
        var result = ConcolicExplorer.ApplyModel([1], reads, target, new Dictionary<int, ulong> { [0] = 0x01020304 });
        Assert.Equal(new byte[] { 4, 3, 2, 1 }, result);
    }

    [Theory]
    [InlineData('p', new byte[] { (byte)'a', (byte)'p', (byte)'b' })]
    [InlineData('\u00FC', new byte[] { (byte)'a', 0xC3, 0xBC, (byte)'b' })]
    [InlineData('\u20AC', new byte[] { (byte)'a', 0xE2, 0x82, 0xAC, (byte)'b' })]
    [InlineData('\uD800', null)] // UTF-8 decodes no bytes to an unpaired surrogate
    public void ApplyModel_MultiByteCharacter_IsWrittenWithTheBytesItNeeds(char value, byte[]? expected)
    {
        // "aéb": é is the bytes 1 and 2
        var reads = new[] { new FuzzInputRead(0, 4, FuzzInputReadKind.RemainingString) };
        var problem = new SolverProblem();
        problem.Variables.Add(new SolverVariable(0, 16));
        var target = CreateTarget(problem, new Dictionary<int, ConcolicVariable> { [0] = new(0, 1, ByteCount: 2) });
        var result = ConcolicExplorer.ApplyModel([(byte)'a', 0xC3, 0xA9, (byte)'b'], reads, target, new Dictionary<int, ulong> { [0] = value });
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData(FuzzInputReadKind.String)]
    [InlineData(FuzzInputReadKind.RemainingString)]
    public void ApplyModel_Backslash_IsACharacterOfTheString(FuzzInputReadKind kind)
    {
        var reads = new[] { new FuzzInputRead(0, 3, kind) };
        var problem = new SolverProblem();
        problem.Variables.Add(new SolverVariable(0, 7));
        var target = CreateTarget(problem, new Dictionary<int, ConcolicVariable> { [0] = new(0, 1) });
        var result = ConcolicExplorer.ApplyModel("abc"u8, reads, target, new Dictionary<int, ulong> { [0] = '\\' });
        var input = new FuzzInput(result!);
        Assert.Equal("a\\c", kind == FuzzInputReadKind.String ? input.ReadString() : input.ReadRemainingString());
    }

    [Fact]
    public void ApplyModel_MultiByteCharacter_LosslessSurrogate()
    {
        var reads = new[] { new FuzzInputRead(0, 2, FuzzInputReadKind.RemainingString, Minimum: 1) };
        var problem = new SolverProblem();
        problem.Variables.Add(new SolverVariable(0, 16));
        var target = CreateTarget(problem, new Dictionary<int, ConcolicVariable> { [0] = new(0, 0, ByteCount: 2) });
        var result = ConcolicExplorer.ApplyModel([0xC3, 0xA9], reads, target, new Dictionary<int, ulong> { [0] = 0xD800 });
        Assert.Equal(new byte[] { 0xED, 0xA0, 0x80 }, result);
    }

    [Fact]
    public void ApplyModel_MultiByteCharacter_BeforeAnIntegerField_KeepsItsLength()
    {
        // "é" then the terminator, then an int: the int is re-encoded at its offset, the string can't get shorter or longer
        var reads = new[] { new FuzzInputRead(0, 4, FuzzInputReadKind.String), new FuzzInputRead(4, 4, FuzzInputReadKind.Int32) };
        byte[] input = [0xC3, 0xA9, (byte)'\\', 0, 1, 0, 0, 0];
        var problem = new SolverProblem();
        problem.Variables.Add(new SolverVariable(0, 16));
        problem.Variables.Add(new SolverVariable(1, 32));
        var target = CreateTarget(problem, new Dictionary<int, ConcolicVariable> { [0] = new(0, 0, ByteCount: 2), [1] = new(1, -1) });
        Assert.Null(ConcolicExplorer.ApplyModel(input, reads, target, new Dictionary<int, ulong> { [0] = 'p', [1] = 42 }));

        var result = ConcolicExplorer.ApplyModel(input, reads, target, new Dictionary<int, ulong> { [0] = '\u00FC', [1] = 42 })!;
        var fuzzInput = new FuzzInput(result);
        Assert.Equal("\u00FC", fuzzInput.ReadString());
        Assert.Equal(42, fuzzInput.ReadInt32());
    }

    private static ConcolicTarget CreateTarget(SolverProblem problem, Dictionary<int, ConcolicVariable> variables)
    {
        var constructor = typeof(ConcolicTarget).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Single();
        return (ConcolicTarget)constructor.Invoke([0, 1, problem, variables]);
    }

    private static int Solve3x7(int target)
    {
        // 3x + 7 == target (mod 2^32)
        var inverse = (uint)BitVector.Inverse(3, 32);
        return unchecked((int)((uint)(target - 7) * inverse));
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct IntegerValue(FuzzInputReadKind Kind, long Value);

    /// <summary>Generational search from a seed: traces each input, solves the targets, runs the new inputs. Returns the results reached.</summary>
    private static HashSet<int> Explore(IntegerValue[] seed, Func<IntegerValue[], (ConcolicTrace Trace, FuzzInputRead[] Reads, int Result)> run)
    {
        var reads = GetReads(seed);
        return ExploreBytes(Encode(reads, seed.Select(v => v.Value).ToArray()), data =>
        {
            var values = seed.Select((v, i) => v with { Value = InputFields.ReadValue(data, reads[i]) }).ToArray();
            return run(values);
        });
    }

    private static HashSet<int> ExploreBytes(byte[] seed, Func<byte[], (ConcolicTrace Trace, FuzzInputRead[] Reads, int Result)> run, IConstraintSolver? solver = null)
    {
        var explorer = new ConcolicExplorer();
        solver ??= new BuiltInSolver();
        var reached = new HashSet<int>();
        var queue = new Queue<byte[]>();
        queue.Enqueue(seed);
        for (var iteration = 0; iteration < 32 && queue.TryDequeue(out var data); iteration++)
        {
            var (trace, reads, result) = run(data);
            reached.Add(result);
            foreach (var target in explorer.GetTargets(trace, data, reads))
            {
                var solution = solver.Solve(target.Problem, TimeSpan.FromSeconds(5));
                if (solution is { Status: SolverStatus.Satisfiable, Model: { } model })
                {
                    var candidate = ConcolicExplorer.ApplyModel(data, reads, target, model);
                    if (candidate is not null)
                    {
                        queue.Enqueue(candidate);
                    }
                }
            }
        }

        return reached;
    }

    private ConcolicTrace Record(Type type, string methodName, IntegerValue[] values, out FuzzInputRead[] reads)
    {
        var instrumented = GetInstrumented(type, methodName);
        reads = GetReads(values);
        Symbolic.BeginExecution();
        try
        {
            var nodes = new int[values.Length];
            for (var i = 0; i < values.Length; i++)
            {
                var width = values[i].Kind == FuzzInputReadKind.Int64 ? 64 : 32;
                nodes[i] = Symbolic.CreateInputValue(i, width, signed: true, stackWidth: width);
            }

            Symbolic.SetArguments(nodes, Symbolic.GetMethodKey(methodName, values.Length));
            instrumented.Invoke(null, ToArguments(instrumented, values));
        }
        catch (TargetInvocationException)
        {
        }
        finally
        {
            Symbolic.EndExecution();
        }

        Assert.Equal(0, Header->Overflow);
        return ConcolicTrace.Read(Header)!;
    }

    private static object?[] ToArguments(MethodInfo method, IntegerValue[] values)
    {
        var parameters = method.GetParameters();
        return [.. values.Select((v, i) => parameters[i].ParameterType == typeof(long) ? (object)v.Value : (object)unchecked((int)v.Value))];
    }

    private static FuzzInputRead[] GetReads(IntegerValue[] values)
    {
        var offset = 0;
        var result = new FuzzInputRead[values.Length];
        for (var i = 0; i < values.Length; i++)
        {
            var size = values[i].Kind == FuzzInputReadKind.Int64 ? 8 : 4;
            result[i] = new FuzzInputRead(offset, size, values[i].Kind);
            offset += size;
        }

        return result;
    }

    private static byte[] Encode(FuzzInputRead[] reads, params long[] values)
    {
        var result = new byte[reads.Sum(r => r.Length)];
        for (var i = 0; i < reads.Length; i++)
        {
            if (reads[i].Length == 8)
            {
                BinaryPrimitives.WriteInt64LittleEndian(result.AsSpan(reads[i].Offset), values[i]);
            }
            else
            {
                BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(reads[i].Offset), unchecked((int)values[i]));
            }
        }

        return result;
    }

    private MethodInfo GetInstrumented(Type type, string methodName) => _samples.Assembly.GetType(type.FullName!)!.GetMethod(methodName)!;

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
}
