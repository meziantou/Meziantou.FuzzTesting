using System.Globalization;
using Meziantou.FuzzTesting;
using Meziantou.FuzzTesting.Solver;

namespace SelfFuzz;

public static class SolverTargets
{
    private const int MaxDepth = 3;

    /// <summary>
    /// The model of a satisfiable problem satisfies it, and no assignment satisfies an unsatisfiable one. The variables are
    /// small (12 bits in total at most), so all their values can be tried. "Unknown" is always a valid answer.
    /// </summary>
    [FuzzTarget(MaxLength = 256)]
    [FuzzSeedSource(nameof(RandomInputs.Large), MemberType = typeof(RandomInputs))]
    public static void Solve(FuzzInput input)
    {
        var problem = ReadProblem(input);

        // A variable without constraint keeps its current value, read from an input by the fuzzer: it is always in the bounds
        var constrained = problem.Constraints.SelectMany(c => c.Variables).ToHashSet();
        if (problem.Variables.Exists(v => !constrained.Contains(v.Id) && !BitVector.IsInRange(v, v.CurrentValue)))
            return;

        var result = new BuiltInSolver(deterministic: true).Solve(problem, TimeSpan.FromSeconds(1));
        if (result.Status == SolverStatus.Satisfiable && !IsSatisfied(problem, result.Model!))
            throw new InvalidOperationException("The model doesn't satisfy the problem: " + Format(problem, result.Model!));

        if (result.Status == SolverStatus.Unsatisfiable)
        {
            foreach (var assignment in GetAssignments(problem))
            {
                if (IsSatisfied(problem, assignment))
                    throw new InvalidOperationException("The problem has a solution: " + Format(problem, assignment));
            }
        }
    }

    private static SolverProblem ReadProblem(FuzzInput input)
    {
        var problem = new SolverProblem();
        var variableCount = (input.ReadByte() % 2) + 1;
        for (var i = 0; i < variableCount; i++)
        {
            var width = (input.ReadByte() % 6) + 1;
            var bounds = input.ReadByte();
            problem.Variables.Add(new SolverVariable(i, width)
            {
                CurrentValue = input.ReadByte(),
                Minimum = (bounds & 1) != 0 ? input.ReadSByte() : null,
                Maximum = (bounds & 2) != 0 ? input.ReadSByte() : null,
            });
        }

        var constraintCount = (input.ReadByte() % 3) + 1;
        for (var i = 0; i < constraintCount; i++)
        {
            var width = (input.ReadByte() % 64) + 1;
            var comparison = (ComparisonOperator)(input.ReadByte() % Enum.GetValues<ComparisonOperator>().Length);
            problem.Constraints.Add(new SolverConstraint(comparison, ReadExpression(input, problem, width, MaxDepth), ReadExpression(input, problem, width, MaxDepth)));
        }

        return problem;
    }

    private static SolverExpression ReadExpression(FuzzInput input, SolverProblem problem, int width, int depth)
    {
        switch (input.ReadByte() % (depth == 0 ? 2 : 7))
        {
            case 0:
                return SolverExpression.Constant(input.ReadUInt64(), width);

            case 1:
                var variable = problem.Variables[input.ReadByte() % problem.Variables.Count];
                return SolverExpression.Variable(variable.Id, variable.Width).Resize(width, input.ReadBoolean());

            case 2:
                return new UnaryExpression((UnaryOperator)(input.ReadByte() % Enum.GetValues<UnaryOperator>().Length), ReadExpression(input, problem, width, depth - 1));

            case 3:
                return ReadExpression(input, problem, (input.ReadByte() % 64) + 1, depth - 1).Resize(width, input.ReadBoolean());

            case 4:
                var comparison = (ComparisonOperator)(input.ReadByte() % Enum.GetValues<ComparisonOperator>().Length);
                var operandWidth = (input.ReadByte() % 64) + 1;
                return new ConditionExpression(comparison, ReadExpression(input, problem, operandWidth, depth - 1), ReadExpression(input, problem, operandWidth, depth - 1), width);

            default:
                return new BinaryExpression((BinaryOperator)(input.ReadByte() % Enum.GetValues<BinaryOperator>().Length), ReadExpression(input, problem, width, depth - 1), ReadExpression(input, problem, width, depth - 1));
        }
    }

    private static bool IsSatisfied(SolverProblem problem, IReadOnlyDictionary<int, ulong> assignment)
    {
        // Not with BitVector.IsInRange, which the solver uses
        foreach (var variable in problem.Variables)
        {
            var value = BitVector.ToSigned(assignment[variable.Id], variable.Width);
            if (value < variable.Minimum || value > variable.Maximum)
                return false;
        }

        return problem.Constraints.TrueForAll(c => BitVector.Compare(c.Operator, c.GetLeft(problem).Evaluate(assignment), c.GetRight(problem).Evaluate(assignment), c.Width));
    }

    private static IEnumerable<Dictionary<int, ulong>> GetAssignments(SolverProblem problem)
    {
        var count = 1UL << problem.Variables.Sum(v => v.Width);
        for (var i = 0UL; i < count; i++)
        {
            var bits = i;
            var assignment = new Dictionary<int, ulong>();
            foreach (var variable in problem.Variables)
            {
                assignment[variable.Id] = bits & BitVector.Mask(variable.Width);
                bits >>= variable.Width;
            }

            yield return assignment;
        }
    }

    private static string Format(SolverProblem problem, IReadOnlyDictionary<int, ulong> assignment)
        => string.Join(" && ", problem.Constraints) + " with " + string.Join(", ", problem.Variables.Select(v => string.Create(CultureInfo.InvariantCulture, $"v{v.Id} = {assignment[v.Id]} ({v.Width} bits, {v.Minimum}..{v.Maximum})")));
}
