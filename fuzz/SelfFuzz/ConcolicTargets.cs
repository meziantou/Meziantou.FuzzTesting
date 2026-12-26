using System.Diagnostics;
using System.Runtime.InteropServices;
using Meziantou.FuzzTesting;
using Meziantou.FuzzTesting.Engine.Fuzzing;
using Meziantou.FuzzTesting.Runtime;
using Meziantou.FuzzTesting.Solver;

namespace SelfFuzz;

public static unsafe class ConcolicTargets
{
    private const int NodeCapacity = 4096;
    private const int BranchCapacity = 256;

    // The variables and the array. The rest of the input is the strings
    private const int MinDataLength = (ConcolicProgram.VariableCount * sizeof(long)) + ConcolicProgram.ByteCount;

    private static readonly TimeSpan SolverTimeout = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan SolverBudget = TimeSpan.FromMilliseconds(200); // For all the branches of a program

    private static readonly SymbolicTraceHeader* Trace = CreateTrace();

    /// <summary>
    /// The conditions of the trace of a program are true for its input, and the input made from a solution takes the other
    /// outcome of the branch. The hooks are called as the instrumented code of the program does.
    /// </summary>
    [FuzzTarget(MaxLength = 512)]
    [FuzzSeedSource(nameof(RandomInputs.Large), MemberType = typeof(RandomInputs))]
    [FuzzSeedSource(nameof(Texts))]
    public static void Explore(FuzzInput input)
    {
        var program = ConcolicProgram.Read(input);
        var data = input.ReadRemainingBytes();
        if (data.Length < MinDataLength)
        {
            Array.Resize(ref data, MinDataLength);
        }

        var skipped = Run(program, data, out var trace, out var reads);
        if (trace.Overflow)
            return;

        var solverTime = new Stopwatch();
        foreach (var target in new ConcolicExplorer().GetTargets(trace, data, reads))
        {
            AssertConstraints(target, program);

            // Not deterministic: that search has no time limit, and is slow for the 8 variables of a long read from bytes.
            // Without a solution in time there is nothing to check.
            var remaining = SolverBudget - solverTime.Elapsed;
            if (remaining <= TimeSpan.Zero)
                continue;

            solverTime.Start();
            var solution = new BuiltInSolver(deterministic: false).Solve(target.Problem, remaining < SolverTimeout ? remaining : SolverTimeout);
            solverTime.Stop();
            if (solution.Status != SolverStatus.Satisfiable)
                continue;

            var newData = ConcolicExplorer.ApplyModel(data, reads, target, solution.Model!);
            if (newData is null)
            {
                // Half of a surrogate pair, or a text of another length before an integer, can't be written
                if (target.Variables.Values.Any(variable => reads[variable.ReadIndex].Kind is FuzzInputReadKind.String or FuzzInputReadKind.RemainingString))
                    continue;

                throw new InvalidOperationException($"The solution can't be written: {Format(target, solution.Model!)}");
            }

            // The new input can overflow, or have no number to parse, before the branch: these are not in the path
            var newSkipped = Run(program, newData, out var newTrace, out _);
            if (((skipped ^ newSkipped) & ConcolicProgram.GetInstructionsTo(target.Site)) == 0 && !Array.Exists(newTrace.Branches, branch => branch.Site == target.Site && branch.Outcome == target.Outcome))
                throw new InvalidOperationException($"The branch {target.Site} doesn't take the outcome {target.Outcome}: {Format(target, solution.Model!)}\n{program}");
        }
    }

    /// <summary>The conditions are the ones of the current input.</summary>
    internal static void AssertConstraints(ConcolicTarget target, object program)
    {
        // The first constraint is the branch to negate, the others are the path to it
        var values = target.Problem.Variables.ToDictionary(variable => variable.Id, variable => variable.CurrentValue);
        for (var i = 0; i < target.Problem.Constraints.Count; i++)
        {
            if (IsSatisfied(target.Problem.Constraints[i], values) != (i > 0))
                throw new InvalidOperationException($"The constraint {i} is wrong for the current input: {Format(target, values)}\n{program}");
        }
    }

    /// <summary>Starts to record in the trace under test.</summary>
    internal static void BeginExecution(Func<int>? readCount = null)
    {
        Symbolic.Attach(Trace);
        Symbolic.BeginExecution(readCount);
    }

    internal static ConcolicTrace ReadTrace() => ConcolicTrace.Read(Trace)!;

    /// <summary>Programs that use the memory, with a text and a list of numbers, and random ones.</summary>
    public static IEnumerable<byte[]> Texts()
    {
        var random = new Random(42);
        foreach (var program in ConcolicProgram.GetMemoryPrograms())
        {
            var data = new byte[MinDataLength];
            random.NextBytes(data);

            // The variable to store, after two int: negative as a sbyte and as a short
            data[8] |= 0x80;
            data[9] |= 0x80;
            yield return [.. program, .. data, .. GetText((program[4] & 0x80) != 0)];
        }

        for (var i = 0; i < 100; i++)
        {
            var program = new byte[random.Next(60, 120)];
            random.NextBytes(program);
            yield return [.. program, .. GetText(i % 2 != 0)];
        }

        static ReadOnlySpan<byte> GetText(bool numbersFirst) => numbersFirst ? "12,345,6\\0Key: v\u00E9"u8 : "Key: v\u00E9\\012,345,6"u8;
    }

    private static int Run(ConcolicProgram program, byte[] data, out ConcolicTrace trace, out FuzzInputRead[] reads)
    {
        var input = new FuzzInput(data, trackReads: true);
        BeginExecution(() => input.Reads.Length);
        try
        {
            var skipped = program.Run(input);
            trace = ReadTrace();
            reads = input.Reads.ToArray();
            return skipped;
        }
        finally
        {
            Symbolic.EndExecution();
        }
    }

    private static bool IsSatisfied(SolverConstraint constraint, IReadOnlyDictionary<int, ulong> values)
        => BitVector.Compare(constraint.Operator, constraint.LeftExpression!.Evaluate(values), constraint.RightExpression!.Evaluate(values), constraint.LeftExpression.Width);

    private static string Format(ConcolicTarget target, IReadOnlyDictionary<int, ulong> values)
        => target + " with " + string.Join(", ", values.Select(value => $"v{value.Key} = {value.Value}"));

    private static SymbolicTraceHeader* CreateTrace()
    {
        var region = (byte*)NativeMemory.AllocZeroed((nuint)SymbolicTraceHeader.GetRegionSize(NodeCapacity, BranchCapacity));
        SymbolicTraceHeader.Initialize(region, NodeCapacity, BranchCapacity);
        return (SymbolicTraceHeader*)region;
    }
}
