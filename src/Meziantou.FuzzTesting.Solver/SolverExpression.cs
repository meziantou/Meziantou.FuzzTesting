using System.Globalization;

namespace Meziantou.FuzzTesting.Solver;

public enum UnaryOperator
{
    Negate,
    Not,
}

public enum BinaryOperator
{
    Add,
    Subtract,
    Multiply,
    DivideSigned,
    DivideUnsigned,
    RemainderSigned,
    RemainderUnsigned,
    And,
    Or,
    Xor,
    ShiftLeft,
    ShiftRightSigned,
    ShiftRightUnsigned,
}

/// <summary>
/// A bit-vector expression of <see cref="Width"/> bits. The operands of unary and binary expressions have the width
/// of the expression. Division and shifts follow the SMT-LIB semantics (division by zero gives all ones for the
/// quotient and the dividend for the remainder; shifting by the width or more gives 0, or the sign for an arithmetic shift).
/// </summary>
public abstract record SolverExpression
{
    public abstract int Width { get; }

    /// <summary>Evaluates the expression. All its variables must be assigned.</summary>
    public abstract ulong Evaluate(IReadOnlyDictionary<int, ulong> assignment);

    /// <summary>Adds the ids of the variables of the expression to <paramref name="variables"/>.</summary>
    public abstract void CollectVariables(ISet<int> variables);

    public bool ContainsVariable(int id)
    {
        var variables = new HashSet<int>();
        CollectVariables(variables);
        return variables.Contains(id);
    }

    public static SolverExpression Variable(int id, int width) => new VariableExpression(id, width);

    public static SolverExpression Constant(ulong value, int width) => new ConstantExpression(value & BitVector.Mask(width), width);

    public static SolverExpression operator +(SolverExpression left, SolverExpression right) => new BinaryExpression(BinaryOperator.Add, left, right);

    public static SolverExpression operator -(SolverExpression left, SolverExpression right) => new BinaryExpression(BinaryOperator.Subtract, left, right);

    public static SolverExpression operator *(SolverExpression left, SolverExpression right) => new BinaryExpression(BinaryOperator.Multiply, left, right);

    public static SolverExpression operator ^(SolverExpression left, SolverExpression right) => new BinaryExpression(BinaryOperator.Xor, left, right);

    public static SolverExpression operator &(SolverExpression left, SolverExpression right) => new BinaryExpression(BinaryOperator.And, left, right);

    public static SolverExpression operator |(SolverExpression left, SolverExpression right) => new BinaryExpression(BinaryOperator.Or, left, right);

    /// <summary>Zero or sign extends (or truncates) the expression to <paramref name="width"/> bits.</summary>
    public SolverExpression Resize(int width, bool signed)
    {
        if (width == Width)
            return this;

        // Collapse the extension of an extension (e.g. a 7-bit character extended to 16, then 32 bits): the solvers see one variable
        if (this is ExtendExpression { Operand: var operand } inner && inner.TargetWidth > operand.Width && width >= operand.Width)
        {
            if (width < inner.TargetWidth)
                return operand.Resize(width, inner.Signed); // Truncation of the extension

            if (!inner.Signed || signed)
                return new ExtendExpression(operand, width, inner.Signed); // The upper bits are the same
        }

        return new ExtendExpression(this, width, signed);
    }
}

/// <summary>A variable of the problem.</summary>
public sealed record VariableExpression(int VariableId, int VariableWidth) : SolverExpression
{
    public override int Width => VariableWidth;

    public override ulong Evaluate(IReadOnlyDictionary<int, ulong> assignment) => assignment[VariableId] & BitVector.Mask(Width);

    public override void CollectVariables(ISet<int> variables) => variables.Add(VariableId);

    public override string ToString() => "v" + VariableId.ToString(CultureInfo.InvariantCulture);
}

public sealed record ConstantExpression(ulong Value, int ConstantWidth) : SolverExpression
{
    public override int Width => ConstantWidth;

    public override ulong Evaluate(IReadOnlyDictionary<int, ulong> assignment) => Value & BitVector.Mask(Width);

    public override void CollectVariables(ISet<int> variables)
    {
    }

    public override string ToString()
    {
        var signed = BitVector.ToSigned(Value, Width);
        return signed is >= -1024 and <= 1024 ? signed.ToString(CultureInfo.InvariantCulture) : "0x" + Value.ToString("X", CultureInfo.InvariantCulture);
    }
}

public sealed record UnaryExpression(UnaryOperator Operator, SolverExpression Operand) : SolverExpression
{
    public override int Width => Operand.Width;

    public override ulong Evaluate(IReadOnlyDictionary<int, ulong> assignment)
    {
        var value = Operand.Evaluate(assignment);
        return (Operator == UnaryOperator.Negate ? unchecked(0 - value) : ~value) & BitVector.Mask(Width);
    }

    public override void CollectVariables(ISet<int> variables) => Operand.CollectVariables(variables);

    public override string ToString() => (Operator == UnaryOperator.Negate ? "-" : "~") + Operand;
}

public sealed record BinaryExpression(BinaryOperator Operator, SolverExpression Left, SolverExpression Right) : SolverExpression
{
    public override int Width => Left.Width;

    public override ulong Evaluate(IReadOnlyDictionary<int, ulong> assignment) => Apply(Operator, Left.Evaluate(assignment), Right.Evaluate(assignment), Width);

    public override void CollectVariables(ISet<int> variables)
    {
        Left.CollectVariables(variables);
        Right.CollectVariables(variables);
    }

    public override string ToString() => "(" + Left + " " + GetSymbol(Operator) + " " + Right + ")";

    public static ulong Apply(BinaryOperator op, ulong left, ulong right, int width)
    {
        var mask = BitVector.Mask(width);
        left &= mask;
        right &= mask;
        var result = op switch
        {
            BinaryOperator.Add => unchecked(left + right),
            BinaryOperator.Subtract => unchecked(left - right),
            BinaryOperator.Multiply => unchecked(left * right),
            BinaryOperator.DivideUnsigned => right == 0 ? mask : left / right,
            BinaryOperator.RemainderUnsigned => right == 0 ? left : left % right,
            BinaryOperator.DivideSigned => DivideSigned(left, right, width),
            BinaryOperator.RemainderSigned => RemainderSigned(left, right, width),
            BinaryOperator.And => left & right,
            BinaryOperator.Or => left | right,
            BinaryOperator.Xor => left ^ right,
            BinaryOperator.ShiftLeft => right >= (ulong)width ? 0 : left << (int)right,
            BinaryOperator.ShiftRightUnsigned => right >= (ulong)width ? 0 : left >> (int)right,
            BinaryOperator.ShiftRightSigned => BitVector.FromSigned(BitVector.ToSigned(left, width) >> (int)Math.Min(right, (ulong)width - 1), width),
            _ => throw new ArgumentOutOfRangeException(nameof(op)),
        };

        return result & mask;
    }

    private static ulong DivideSigned(ulong left, ulong right, int width)
    {
        var a = BitVector.ToSigned(left, width);
        var b = BitVector.ToSigned(right, width);
        if (b == 0)
            return a < 0 ? 1 : BitVector.Mask(width);

        if (b == -1)
            return BitVector.FromSigned(unchecked(0 - a), width); // Also handles MinValue / -1 (wraps)

        return BitVector.FromSigned(a / b, width);
    }

    private static ulong RemainderSigned(ulong left, ulong right, int width)
    {
        var a = BitVector.ToSigned(left, width);
        var b = BitVector.ToSigned(right, width);
        if (b == 0)
            return left;

        if (b == -1)
            return 0;

        return BitVector.FromSigned(a % b, width);
    }

    private static string GetSymbol(BinaryOperator op) => op switch
    {
        BinaryOperator.Add => "+",
        BinaryOperator.Subtract => "-",
        BinaryOperator.Multiply => "*",
        BinaryOperator.DivideSigned => "/s",
        BinaryOperator.DivideUnsigned => "/u",
        BinaryOperator.RemainderSigned => "%s",
        BinaryOperator.RemainderUnsigned => "%u",
        BinaryOperator.And => "&",
        BinaryOperator.Or => "|",
        BinaryOperator.Xor => "^",
        BinaryOperator.ShiftLeft => "<<",
        BinaryOperator.ShiftRightSigned => ">>s",
        _ => ">>u",
    };
}

/// <summary>Sign or zero extension of <see cref="Operand"/> to <see cref="TargetWidth"/> bits, or truncation when it is narrower.</summary>
public sealed record ExtendExpression(SolverExpression Operand, int TargetWidth, bool Signed) : SolverExpression
{
    public override int Width => TargetWidth;

    public override ulong Evaluate(IReadOnlyDictionary<int, ulong> assignment) => BitVector.Extend(Operand.Evaluate(assignment), Operand.Width, TargetWidth, Signed);

    public override void CollectVariables(ISet<int> variables) => Operand.CollectVariables(variables);

    public override string ToString()
    {
        var name = TargetWidth < Operand.Width ? "trunc" : Signed ? "sext" : "zext";
        return name + TargetWidth.ToString(CultureInfo.InvariantCulture) + "(" + Operand + ")";
    }
}

/// <summary>1 when <c>Left Operator Right</c> holds, otherwise 0, on <see cref="ResultWidth"/> bits.</summary>
public sealed record ConditionExpression(ComparisonOperator Operator, SolverExpression Left, SolverExpression Right, int ResultWidth) : SolverExpression
{
    public override int Width => ResultWidth;

    public override ulong Evaluate(IReadOnlyDictionary<int, ulong> assignment) => BitVector.Compare(Operator, Left.Evaluate(assignment), Right.Evaluate(assignment), Left.Width) ? 1UL : 0UL;

    public override void CollectVariables(ISet<int> variables)
    {
        Left.CollectVariables(variables);
        Right.CollectVariables(variables);
    }

    public override string ToString() => "(" + Left + " " + BitVector.GetSymbol(Operator) + " " + Right + ")";
}
