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

/// <summary>A constraint that must hold: <c>Left Operator Right</c> on <see cref="Width"/>-bit values.</summary>
public sealed record SolverConstraint(ComparisonOperator Operator, int Width, LinearTerm Left, LinearTerm Right)
{
    public IEnumerable<int> Variables
    {
        get
        {
            if (!Left.IsConstant)
                yield return Left.VariableId!.Value;

            if (!Right.IsConstant && Right.VariableId != Left.VariableId)
                yield return Right.VariableId!.Value;
        }
    }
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
