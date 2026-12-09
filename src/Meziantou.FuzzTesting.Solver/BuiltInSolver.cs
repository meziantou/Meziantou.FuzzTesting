using System.Diagnostics;

namespace Meziantou.FuzzTesting.Solver;

/// <summary>
/// A small bit-vector solver, used when Z3 is not available.
/// <list type="number">
/// <item>Linear equalities (<c>sum(a_i * x_i) + b == 0</c> modulo 2^n) are combined by Gaussian elimination, which adds
/// the equalities they imply with fewer variables (e.g. <c>-2y + c == 0</c> from <c>x + y == s</c> and <c>x - y == d</c>).</item>
/// <item>Variables are then assigned one by one, the most constrained first. The candidate values come from the
/// constraints where the variable is the only one left: the expression is inverted for the values that make the
/// comparison true (or put it at its boundary), through additions, multiplications (solving <c>a*x == t</c>), xor,
/// shifts, masks, extensions... The assignment is backtracked when a constraint fails.</item>
/// </list>
/// It finds solutions of the problems built from comparisons and concolic traces, but can't prove most problems
/// unsatisfiable: it then returns <see cref="SolverStatus.Unknown"/>.
/// </summary>
public sealed class BuiltInSolver : IConstraintSolver
{
    private const int MaxCandidatesPerVariable = 128;
    private const int MaxRounds = 3;
    private const int MaxSeeds = 8;
    private const int MaxNodes = 100_000;

    private readonly bool _deterministic;

    public BuiltInSolver()
    {
    }

    /// <summary><paramref name="deterministic"/>: the search stops after a number of nodes only, not at the timeout.</summary>
    public BuiltInSolver(bool deterministic) => _deterministic = deterministic;

    public string Name => "built-in";

    public SolverResult Solve(SolverProblem problem, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(problem);

        var constraints = problem.Constraints.Select(c => new Constraint(c.Operator, c.GetLeft(problem), c.GetRight(problem))).ToList();
        var empty = new Dictionary<int, ulong>();
        foreach (var constraint in constraints)
        {
            if (constraint.Variables.Count == 0 && !constraint.IsSatisfied(empty))
                return SolverResult.Unsatisfiable;
        }

        // Equalities implied by the linear ones, with fewer variables
        var derived = LinearSystem.Eliminate(constraints);
        if (derived is null)
            return SolverResult.Unsatisfiable;

        constraints.AddRange(derived);
        foreach (var constraint in constraints)
        {
            if (LinearSystem.HasNoSolution(constraint))
                return SolverResult.Unsatisfiable;
        }

        var search = new Search(problem, constraints, Stopwatch.StartNew(), _deterministic ? TimeSpan.MaxValue : timeout, cancellationToken);
        var assignment = new Dictionary<int, ulong>();
        if (!search.Run(assignment))
            return SolverResult.Unknown;

        foreach (var variable in problem.Variables)
        {
            assignment.TryAdd(variable.Id, variable.CurrentValue & BitVector.Mask(variable.Width));
        }

        return new SolverResult(SolverStatus.Satisfiable, assignment);
    }

    private sealed class Constraint
    {
        public Constraint(ComparisonOperator op, SolverExpression left, SolverExpression right)
        {
            Operator = op;
            Left = left;
            Right = right;
            var variables = new HashSet<int>();
            left.CollectVariables(variables);
            right.CollectVariables(variables);
            Variables = variables;
        }

        public ComparisonOperator Operator { get; }

        public SolverExpression Left { get; }

        public SolverExpression Right { get; }

        public int Width => Left.Width;

        public HashSet<int> Variables { get; }

        public bool IsSatisfied(IReadOnlyDictionary<int, ulong> assignment) => BitVector.Compare(Operator, Left.Evaluate(assignment), Right.Evaluate(assignment), Width);
    }

    /// <summary><c>sum(Terms[atom] * atom) + Constant</c> modulo 2^Width, where an atom is a variable or an extended variable.</summary>
    private sealed class LinearForm(int width)
    {
        public int Width { get; } = width;

        public Dictionary<SolverExpression, ulong> Terms { get; } = [];

        public ulong Constant { get; set; }

        private ulong Mask => BitVector.Mask(Width);

        public void AddTerm(SolverExpression atom, ulong coefficient)
        {
            Terms.TryGetValue(atom, out var current);
            var sum = unchecked(current + coefficient) & Mask;
            if (sum == 0)
            {
                Terms.Remove(atom);
            }
            else
            {
                Terms[atom] = sum;
            }
        }

        /// <summary>this += factor * other</summary>
        public void Add(LinearForm other, ulong factor)
        {
            foreach (var (atom, coefficient) in other.Terms)
            {
                AddTerm(atom, unchecked(coefficient * factor));
            }

            Constant = unchecked(Constant + (other.Constant * factor)) & Mask;
        }

        public LinearForm Clone()
        {
            var clone = new LinearForm(Width) { Constant = Constant };
            foreach (var (atom, coefficient) in Terms)
            {
                clone.Terms[atom] = coefficient;
            }

            return clone;
        }

        public static int GetVariable(SolverExpression atom) => atom switch
        {
            VariableExpression variable => variable.VariableId,
            ExtendExpression { Operand: VariableExpression variable } => variable.VariableId,
            _ => throw new UnreachableException(),
        };

        /// <summary>Returns the linear form of the expression, or <see langword="null"/> if it is not linear.</summary>
        public static LinearForm? Create(SolverExpression expression)
        {
            var width = expression.Width;
            var mask = BitVector.Mask(width);
            switch (expression)
            {
                case ConstantExpression constant:
                    return new LinearForm(width) { Constant = constant.Value & mask };

                case VariableExpression:
                case ExtendExpression { Operand: VariableExpression } extend when extend.TargetWidth > extend.Operand.Width:
                    {
                        var form = new LinearForm(width);
                        form.AddTerm(expression, 1);
                        return form;
                    }

                case UnaryExpression unary:
                    {
                        var operand = Create(unary.Operand);
                        if (operand is null)
                            return null;

                        // -x, and ~x == -x - 1
                        var form = new LinearForm(width);
                        form.Add(operand, mask);
                        if (unary.Operator == UnaryOperator.Not)
                        {
                            form.Constant = unchecked(form.Constant - 1) & mask;
                        }

                        return form;
                    }

                case BinaryExpression binary:
                    {
                        var left = Create(binary.Left);
                        var right = left is null ? null : Create(binary.Right);
                        if (left is null || right is null)
                            return null;

                        switch (binary.Operator)
                        {
                            case BinaryOperator.Add:
                                left.Add(right, 1);
                                return left;

                            case BinaryOperator.Subtract:
                                left.Add(right, mask);
                                return left;

                            case BinaryOperator.Multiply when right.Terms.Count == 0:
                                return Scale(left, right.Constant);

                            case BinaryOperator.Multiply when left.Terms.Count == 0:
                                return Scale(right, left.Constant);

                            case BinaryOperator.ShiftLeft when right.Terms.Count == 0:
                                return right.Constant >= (ulong)width ? new LinearForm(width) : Scale(left, 1UL << (int)right.Constant);
                        }

                        return null;
                    }

                default:
                    return null;
            }

            static LinearForm Scale(LinearForm form, ulong factor)
            {
                var result = new LinearForm(form.Width);
                result.Add(form, factor);
                return result;
            }
        }

        public SolverExpression ToExpression()
        {
            SolverExpression? result = null;
            foreach (var (atom, coefficient) in Terms.OrderBy(t => GetVariable(t.Key)))
            {
                var term = coefficient == 1 ? atom : SolverExpression.Constant(coefficient, Width) * atom;
                result = result is null ? term : result + term;
            }

            var constant = SolverExpression.Constant(Constant, Width);
            return result is null ? constant : Constant == 0 ? result : result + constant;
        }
    }

    private static class LinearSystem
    {
        /// <summary>
        /// Gaussian elimination modulo 2^n on the linear equalities: returns the equalities obtained by eliminating the
        /// variables with an odd coefficient (always invertible), or <see langword="null"/> when one of them is false.
        /// </summary>
        public static List<Constraint>? Eliminate(List<Constraint> constraints)
        {
            var equations = new List<LinearForm>();
            foreach (var constraint in constraints)
            {
                if (constraint.Operator != ComparisonOperator.Equal || constraint.Variables.Count == 0)
                    continue;

                var left = LinearForm.Create(constraint.Left);
                var right = left is null ? null : LinearForm.Create(constraint.Right);
                if (left is null || right is null)
                    continue;

                left.Add(right, BitVector.Mask(left.Width));
                equations.Add(left);
            }

            var derived = new List<Constraint>();
            if (equations.Count < 2)
                return derived;

            var pivots = new HashSet<LinearForm>();
            var changed = new HashSet<LinearForm>();
            while (true)
            {
                var pivot = equations.Where(e => !pivots.Contains(e)).Select(e => (Equation: e, Atom: e.Terms.FirstOrDefault(t => (t.Value & 1) == 1).Key)).FirstOrDefault(p => p.Atom is not null);
                if (pivot.Equation is null)
                    break;

                pivots.Add(pivot.Equation);
                var inverse = BitVector.Inverse(pivot.Equation.Terms[pivot.Atom], pivot.Equation.Width);
                foreach (var equation in equations)
                {
                    if (equation == pivot.Equation || equation.Width != pivot.Equation.Width || !equation.Terms.TryGetValue(pivot.Atom, out var coefficient))
                        continue;

                    // equation -= coefficient / pivot coefficient * pivot: removes the atom
                    equation.Add(pivot.Equation, unchecked(0 - (coefficient * inverse)));
                    changed.Add(equation);
                }
            }

            foreach (var equation in changed)
            {
                if (equation.Terms.Count == 0)
                {
                    if (equation.Constant != 0)
                        return null;

                    continue;
                }

                derived.Add(new Constraint(ComparisonOperator.Equal, equation.ToExpression(), SolverExpression.Constant(0, equation.Width)));
            }

            return derived;
        }

        /// <summary><c>a * atom + b == c</c> with no solution for the atom: no value of the variable works.</summary>
        public static bool HasNoSolution(Constraint constraint)
        {
            if (constraint.Operator != ComparisonOperator.Equal || constraint.Variables.Count != 1)
                return false;

            var left = LinearForm.Create(constraint.Left);
            var right = left is null ? null : LinearForm.Create(constraint.Right);
            if (left is null || right is null)
                return false;

            left.Add(right, BitVector.Mask(left.Width));
            if (left.Terms.Count != 1)
                return false;

            var (_, coefficient) = left.Terms.First();
            return BitVector.SolveLinear(coefficient, left.Constant, 0, left.Width, maxSolutions: 1).Count == 0;
        }
    }

    private sealed class Search
    {
        private readonly SolverProblem _problem;
        private readonly List<Constraint> _constraints;
        private readonly Dictionary<int, List<Constraint>> _byVariable = [];
        private readonly List<SolverVariable> _variables;
        private readonly Stopwatch _stopwatch;
        private readonly TimeSpan _timeout;
        private readonly CancellationToken _cancellationToken;
        private int _nodes;

        public Search(SolverProblem problem, List<Constraint> constraints, Stopwatch stopwatch, TimeSpan timeout, CancellationToken cancellationToken)
        {
            _problem = problem;
            _constraints = constraints;
            _stopwatch = stopwatch;
            _timeout = timeout;
            _cancellationToken = cancellationToken;
            foreach (var constraint in constraints)
            {
                foreach (var variable in constraint.Variables)
                {
                    if (!_byVariable.TryGetValue(variable, out var list))
                    {
                        list = [];
                        _byVariable[variable] = list;
                    }

                    list.Add(constraint);
                }
            }

            _variables = [.. problem.Variables.Where(v => _byVariable.ContainsKey(v.Id))];
        }

        public bool Run(Dictionary<int, ulong> assignment)
        {
            var variable = ChooseVariable(assignment);
            if (variable is null)
                return true;

            foreach (var candidate in GetCandidates(variable, assignment))
            {
                if (++_nodes > MaxNodes || ((_nodes & 255) == 0 && (_stopwatch.Elapsed > _timeout || _cancellationToken.IsCancellationRequested)))
                    return false;

                assignment[variable.Id] = candidate;
                if (_byVariable[variable.Id].TrueForAll(c => !IsAssigned(c, assignment) || c.IsSatisfied(assignment)) && Run(assignment))
                    return true;
            }

            assignment.Remove(variable.Id);
            return false;
        }

        private static bool IsAssigned(Constraint constraint, Dictionary<int, ulong> assignment)
        {
            foreach (var variable in constraint.Variables)
            {
                if (!assignment.ContainsKey(variable))
                    return false;
            }

            return true;
        }

        /// <summary>The variable that is alone in an equality, else alone in a constraint, else the first one left.</summary>
        private SolverVariable? ChooseVariable(Dictionary<int, ulong> assignment)
        {
            SolverVariable? best = null;
            var bestScore = -1;
            foreach (var variable in _variables)
            {
                if (assignment.ContainsKey(variable.Id))
                    continue;

                var score = 0;
                foreach (var constraint in _byVariable[variable.Id])
                {
                    if (IsLast(constraint, variable.Id, assignment))
                    {
                        score = Math.Max(score, constraint.Operator == ComparisonOperator.Equal ? 2 : 1);
                    }
                }

                if (score > bestScore)
                {
                    best = variable;
                    bestScore = score;
                }
            }

            return best;
        }

        private static bool IsLast(Constraint constraint, int variable, Dictionary<int, ulong> assignment)
        {
            foreach (var other in constraint.Variables)
            {
                if (other != variable && !assignment.ContainsKey(other))
                    return false;
            }

            return true;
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

            // Values that make the constraints where the variable is the last one true, or put them at their boundary.
            // The bits a constraint doesn't fix come from a seed value: first the current value, then the values found
            // for the other constraints, so constraints on different bits (low byte, high byte...) are combined.
            var constraints = _byVariable[variable.Id].OrderBy(c => c.Operator == ComparisonOperator.Equal ? 0 : 1).ToList();
            var seeds = new List<ulong> { variable.CurrentValue & BitVector.Mask(variable.Width) };
            for (var round = 0; round < MaxRounds && seeds.Count > 0; round++)
            {
                var nextSeeds = new List<ulong>();
                foreach (var seed in seeds)
                {
                    var withSeed = new Dictionary<int, ulong>(assignment) { [variable.Id] = seed };
                    var solver = new Inverter(variable.Id, assignment, withSeed);
                    foreach (var constraint in constraints)
                    {
                        var values = IsLast(constraint, variable.Id, assignment)
                            ? solver.Solve(constraint.Operator, constraint.Left, constraint.Right)
                            : constraint.Operator == ComparisonOperator.Equal ? solver.SolvePartially(constraint.Left, constraint.Right, _problem) : [];

                        foreach (var value in values.Take(MaxSeeds))
                        {
                            var masked = value & BitVector.Mask(variable.Width);
                            if (!seen.Contains(masked) && nextSeeds.Count < MaxSeeds)
                            {
                                nextSeeds.Add(masked);
                            }

                            Add(masked);
                        }
                    }
                }

                seeds = nextSeeds;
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
    }

    /// <summary>Finds values of one variable (the others being assigned) for which an expression has a given value.</summary>
    private sealed class Inverter(int variable, Dictionary<int, ulong> assignment, Dictionary<int, ulong> withCurrent)
    {
        private const int MaxDepth = 32;

        /// <summary>Values of the variable that make <c>left op right</c> true, or put it at its boundary.</summary>
        public IEnumerable<ulong> Solve(ComparisonOperator op, SolverExpression left, SolverExpression right, int depth = 0)
        {
            var width = left.Width;
            var leftHas = left.ContainsVariable(variable);
            var rightHas = right.ContainsVariable(variable);
            if (op is ComparisonOperator.Equal && TrySolveLinear(left, right, out var solutions))
                return solutions;

            if (leftHas == rightHas)
                return [];

            var (side, other, comparison) = leftHas ? (left, right, op) : (right, left, BitVector.Swap(op));
            var target = other.Evaluate(assignment);
            return GetTargets(comparison, target, width).SelectMany(t => Invert(side, t, depth + 1));
        }

        /// <summary>
        /// Candidates for a variable of a linear equality that has other variables not assigned yet: the solution with
        /// the others at their current value, and the quotient of the rest by the coefficient (e.g. the high byte of
        /// <c>256 * b0 + b1 == 0x4142</c>).
        /// </summary>
        public IEnumerable<ulong> SolvePartially(SolverExpression left, SolverExpression right, SolverProblem problem)
        {
            var form = LinearForm.Create(left);
            var rightForm = form is null ? null : LinearForm.Create(right);
            if (form is null || rightForm is null)
                return [];

            form.Add(rightForm, BitVector.Mask(form.Width));
            var width = form.Width;
            var mask = BitVector.Mask(width);
            SolverExpression? atom = null;
            ulong coefficient = 0;
            var assigned = form.Constant;
            var others = 0UL;
            var othersAtMinimum = 0UL;
            foreach (var (term, c) in form.Terms)
            {
                var id = LinearForm.GetVariable(term);
                if (id == variable)
                {
                    if (atom is not null)
                        return [];

                    atom = term;
                    coefficient = c;
                }
                else if (assignment.ContainsKey(id))
                {
                    assigned = unchecked(assigned + (c * term.Evaluate(assignment))) & mask;
                }
                else
                {
                    var other = problem.GetVariable(id);
                    var current = new Dictionary<int, ulong> { [id] = other.CurrentValue };
                    others = unchecked(others + (c * term.Evaluate(current))) & mask;
                    var minimum = new Dictionary<int, ulong> { [id] = other.Minimum is > 0 and var min ? (ulong)min : 0 };
                    othersAtMinimum = unchecked(othersAtMinimum + (c * term.Evaluate(minimum))) & mask;
                }
            }

            if (atom is null)
                return [];

            // coefficient * atom + assigned + others == 0
            var rest = unchecked(0 - assigned) & mask;
            var values = new List<ulong>(BitVector.SolveLinear(coefficient, others, rest, width, maxSolutions: 2)) { rest / coefficient };
            var signedRest = BitVector.ToSigned(rest, width);
            var signedCoefficient = BitVector.ToSigned(coefficient, width);
            values.Add(BitVector.FromSigned(signedCoefficient == -1 ? unchecked(0 - signedRest) : signedRest / signedCoefficient, width));

            // The integer part, the other variables at their minimum: the digits of a number, from the most significant
            // one (1000 * d0 + 100 * d1 + 10 * d2 + d3 == 4321 gives d0 = 4 with d1..d3 at 0, then d1 = 3...)
            var remaining = unchecked(rest - othersAtMinimum) & mask;
            if (BitVector.ToSigned(remaining, width) >= 0 && signedCoefficient > 0)
            {
                values.Add(remaining / coefficient);
            }

            return values.SelectMany(v => InvertRelaxed(atom, v));
        }

        /// <summary>Like <see cref="Invert"/> for an atom, but a value that the extension can't produce is truncated.</summary>
        private IEnumerable<ulong> InvertRelaxed(SolverExpression atom, ulong value) => atom switch
        {
            ExtendExpression extend => [value & BitVector.Mask(extend.Operand.Width)],
            _ => Invert(atom, value, 1),
        };

        /// <summary><c>left - right</c> is linear: solve <c>a * atom + b == 0</c> for the atom of the variable.</summary>
        private bool TrySolveLinear(SolverExpression left, SolverExpression right, out IEnumerable<ulong> solutions)
        {
            solutions = [];
            var form = LinearForm.Create(left);
            var rightForm = form is null ? null : LinearForm.Create(right);
            if (form is null || rightForm is null)
                return false;

            form.Add(rightForm, BitVector.Mask(form.Width));
            SolverExpression? atom = null;
            var reduced = new LinearForm(form.Width) { Constant = form.Constant };
            foreach (var (term, coefficient) in form.Terms)
            {
                if (LinearForm.GetVariable(term) == variable)
                {
                    if (atom is not null)
                        return false; // x and sext(x): not handled here

                    atom = term;
                    reduced.AddTerm(term, coefficient);
                }
                else
                {
                    reduced.Constant = unchecked(reduced.Constant + (coefficient * term.Evaluate(assignment))) & BitVector.Mask(form.Width);
                }
            }

            if (atom is null)
                return false;

            var values = BitVector.SolveLinear(reduced.Terms[atom], reduced.Constant, 0, form.Width, maxSolutions: 8);
            solutions = values.SelectMany(v => Invert(atom, v, 1)).ToList();
            return true;
        }

        /// <summary>Values of the variable for which <paramref name="expression"/> evaluates to <paramref name="target"/>.</summary>
        private IEnumerable<ulong> Invert(SolverExpression expression, ulong target, int depth)
        {
            var width = expression.Width;
            var mask = BitVector.Mask(width);
            target &= mask;
            if (depth > MaxDepth)
                yield break;

            switch (expression)
            {
                case VariableExpression v when v.VariableId == variable:
                    yield return target;
                    break;

                case ExtendExpression extend:
                    {
                        var inner = extend.Operand;
                        if (extend.TargetWidth > inner.Width)
                        {
                            var truncated = target & BitVector.Mask(inner.Width);
                            if (BitVector.Extend(truncated, inner.Width, extend.TargetWidth, extend.Signed) == target)
                            {
                                foreach (var value in Invert(inner, truncated, depth + 1))
                                    yield return value;
                            }
                        }
                        else
                        {
                            // Truncation: the high bits are free
                            var current = inner.Evaluate(withCurrent);
                            foreach (var high in new[] { current & ~mask, 0UL, BitVector.Extend(target, width, inner.Width, signed: true) & ~mask })
                            {
                                foreach (var value in Invert(inner, high | target, depth + 1))
                                    yield return value;
                            }
                        }

                        break;
                    }

                case UnaryExpression unary:
                    foreach (var value in Invert(unary.Operand, unary.Operator == UnaryOperator.Negate ? unchecked(0 - target) : ~target, depth + 1))
                        yield return value;

                    break;

                case BinaryExpression binary:
                    foreach (var value in InvertBinary(binary, target, depth))
                        yield return value;

                    break;

                case ConditionExpression condition:
                    {
                        var op = target == 1 ? condition.Operator : target == 0 ? BitVector.Negate(condition.Operator) : (ComparisonOperator?)null;
                        if (op is not null)
                        {
                            foreach (var value in Solve(op.Value, condition.Left, condition.Right, depth + 1))
                                yield return value;
                        }

                        break;
                    }
            }
        }

        private IEnumerable<ulong> InvertBinary(BinaryExpression binary, ulong target, int depth)
        {
            var width = binary.Width;
            var mask = BitVector.Mask(width);
            var leftHas = binary.Left.ContainsVariable(variable);
            var rightHas = binary.Right.ContainsVariable(variable);
            if (leftHas == rightHas)
                yield break;

            var side = leftHas ? binary.Left : binary.Right;
            var other = (leftHas ? binary.Right : binary.Left).Evaluate(assignment);
            var current = side.Evaluate(withCurrent);
            IEnumerable<ulong> targets;
            switch (binary.Operator)
            {
                case BinaryOperator.Add:
                    targets = [unchecked(target - other)];
                    break;

                case BinaryOperator.Subtract:
                    targets = [leftHas ? unchecked(target + other) : unchecked(other - target)];
                    break;

                case BinaryOperator.Xor:
                    targets = [target ^ other];
                    break;

                case BinaryOperator.Multiply:
                    {
                        // Exact solutions, then the quotients around the target: for inequalities, the boundary is rarely a multiple
                        var solutions = BitVector.SolveLinear(other, 0, target, width);
                        if (other != 0)
                        {
                            var signedOther = BitVector.ToSigned(other, width);
                            var signedQuotient = signedOther == -1 ? 0 : BitVector.ToSigned(target, width) / signedOther;
                            solutions.AddRange([target / other, (target / other) + 1, BitVector.FromSigned(signedQuotient, width), BitVector.FromSigned(signedQuotient + 1, width), BitVector.FromSigned(signedQuotient - 1, width)]);
                        }

                        targets = solutions;
                        break;
                    }

                case BinaryOperator.And:
                    targets = (target & ~other & mask) != 0 ? [] : [target | (current & ~other), target];
                    break;

                case BinaryOperator.Or:
                    targets = (other & ~target & mask) != 0 ? [] : [target & ~other, (target & ~other) | (current & other)];
                    break;

                case BinaryOperator.ShiftLeft when leftHas:
                    if (other >= (ulong)width)
                    {
                        targets = target == 0 ? [current] : [];
                    }
                    else
                    {
                        var k = (int)other;
                        targets = (target & BitVector.Mask(k)) != 0 ? [] : [target >> k, (target >> k) | (current & ~(mask >> k))];
                    }

                    break;

                case BinaryOperator.ShiftLeft:
                    targets = Enumerable.Range(0, width).Where(k => ((other << k) & mask) == target).Select(k => (ulong)k).ToList();
                    break;

                case BinaryOperator.ShiftRightUnsigned or BinaryOperator.ShiftRightSigned when leftHas && other < (ulong)width:
                    {
                        var k = (int)other;
                        targets = [((target << k) & mask) | (current & BitVector.Mask(k)), (target << k) & mask];
                        break;
                    }

                case BinaryOperator.DivideUnsigned when leftHas && other != 0:
                    {
                        var product = unchecked(target * other) & mask;
                        targets = product / other == target ? [product, Math.Min(mask, product + (current % other))] : [];
                        break;
                    }

                case BinaryOperator.DivideSigned when leftHas && other != 0:
                    targets = [BitVector.FromSigned(unchecked(BitVector.ToSigned(target, width) * BitVector.ToSigned(other, width)), width)];
                    break;

                case BinaryOperator.RemainderUnsigned when leftHas && other != 0:
                    targets = target >= other ? [] : [target, unchecked(target + (other * (current / other))) & mask];
                    break;

                case BinaryOperator.RemainderSigned when leftHas && other != 0:
                    targets = [target];
                    break;

                default:
                    yield break;
            }

            foreach (var t in targets)
            {
                foreach (var value in Invert(side, t, depth + 1))
                    yield return value;
            }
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
