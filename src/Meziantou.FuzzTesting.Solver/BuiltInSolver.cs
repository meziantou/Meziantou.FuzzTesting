using System.Diagnostics;

namespace Meziantou.FuzzTesting.Solver;

/// <summary>
/// A small solver for linear bit-vector constraints, used when Z3 is not available. Variables are assigned one by
/// one with candidate values derived from the constraints (solutions of <c>a*x+b == t</c> for the values that make
/// the comparison true or false at its boundary), and the assignment is backtracked when a constraint fails.
/// It finds solutions of the problems built from the comparisons (equalities with affine operands, orderings), but
/// can't prove most problems unsatisfiable: it then returns <see cref="SolverStatus.Unknown"/>.
/// </summary>
public sealed class BuiltInSolver : IConstraintSolver
{
    private const int MaxCandidatesPerVariable = 64;
    private const int MaxNodes = 100_000;

    public string Name => "built-in";

    public SolverResult Solve(SolverProblem problem, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(problem);

        var assignment = new Dictionary<int, ulong>();
        foreach (var constraint in problem.Constraints)
        {
            if (!constraint.Variables.Any() && !BitVector.IsSatisfied(constraint, problem, assignment))
                return SolverResult.Unsatisfiable;

            if (IsUnsatisfiableEquality(constraint))
                return SolverResult.Unsatisfiable;
        }

        var order = OrderVariables(problem);

        // Check each constraint as soon as all its variables are assigned
        var checks = order.Select(_ => new List<SolverConstraint>()).ToArray();
        foreach (var constraint in problem.Constraints)
        {
            var variables = constraint.Variables.ToList();
            if (variables.Count == 0)
                continue;

            var last = variables.Max(id => order.FindIndex(v => v.Id == id));
            checks[last].Add(constraint);
        }

        var search = new Search(problem, order, checks, Stopwatch.StartNew(), timeout, cancellationToken);
        if (!search.Run(0, assignment))
            return SolverResult.Unknown;

        foreach (var variable in problem.Variables)
        {
            assignment.TryAdd(variable.Id, variable.CurrentValue);
        }

        return new SolverResult(SolverStatus.Satisfiable, assignment);
    }

    private static bool IsUnsatisfiableEquality(SolverConstraint constraint)
    {
        // a*x + b == c has no solution: no value of x (even extended) works
        if (constraint.Operator != ComparisonOperator.Equal)
            return false;

        var (term, other) = constraint.Left.IsConstant ? (constraint.Right, constraint.Left) : (constraint.Left, constraint.Right);
        if (term.IsConstant || !other.IsConstant)
            return false;

        return BitVector.SolveLinear(term.Coefficient, term.Constant, other.Constant, constraint.Width, maxSolutions: 1).Count == 0;
    }

    /// <summary>Variables fixed by an equality first, then the ones that only appear in a constraint alone.</summary>
    private static List<SolverVariable> OrderVariables(SolverProblem problem)
    {
        var scores = problem.Variables.ToDictionary(v => v.Id, _ => 0);
        foreach (var constraint in problem.Constraints)
        {
            var variables = constraint.Variables.ToList();
            if (variables.Count != 1 || !scores.ContainsKey(variables[0]))
                continue;

            var score = constraint.Operator == ComparisonOperator.Equal ? 2 : 1;
            scores[variables[0]] = Math.Max(scores[variables[0]], score);
        }

        return [.. problem.Variables.Where(v => problem.Constraints.Any(c => c.Variables.Contains(v.Id))).OrderByDescending(v => scores[v.Id])];
    }

    private sealed class Search(SolverProblem problem, List<SolverVariable> order, List<SolverConstraint>[] checks, Stopwatch stopwatch, TimeSpan timeout, CancellationToken cancellationToken)
    {
        private int _nodes;

        public bool Run(int index, Dictionary<int, ulong> assignment)
        {
            if (index == order.Count)
                return true;

            var variable = order[index];
            foreach (var candidate in GetCandidates(variable, assignment))
            {
                if (++_nodes > MaxNodes || ((_nodes & 255) == 0 && (stopwatch.Elapsed > timeout || cancellationToken.IsCancellationRequested)))
                    return false;

                assignment[variable.Id] = candidate;
                if (checks[index].TrueForAll(c => BitVector.IsSatisfied(c, problem, assignment)) && Run(index + 1, assignment))
                    return true;
            }

            assignment.Remove(variable.Id);
            return false;
        }

        private List<ulong> GetCandidates(SolverVariable variable, Dictionary<int, ulong> assignment)
        {
            var candidates = new List<ulong>();
            var seen = new HashSet<ulong>();
            void Add(ulong value)
            {
                value &= BitVector.Mask(variable.Width);
                if (candidates.Count < MaxCandidatesPerVariable && BitVector.IsInRange(variable, value) && seen.Add(value))
                {
                    candidates.Add(value);
                }
            }

            // Values that put the comparisons at their boundary, given the variables already assigned
            foreach (var constraint in problem.Constraints)
            {
                var leftHas = constraint.Left.VariableId == variable.Id && !constraint.Left.IsConstant;
                var rightHas = constraint.Right.VariableId == variable.Id && !constraint.Right.IsConstant;
                if (leftHas == rightHas)
                    continue;

                var (term, other, op) = leftHas ? (constraint.Left, constraint.Right, constraint.Operator) : (constraint.Right, constraint.Left, BitVector.Swap(constraint.Operator));
                if (!other.IsConstant && !assignment.ContainsKey(other.VariableId!.Value))
                    continue;

                var width = constraint.Width;
                var target = BitVector.Evaluate(other, width, problem, assignment);
                foreach (var value in GetTargets(op, target, width))
                {
                    foreach (var solution in BitVector.SolveLinear(term.Coefficient, term.Constant, value, width))
                    {
                        Add(solution);
                    }
                }
            }

            Add(variable.CurrentValue);
            if (variable.Minimum is { } min)
                Add(unchecked((ulong)min));

            if (variable.Maximum is { } max)
                Add(unchecked((ulong)max));

            Add(0);
            Add(1);
            Add(ulong.MaxValue);
            Add(BitVector.SignedMaximum(variable.Width));
            Add(BitVector.SignedMinimum(variable.Width));
            return candidates;
        }

        /// <summary>Values of the left operand that make <c>left op target</c> true, closest to the boundary first.</summary>
        private static IEnumerable<ulong> GetTargets(ComparisonOperator op, ulong target, int width)
        {
            var mask = BitVector.Mask(width);
            var next = unchecked(target + 1) & mask;
            var previous = unchecked(target - 1) & mask;
            return op switch
            {
                ComparisonOperator.Equal => [target],
                ComparisonOperator.NotEqual => [next, previous],
                ComparisonOperator.LessThan => [previous, BitVector.SignedMinimum(width)],
                ComparisonOperator.LessThanOrEqual => [target, previous, BitVector.SignedMinimum(width)],
                ComparisonOperator.GreaterThan => [next, BitVector.SignedMaximum(width)],
                ComparisonOperator.GreaterThanOrEqual => [target, next, BitVector.SignedMaximum(width)],
                ComparisonOperator.LessThanUnsigned => [previous, 0],
                ComparisonOperator.LessThanOrEqualUnsigned => [target, previous, 0],
                ComparisonOperator.GreaterThanUnsigned => [next, mask],
                ComparisonOperator.GreaterThanOrEqualUnsigned => [target, next, mask],
                _ => [],
            };
        }
    }
}
