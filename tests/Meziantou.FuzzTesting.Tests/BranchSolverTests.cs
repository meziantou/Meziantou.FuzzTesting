using System.Buffers.Binary;
using Meziantou.FuzzTesting.Engine.Fuzzing;
using Meziantou.FuzzTesting.Runtime;
using Meziantou.FuzzTesting.Solver;

namespace Meziantou.FuzzTesting.Tests;

public sealed class InputFieldsTests
{
    [Fact]
    public void GetIntegerFields_ReadsValues()
    {
        var data = new byte[] { 0xFF, 0x34, 0x12, 0xFE, 0xFF, 0xFF, 0xFF, 5 };
        var input = new FuzzInput(data, trackReads: true);
        input.ReadByte();
        input.ReadUInt16();
        input.ReadInt32();
        input.ReadInt32InRange(10, 20);
        input.ReadInt64(); // Past the end
        input.ReadDouble();

        var fields = InputFields.GetIntegerFields(data, input.Reads.ToArray());
        Assert.Equal(5, fields.Count);
        Assert.Equal((0, 8, false, 255L), (fields[0].Index, fields[0].Width, fields[0].Signed, fields[0].Value));
        Assert.Equal((1, 16, false, 0x1234L), (fields[1].Index, fields[1].Width, fields[1].Signed, fields[1].Value));
        Assert.Equal((2, 32, true, -2L), (fields[2].Index, fields[2].Width, fields[2].Signed, fields[2].Value));
        Assert.Equal(10 + (5 % 11), fields[3].Value);
        Assert.True(fields[3].IsRange);
        Assert.Equal(0, fields[4].Value);
    }

    [Fact]
    public void Apply_ReplacesValues_InPlace()
    {
        var data = new byte[] { 1, 0, 0, 0, 2, 0, 0, 0, 9 };
        var input = new FuzzInput(data, trackReads: true);
        input.ReadInt32();
        input.ReadInt32();
        var result = InputFields.Apply(data, input.Reads.ToArray(), new Dictionary<int, long> { [1] = -2 });
        Assert.Equal(new byte[] { 1, 0, 0, 0, 0xFE, 0xFF, 0xFF, 0xFF, 9 }, result);
    }

    [Fact]
    public void Apply_PastTheEnd_KeepsTheReadsBefore()
    {
        // Both values are read past the end of the empty input: writing y must not change x
        var input = new FuzzInput(Array.Empty<byte>(), trackReads: true);
        input.ReadInt32();
        input.ReadInt64();
        var reads = input.Reads.ToArray();

        var result = InputFields.Apply([], reads, new Dictionary<int, long> { [1] = 42 })!;
        var check = new FuzzInput(result);
        Assert.Equal(0, check.ReadInt32());
        Assert.Equal(42, check.ReadInt64());

        result = InputFields.Apply([], reads, new Dictionary<int, long> { [0] = 7, [1] = -1 })!;
        check = new FuzzInput(result);
        Assert.Equal(7, check.ReadInt32());
        Assert.Equal(-1, check.ReadInt64());
    }

    [Fact]
    public void Apply_PartialRead_IsCompleted()
    {
        // x reads 2 bytes of 4
        var data = new byte[] { 0x34, 0x12 };
        var input = new FuzzInput(data, trackReads: true);
        input.ReadInt32();
        input.ReadInt32();
        var result = InputFields.Apply(data, input.Reads.ToArray(), new Dictionary<int, long> { [1] = 5 })!;
        var check = new FuzzInput(result);
        Assert.Equal(0x1234, check.ReadInt32());
        Assert.Equal(5, check.ReadInt32());
    }

    [Fact]
    public void GetSolverReads_SplitsBytesAndStrings()
    {
        // int, enum, "a\\b" (escaped backslash) + terminator, then "x" é "y" as the remaining string
        var data = new byte[] { 1, 0, 0, 0, 2, (byte)'a', (byte)'\\', (byte)'\\', (byte)'b', (byte)'\\', (byte)'#', (byte)'x', 0xC3, 0xA9, (byte)'y' };
        var input = new FuzzInput(data, trackReads: true);
        input.ReadInt32();
        input.ReadEnum<DayOfWeek>();
        Assert.Equal("a\\b", input.ReadString());
        input.ReadRemainingString();

        var reads = InputFields.GetSolverReads(data, input.Reads.ToArray());
        Assert.Equal(FuzzInputReadKind.Int32, reads[0].Kind);
        Assert.Equal(new FuzzInputRead(4, 1, FuzzInputReadKind.IntegerInRange, 0, 6), reads[1]);

        // The bytes of the strings, except the escapes and the non-ASCII bytes, as ASCII ranges
        Assert.Equal(new[] { 5, 8, 11, 14 }, reads.Skip(2).Select(r => r.Offset));
        Assert.All(reads.Skip(2), r => Assert.Equal(new FuzzInputRead(r.Offset, 1, FuzzInputReadKind.IntegerInRange, 0, 127), r));

        var fields = InputFields.GetIntegerFields(data, reads);
        Assert.Equal(new long[] { 1, 2, 'a', 'b', 'x', 'y' }, fields.Select(f => f.Value));

        var result = InputFields.Apply(data, reads, new Dictionary<int, long> { [1] = 5, [3] = 'c', [5] = 'z' })!;
        var check = new FuzzInput(result);
        Assert.Equal(1, check.ReadInt32());
        Assert.Equal(DayOfWeek.Friday, check.ReadEnum<DayOfWeek>());
        Assert.Equal("a\\c", check.ReadString());
        Assert.Equal("xéz", check.ReadRemainingString());
    }

    [Fact]
    public void GetSolverReads_SplitsBytesOfSpan()
    {
        var data = new byte[] { 0x10, 0xFF, 0x20 };
        var input = new FuzzInput(data, trackReads: true);
        input.ReadRemainingBytes();

        var reads = InputFields.GetSolverReads(data, input.Reads.ToArray());
        Assert.Equal(new FuzzInputRead[] { new(0, 1, FuzzInputReadKind.Byte), new(1, 1, FuzzInputReadKind.Byte), new(2, 1, FuzzInputReadKind.Byte) }, reads);
        Assert.Equal(new byte[] { 0x10, 0x42, 0x20 }, InputFields.Apply(data, reads, new Dictionary<int, long> { [1] = 0x42 }));
    }

    [Fact]
    public void Apply_Range_EncodesOffsetFromMinimum()
    {
        var data = new byte[] { 0 };
        var input = new FuzzInput(data, trackReads: true);
        input.ReadInt32InRange(100, 200);
        var reads = input.Reads.ToArray();
        var result = InputFields.Apply(data, reads, new Dictionary<int, long> { [0] = 150 })!;
        Assert.Equal(150, new FuzzInput(result).ReadInt32InRange(100, 200));
        Assert.Null(InputFields.Apply(data, reads, new Dictionary<int, long> { [0] = 250 }));
    }
}

public sealed unsafe class BranchSolverTests
{
    private const int SiteEquation = 1;
    private const int SiteOrder = 2;
    private const int SiteLowerBound = 3;

    private static CmpLogEntry Entry(int site, long operand1, long operand2, CmpKind kind, bool result, int size = 4)
    {
        var entry = new CmpLogEntry { Site = site, Kind = kind, IntegerSize = (byte)size, Result = result ? (byte)1 : (byte)0, Length1 = (byte)size, Length2 = (byte)size };
        *(long*)entry.Operand1 = operand1;
        *(long*)entry.Operand2 = operand2;
        return entry;
    }

    /// <summary>
    /// Simulates an instrumented target: <c>if (x > 100) if (x * 3 + 7 == 0x12345678) if (y &lt; x - 5) throw</c>.
    /// </summary>
    private static List<CmpLogEntry> RunTarget(byte[] data, out FuzzInputRead[] reads)
    {
        var input = new FuzzInput(data, trackReads: true);
        var x = input.ReadInt32();
        var y = input.ReadInt32();
        reads = input.Reads.ToArray();

        var comparisons = new List<CmpLogEntry>();
        comparisons.Add(Entry(SiteLowerBound, x, 100, CmpKind.GreaterThan, x > 100));
        if (x > 100)
        {
            var value = unchecked((x * 3) + 7);
            comparisons.Add(Entry(SiteEquation, value, 0x12345678, CmpKind.Equal, value == 0x12345678));
            if (value == 0x12345678)
            {
                comparisons.Add(Entry(SiteOrder, y, unchecked(x - 5), CmpKind.LessThan, y < unchecked(x - 5)));
            }
        }

        return comparisons;
    }

    private static List<CmpLogEntry> RunTarget(byte[] data) => RunTarget(data, out _);

    private static byte[] Int32s(params int[] values)
    {
        var result = new byte[values.Length * 4];
        for (var i = 0; i < values.Length; i++)
            BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(i * 4), values[i]);

        return result;
    }

    private static byte[]? SolveSite(byte[] input, int site, bool includePath = true)
    {
        var baseline = RunTarget(input, out var reads);
        var models = BranchSolver.Infer(input, reads, baseline, RunTarget, new Random(1));
        var target = models.Find(m => m.Key.Site == site)!;
        var problem = BranchSolver.BuildProblem(target, models, includePath);
        Assert.NotNull(problem);
        var result = new BuiltInSolver().Solve(problem, TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(SolverStatus.Satisfiable, result.Status);
        return BranchSolver.ApplyModel(input, reads, result.Model!);
    }

    [Fact]
    public void Infer_FindsAffineOperands()
    {
        var input = Int32s(200, 0);
        var baseline = RunTarget(input, out var reads);
        var models = BranchSolver.Infer(input, reads, baseline, RunTarget, new Random(1));

        var equation = Assert.Single(models, m => m.Key.Site == SiteEquation);
        var linear = Assert.IsType<OperandModel.Linear>(equation.Operand1);
        Assert.Equal((0, 3UL, 7UL), (linear.Field.Index, linear.Coefficient, linear.Offset));
        Assert.Equal(new OperandModel.Constant(0x12345678), equation.Operand2);
        Assert.True(equation.IsSolvable);

        var bound = Assert.Single(models, m => m.Key.Site == SiteLowerBound);
        Assert.Equal(1UL, Assert.IsType<OperandModel.Linear>(bound.Operand1).Coefficient);
    }

    [Fact]
    public void Infer_NonAffineOperand_IsOpaque()
    {
        static List<CmpLogEntry> Square(byte[] data)
        {
            var x = new FuzzInput(data).ReadInt32();
            return [Entry(SiteEquation, unchecked(x * x), 49, CmpKind.Equal, x * x == 49)];
        }

        var input = Int32s(3);
        var reads = new[] { new FuzzInputRead(0, 4, FuzzInputReadKind.Int32) };
        var models = BranchSolver.Infer(input, reads, Square(input), Square, new Random(1));
        var model = Assert.Single(models);
        Assert.IsType<OperandModel.Opaque>(model.Operand1);
        Assert.False(model.IsSolvable);
        Assert.Null(BranchSolver.BuildProblem(model, models, includePath: true));
    }

    [Fact]
    public void Solve_FlipsTheEquation()
    {
        var solved = SolveSite(Int32s(200, 0), SiteEquation)!;
        var comparisons = RunTarget(solved);
        Assert.Contains(comparisons, c => c.Site == SiteEquation && c.Result == 1);
    }

    [Fact]
    public void Solve_KeepsThePath()
    {
        // With the path, x must stay > 100 (the comparison before, on the same field)
        var input = Int32s(200, 0);
        var baseline = RunTarget(input, out var reads);
        var models = BranchSolver.Infer(input, reads, baseline, RunTarget, new Random(1));
        var target = models.Find(m => m.Key.Site == SiteEquation)!;

        var withPath = BranchSolver.BuildProblem(target, models, includePath: true)!;
        Assert.Equal(2, withPath.Constraints.Count);
        Assert.Equal(ComparisonOperator.Equal, withPath.Constraints[0].Operator);
        Assert.Equal(ComparisonOperator.GreaterThan, withPath.Constraints[1].Operator);

        var withoutPath = BranchSolver.BuildProblem(target, models, includePath: false)!;
        Assert.Single(withoutPath.Constraints);
    }

    [Fact]
    public void Solve_SecondBranch_KeepsTheFirst()
    {
        // First solve the equation, then y < x - 5 without breaking the equation
        var step1 = SolveSite(Int32s(200, 0x7FFFFFFF), SiteEquation)!;
        var comparisons = RunTarget(step1);
        Assert.Contains(comparisons, c => c.Site == SiteOrder && c.Result == 0);

        var step2 = SolveSite(step1, SiteOrder)!;
        comparisons = RunTarget(step2);
        Assert.Contains(comparisons, c => c.Site == SiteEquation && c.Result == 1);
        Assert.Contains(comparisons, c => c.Site == SiteOrder && c.Result == 1);
    }

    private const int DigitPosition = 20;

    /// <summary>Simulates a text parser: <c>if (text[20] - '0' == 7)</c>.</summary>
    private static List<CmpLogEntry> RunDigitTarget(byte[] data)
    {
        var digit = data[DigitPosition] - '0';
        return [Entry(SiteEquation, digit, 7, CmpKind.Equal, digit == 7)];
    }

    [Fact]
    public void SelectFields_PrefersTheOperands()
    {
        // The compared byte is far in the input: the other bytes would fill the fields before it
        var data = new byte[100];
        data.AsSpan().Fill((byte)'5');
        data[0] = 80;
        data[80] = (byte)'x';
        var reads = InputFields.GetSolverReads(data, [new FuzzInputRead(0, data.Length, FuzzInputReadKind.RemainingBytes)]);
        var baseline = new List<CmpLogEntry> { Entry(SiteEquation, 'x', 'y', CmpKind.Equal, result: false) };

        // Only the compared byte: the other bytes are too many to try
        var fields = BranchSolver.SelectFields(data, reads, baseline, SiteEquation);
        Assert.Equal(80, Assert.Single(fields).Read.Offset);

        // A short input: all its bytes, the operand first
        var shortData = data.AsSpan(0, 20).ToArray();
        shortData[10] = (byte)'x';
        reads = InputFields.GetSolverReads(shortData, [new FuzzInputRead(0, shortData.Length, FuzzInputReadKind.RemainingBytes)]);
        fields = BranchSolver.SelectFields(shortData, reads, baseline, SiteEquation);
        Assert.Equal(20, fields.Count);
        Assert.Equal(10, fields[0].Read.Offset);
        Assert.Equal(0, fields[1].Read.Offset);
    }

    [Fact]
    public void Solve_ByteOfSpan()
    {
        // The operand (digit) is not a byte of the input: in a short input, all the bytes are tried
        var data = new byte[BranchSolver.MaxFields];
        data.AsSpan().Fill((byte)' ');
        data[DigitPosition] = (byte)'3';
        var reads = InputFields.GetSolverReads(data, [new FuzzInputRead(0, data.Length, FuzzInputReadKind.RemainingBytes)]);
        var baseline = RunDigitTarget(data);
        var fields = BranchSolver.SelectFields(data, reads, baseline, SiteEquation);
        var models = BranchSolver.Infer(data, reads, fields, baseline, RunDigitTarget, new Random(1));

        var target = Assert.Single(models);
        var linear = Assert.IsType<OperandModel.Linear>(target.Operand1);
        Assert.Equal((DigitPosition, 1UL), (linear.Field.Read.Offset, linear.Coefficient));

        var problem = BranchSolver.BuildProblem(target, models, includePath: true)!;
        var result = new BuiltInSolver().Solve(problem, TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(SolverStatus.Satisfiable, result.Status);
        var solved = BranchSolver.ApplyModel(data, reads, result.Model!)!;
        Assert.Equal((byte)'7', solved[DigitPosition]);
        Assert.Equal(1, RunDigitTarget(solved)[0].Result);
    }

    [Fact]
    public void Observe_DetectsStuckSites()
    {
        var solver = new BranchSolver();
        var entry = new CorpusEntry(Int32s(200, 0), [1]) { ReadLog = [new FuzzInputRead(0, 4, FuzzInputReadKind.Int32)] };
        for (var i = 0; i < BranchSolver.MinObservations - 1; i++)
        {
            solver.Observe(RunTarget(entry.Data), entry);
        }

        Assert.Null(solver.GetStuckSite(0));
        solver.Observe(RunTarget(entry.Data), entry);

        // The lower bound was always true, the equation always false
        var site = solver.GetStuckSite(0);
        Assert.NotNull(site);
        Assert.Same(entry, site.Entry);
        Assert.Equal(SiteLowerBound, site.Site);

        // Once both outcomes are seen, the site is not stuck anymore
        solver.Observe(RunTarget(Int32s(0, 0)), entry: null);
        Assert.Equal(SiteEquation, solver.GetStuckSite(0)!.Site);
    }

    [Fact]
    public void Observe_KeepsTheSmallestEntryWithReadLog()
    {
        var solver = new BranchSolver();
        var large = new CorpusEntry(Int32s(200, 0, 0), [1]) { ReadLog = [new FuzzInputRead(0, 4, FuzzInputReadKind.Int32)] };
        var small = new CorpusEntry(Int32s(200, 0), [2]) { ReadLog = [new FuzzInputRead(0, 4, FuzzInputReadKind.Int32)] };
        var noReads = new CorpusEntry(Int32s(200), [3]);
        solver.Observe(RunTarget(large.Data), large);
        solver.Observe(RunTarget(small.Data), small);
        solver.Observe(RunTarget(noReads.Data), noReads);
        Assert.All(solver.Sites, s => Assert.Same(small, s.Entry));
    }

    [Fact]
    public void Backoff_DelaysAndLimitsAttempts()
    {
        var solver = new BranchSolver();
        var entry = new CorpusEntry(Int32s(200, 0), [1]) { ReadLog = [new FuzzInputRead(0, 4, FuzzInputReadKind.Int32)] };
        for (var i = 0; i < BranchSolver.MinObservations; i++)
        {
            solver.Observe([Entry(SiteEquation, 1, 2, CmpKind.Equal, result: false)], entry);
        }

        var site = solver.GetStuckSite(0)!;
        BranchSolver.Backoff(site, 1000);
        Assert.Null(solver.GetStuckSite(1000));
        Assert.Same(site, solver.GetStuckSite(site.NextAttempt));

        for (var i = 1; i < BranchSolver.MaxAttempts; i++)
        {
            BranchSolver.Backoff(site, 1000);
        }

        Assert.Null(solver.GetStuckSite(long.MaxValue));
    }

    [Fact]
    public void Observe_IgnoresSwitchAndMemoryComparisons()
    {
        var solver = new BranchSolver();
        var entry = new CorpusEntry([1], [1]) { ReadLog = [new FuzzInputRead(0, 1, FuzzInputReadKind.Byte)] };
        var memory = new CmpLogEntry { Site = 5, Kind = CmpKind.MemoryEquals };
        for (var i = 0; i < BranchSolver.MinObservations; i++)
        {
            solver.Observe([Entry(4, 1, 3, CmpKind.Switch, result: true), memory], entry);
        }

        Assert.Empty(solver.Sites);
    }
}
