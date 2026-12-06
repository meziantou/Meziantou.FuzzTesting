namespace Meziantou.FuzzTesting.Solver;

/// <summary>A comparison between two bit-vector expressions.</summary>
public enum ComparisonOperator
{
    Equal,
    NotEqual,
    LessThan,
    LessThanOrEqual,
    GreaterThan,
    GreaterThanOrEqual,
    LessThanUnsigned,
    LessThanOrEqualUnsigned,
    GreaterThanUnsigned,
    GreaterThanOrEqualUnsigned,
}

/// <summary>
/// An input field, as a bit-vector of <see cref="Width"/> bits. Its value is stored in the low bits of a
/// <see cref="ulong"/>.
/// </summary>
public sealed record SolverVariable(int Id, int Width)
{
    /// <summary>The inclusive signed lower bound of the value, if any.</summary>
    public long? Minimum { get; init; }

    /// <summary>The inclusive signed upper bound of the value, if any.</summary>
    public long? Maximum { get; init; }

    /// <summary>The value in the input the problem was built from; used as a hint by the solvers.</summary>
    public ulong CurrentValue { get; init; }

    /// <summary>A name for diagnostics.</summary>
    public string? Name { get; init; }
}

/// <summary>
/// <c>Coefficient * extend(variable) + Constant</c>, computed modulo 2^width of the constraint. The variable is
/// sign or zero extended (or truncated) to the width of the constraint. Without variable, the term is
/// <see cref="Constant"/>.
/// </summary>
public readonly record struct LinearTerm(int? VariableId, ulong Coefficient, ulong Constant, bool SignExtend = false)
{
    public static LinearTerm FromConstant(ulong value) => new(null, 0, value);

    public static LinearTerm FromVariable(int variableId, bool signExtend = false) => new(variableId, 1, 0, signExtend);

    public bool IsConstant => VariableId is null || Coefficient == 0;
}

/// <summary>
/// A constraint that must hold: <c>Left Operator Right</c> on <see cref="Width"/>-bit values. The operands are
/// either linear terms (<see cref="Left"/>, <see cref="Right"/>) or expressions (<see cref="LeftExpression"/>,
/// <see cref="RightExpression"/>); <see cref="GetLeft"/> and <see cref="GetRight"/> return them as expressions.
/// </summary>
public sealed class SolverConstraint
{
    public SolverConstraint(ComparisonOperator @operator, int width, LinearTerm left, LinearTerm right)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(width, 64);
        Operator = @operator;
        Width = width;
        Left = left;
        Right = right;
    }

    public SolverConstraint(ComparisonOperator @operator, SolverExpression left, SolverExpression right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        if (left.Width != right.Width)
            throw new ArgumentException($"The operands must have the same width ({left.Width} and {right.Width})", nameof(right));

        Operator = @operator;
        Width = left.Width;
        LeftExpression = left;
        RightExpression = right;
    }

    public ComparisonOperator Operator { get; }

    public int Width { get; }

    /// <summary>The left operand, for a linear constraint.</summary>
    public LinearTerm Left { get; }

    /// <summary>The right operand, for a linear constraint.</summary>
    public LinearTerm Right { get; }

    /// <summary>The left operand, for a constraint built from expressions.</summary>
    public SolverExpression? LeftExpression { get; }

    /// <summary>The right operand, for a constraint built from expressions.</summary>
    public SolverExpression? RightExpression { get; }

    public IEnumerable<int> Variables
    {
        get
        {
            if (LeftExpression is not null)
            {
                var variables = new SortedSet<int>();
                LeftExpression.CollectVariables(variables);
                RightExpression!.CollectVariables(variables);
                return variables;
            }

            var result = new List<int>(2);
            if (!Left.IsConstant)
                result.Add(Left.VariableId!.Value);

            if (!Right.IsConstant && Right.VariableId != Left.VariableId)
                result.Add(Right.VariableId!.Value);

            return result;
        }
    }

    public SolverExpression GetLeft(SolverProblem problem) => LeftExpression ?? ToExpression(Left, problem);

    public SolverExpression GetRight(SolverProblem problem) => RightExpression ?? ToExpression(Right, problem);

    /// <summary>The constraint that holds when this one does not.</summary>
    public SolverConstraint Negate() => LeftExpression is not null
        ? new SolverConstraint(BitVector.Negate(Operator), LeftExpression, RightExpression!)
        : new SolverConstraint(BitVector.Negate(Operator), Width, Left, Right);

    public override string ToString() => LeftExpression is not null
        ? LeftExpression + " " + BitVector.GetSymbol(Operator) + " " + RightExpression
        : Format(Left) + " " + BitVector.GetSymbol(Operator) + " " + Format(Right) + " (" + Width.ToString(System.Globalization.CultureInfo.InvariantCulture) + " bits)";

    private SolverExpression ToExpression(LinearTerm term, SolverProblem problem)
    {
        var constant = SolverExpression.Constant(term.Constant, Width);
        if (term.IsConstant)
            return constant;

        var variable = problem.GetVariable(term.VariableId!.Value);
        var value = SolverExpression.Variable(variable.Id, variable.Width).Resize(Width, term.SignExtend);
        var product = (term.Coefficient & BitVector.Mask(Width)) == 1 ? value : SolverExpression.Constant(term.Coefficient, Width) * value;
        return (term.Constant & BitVector.Mask(Width)) == 0 ? product : product + constant;
    }

    private static string Format(LinearTerm term) => term.IsConstant
        ? "0x" + term.Constant.ToString("X", System.Globalization.CultureInfo.InvariantCulture)
        : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{term.Coefficient}*{(term.SignExtend ? "sext" : "zext")}(v{term.VariableId}) + 0x{term.Constant:X}");
}

public sealed class SolverProblem
{
    public List<SolverVariable> Variables { get; } = [];

    /// <summary>The constraints; the first one is the branch to flip, the others the path to keep.</summary>
    public List<SolverConstraint> Constraints { get; } = [];

    public SolverVariable GetVariable(int id) => Variables.Find(v => v.Id == id) ?? throw new ArgumentException($"Unknown variable {id}", nameof(id));
}

public enum SolverStatus
{
    Satisfiable,
    Unsatisfiable,
    Unknown,
}

public sealed record SolverResult(SolverStatus Status, IReadOnlyDictionary<int, ulong>? Model = null)
{
    public static SolverResult Unknown { get; } = new(SolverStatus.Unknown);

    public static SolverResult Unsatisfiable { get; } = new(SolverStatus.Unsatisfiable);
}

/// <summary>Finds values for the variables of a <see cref="SolverProblem"/> that satisfy all its constraints.</summary>
public interface IConstraintSolver
{
    string Name { get; }

    SolverResult Solve(SolverProblem problem, TimeSpan timeout, CancellationToken cancellationToken = default);
}
