using System.Numerics;

namespace Meziantou.FuzzTesting.Solver;

/// <summary>Arithmetic on bit-vectors of 1 to 64 bits stored in the low bits of a <see cref="ulong"/>.</summary>
public static class BitVector
{
    public static ulong Mask(int width) => width >= 64 ? ulong.MaxValue : (1UL << width) - 1;

    public static long ToSigned(ulong value, int width)
    {
        if (width >= 64)
            return unchecked((long)value);

        var shift = 64 - width;
        return unchecked((long)(value << shift)) >> shift;
    }

    public static ulong FromSigned(long value, int width) => unchecked((ulong)value) & Mask(width);

    public static ulong SignedMinimum(int width) => 1UL << (width - 1);

    public static ulong SignedMaximum(int width) => Mask(width - 1);

    /// <summary>Extends (or truncates) a <paramref name="fromWidth"/>-bit value to <paramref name="toWidth"/> bits.</summary>
    public static ulong Extend(ulong value, int fromWidth, int toWidth, bool signed)
    {
        value &= Mask(fromWidth);
        if (signed && toWidth > fromWidth && (value & SignedMinimum(fromWidth)) != 0)
        {
            value |= ~Mask(fromWidth);
        }

        return value & Mask(toWidth);
    }

    /// <summary>The inverse of an odd number modulo 2^width.</summary>
    public static ulong Inverse(ulong value, int width)
    {
        if ((value & 1) == 0)
            throw new ArgumentException("Only odd numbers are invertible modulo 2^n", nameof(value));

        // Newton's iteration doubles the number of correct bits at each step: 3 bits (x = a is correct mod 8) → 96
        var x = value;
        for (var i = 0; i < 5; i++)
        {
            x = unchecked(x * (2 - (value * x)));
        }

        return x & Mask(width);
    }

    /// <summary>Returns the solutions of <c>a * x + b == target (mod 2^width)</c>, at most <paramref name="maxSolutions"/>.</summary>
    public static List<ulong> SolveLinear(ulong a, ulong b, ulong target, int width, int maxSolutions = 4)
    {
        var mask = Mask(width);
        a &= mask;
        var c = unchecked(target - b) & mask;
        var solutions = new List<ulong>();
        if (a == 0)
        {
            // Any x works if b == target; return a few
            if (c == 0)
            {
                solutions.Add(0);
            }

            return solutions;
        }

        // a = 2^k * odd: a solution exists if c is a multiple of 2^k; there are then 2^k solutions modulo 2^width
        var k = BitOperations.TrailingZeroCount(a);
        if ((c & Mask(k)) != 0)
            return solutions;

        var reducedWidth = width - k;
        var x0 = unchecked((c >> k) * Inverse(a >> k, reducedWidth)) & Mask(reducedWidth);
        var count = k >= 62 ? ulong.MaxValue : 1UL << k;
        for (ulong j = 0; j < count && solutions.Count < maxSolutions; j++)
        {
            solutions.Add(unchecked(x0 + (j << reducedWidth)) & mask);
        }

        return solutions;
    }

    public static bool Compare(ComparisonOperator op, ulong left, ulong right, int width)
    {
        left &= Mask(width);
        right &= Mask(width);
        return op switch
        {
            ComparisonOperator.Equal => left == right,
            ComparisonOperator.NotEqual => left != right,
            ComparisonOperator.LessThan => ToSigned(left, width) < ToSigned(right, width),
            ComparisonOperator.LessThanOrEqual => ToSigned(left, width) <= ToSigned(right, width),
            ComparisonOperator.GreaterThan => ToSigned(left, width) > ToSigned(right, width),
            ComparisonOperator.GreaterThanOrEqual => ToSigned(left, width) >= ToSigned(right, width),
            ComparisonOperator.LessThanUnsigned => left < right,
            ComparisonOperator.LessThanOrEqualUnsigned => left <= right,
            ComparisonOperator.GreaterThanUnsigned => left > right,
            ComparisonOperator.GreaterThanOrEqualUnsigned => left >= right,
            _ => throw new ArgumentOutOfRangeException(nameof(op)),
        };
    }

    /// <summary>The operator that holds when <paramref name="op"/> does not.</summary>
    public static ComparisonOperator Negate(ComparisonOperator op) => op switch
    {
        ComparisonOperator.Equal => ComparisonOperator.NotEqual,
        ComparisonOperator.NotEqual => ComparisonOperator.Equal,
        ComparisonOperator.LessThan => ComparisonOperator.GreaterThanOrEqual,
        ComparisonOperator.LessThanOrEqual => ComparisonOperator.GreaterThan,
        ComparisonOperator.GreaterThan => ComparisonOperator.LessThanOrEqual,
        ComparisonOperator.GreaterThanOrEqual => ComparisonOperator.LessThan,
        ComparisonOperator.LessThanUnsigned => ComparisonOperator.GreaterThanOrEqualUnsigned,
        ComparisonOperator.LessThanOrEqualUnsigned => ComparisonOperator.GreaterThanUnsigned,
        ComparisonOperator.GreaterThanUnsigned => ComparisonOperator.LessThanOrEqualUnsigned,
        ComparisonOperator.GreaterThanOrEqualUnsigned => ComparisonOperator.LessThanUnsigned,
        _ => throw new ArgumentOutOfRangeException(nameof(op)),
    };

    /// <summary>The operator to use when the operands are swapped: <c>a op b</c> ⇔ <c>b Swap(op) a</c>.</summary>
    public static ComparisonOperator Swap(ComparisonOperator op) => op switch
    {
        ComparisonOperator.LessThan => ComparisonOperator.GreaterThan,
        ComparisonOperator.LessThanOrEqual => ComparisonOperator.GreaterThanOrEqual,
        ComparisonOperator.GreaterThan => ComparisonOperator.LessThan,
        ComparisonOperator.GreaterThanOrEqual => ComparisonOperator.LessThanOrEqual,
        ComparisonOperator.LessThanUnsigned => ComparisonOperator.GreaterThanUnsigned,
        ComparisonOperator.LessThanOrEqualUnsigned => ComparisonOperator.GreaterThanOrEqualUnsigned,
        ComparisonOperator.GreaterThanUnsigned => ComparisonOperator.LessThanUnsigned,
        ComparisonOperator.GreaterThanOrEqualUnsigned => ComparisonOperator.LessThanOrEqualUnsigned,
        _ => op,
    };

    public static ulong Evaluate(LinearTerm term, int width, SolverProblem problem, IReadOnlyDictionary<int, ulong> assignment)
    {
        if (term.IsConstant)
            return term.Constant & Mask(width);

        var variable = problem.GetVariable(term.VariableId!.Value);
        var value = Extend(assignment[variable.Id], variable.Width, width, term.SignExtend);
        return unchecked((term.Coefficient * value) + term.Constant) & Mask(width);
    }

    public static bool IsSatisfied(SolverConstraint constraint, SolverProblem problem, IReadOnlyDictionary<int, ulong> assignment)
    {
        ArgumentNullException.ThrowIfNull(constraint);
        return Compare(constraint.Operator, constraint.GetLeft(problem).Evaluate(assignment), constraint.GetRight(problem).Evaluate(assignment), constraint.Width);
    }

    public static string GetSymbol(ComparisonOperator op) => op switch
    {
        ComparisonOperator.Equal => "==",
        ComparisonOperator.NotEqual => "!=",
        ComparisonOperator.LessThan => "<",
        ComparisonOperator.LessThanOrEqual => "<=",
        ComparisonOperator.GreaterThan => ">",
        ComparisonOperator.GreaterThanOrEqual => ">=",
        ComparisonOperator.LessThanUnsigned => "<u",
        ComparisonOperator.LessThanOrEqualUnsigned => "<=u",
        ComparisonOperator.GreaterThanUnsigned => ">u",
        _ => ">=u",
    };

    /// <summary>Returns <see langword="true"/> if the value is in the range of the variable.</summary>
    public static bool IsInRange(SolverVariable variable, ulong value)
    {
        var signed = ToSigned(value, variable.Width);
        return (variable.Minimum is not { } min || signed >= min) && (variable.Maximum is not { } max || signed <= max);
    }
}
