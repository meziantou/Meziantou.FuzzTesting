using Meziantou.FuzzTesting.Solver;

namespace Meziantou.FuzzTesting.Tests;

public sealed class BitVectorTests
{
    [Theory]
    [InlineData(3UL, 32)]
    [InlineData(7UL, 64)]
    [InlineData(0xFFFFFFFFFFFFFFFFUL, 64)]
    [InlineData(0x12345679UL, 32)]
    [InlineData(5UL, 8)]
    public void Inverse(ulong value, int width)
    {
        var inverse = BitVector.Inverse(value, width);
        Assert.Equal(1UL, unchecked(value * inverse) & BitVector.Mask(width));
    }

    [Fact]
    public void Inverse_EvenValue_Throws() => Assert.Throws<ArgumentException>(() => BitVector.Inverse(4, 32));

    [Fact]
    public void SolveLinear_OddCoefficient_HasOneSolution()
    {
        var solution = Assert.Single(BitVector.SolveLinear(3, 7, 0x12345678, 32));
        Assert.Equal(0x12345678UL, unchecked((3 * solution) + 7) & 0xFFFFFFFF);
    }

    [Fact]
    public void SolveLinear_EvenCoefficient_HasSeveralSolutions()
    {
        // 4x == 8 (mod 256): x = 2, 66, 130, 194
        var solutions = BitVector.SolveLinear(4, 0, 8, 8);
        Assert.Equal([2UL, 66, 130, 194], solutions);
    }

    [Fact]
    public void SolveLinear_NoSolution()
    {
        // 2x is always even
        Assert.Empty(BitVector.SolveLinear(2, 0, 3, 32));

        // 0x + 1 == 2
        Assert.Empty(BitVector.SolveLinear(0, 1, 2, 32));
    }

    [Fact]
    public void SolveLinear_WrapsAround()
    {
        // 5x - 3 == 1000003 with 32-bit wrap-around
        var solution = Assert.Single(BitVector.SolveLinear(5, unchecked((ulong)-3), 1_000_003, 32));
        Assert.Equal(1_000_003, unchecked((5 * (int)solution) - 3));
    }

    [Theory]
    [InlineData(0xFFUL, 8, 32, true, 0xFFFFFFFFUL)]
    [InlineData(0xFFUL, 8, 32, false, 0xFFUL)]
    [InlineData(0x7FUL, 8, 64, true, 0x7FUL)]
    [InlineData(0x1234UL, 16, 8, true, 0x34UL)]
    public void Extend(ulong value, int from, int to, bool signed, ulong expected) => Assert.Equal(expected, BitVector.Extend(value, from, to, signed));

    [Fact]
    public void Compare_SignedAndUnsigned()
    {
        Assert.True(BitVector.Compare(ComparisonOperator.LessThan, 0xFFFFFFFF, 1, 32)); // -1 < 1
        Assert.False(BitVector.Compare(ComparisonOperator.LessThanUnsigned, 0xFFFFFFFF, 1, 32));
        Assert.True(BitVector.Compare(ComparisonOperator.Equal, 0x1_0000_0005, 5, 32)); // Only the low bits are compared
    }

    [Fact]
    public void Negate_And_Swap()
    {
        foreach (var op in Enum.GetValues<ComparisonOperator>())
        {
            foreach (var (left, right) in new (ulong, ulong)[] { (1, 2), (2, 1), (3, 3), (0xFFFFFFFF, 1) })
            {
                Assert.NotEqual(BitVector.Compare(op, left, right, 32), BitVector.Compare(BitVector.Negate(op), left, right, 32));
                Assert.Equal(BitVector.Compare(op, left, right, 32), BitVector.Compare(BitVector.Swap(op), right, left, 32));
            }
        }
    }
}

public sealed class ConstraintSolverTests
{
    public static TheoryData<string> Solvers => ["built-in", "z3"];

    private static IConstraintSolver CreateSolver(string name)
    {
        if (name == "z3")
        {
            Assert.SkipUnless(Z3Solver.IsAvailable(out var error), "Z3 is not available: " + error);
            return Z3Solver.Create();
        }

        return new BuiltInSolver();
    }

    private static SolverResult Solve(string solverName, SolverProblem problem)
    {
        var result = CreateSolver(solverName).Solve(problem, TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        if (result.Status == SolverStatus.Satisfiable)
        {
            // The model must satisfy all the constraints
            Assert.NotNull(result.Model);
            Assert.All(problem.Constraints, c => Assert.True(BitVector.IsSatisfied(c, problem, result.Model!), c.ToString()));
            Assert.All(problem.Variables, v => Assert.True(BitVector.IsInRange(v, result.Model![v.Id])));
        }

        return result;
    }

    [Theory]
    [MemberData(nameof(Solvers))]
    public void Affine_Equality(string solver)
    {
        // x * 3 + 7 == 0x12345678
        var problem = new SolverProblem();
        problem.Variables.Add(new SolverVariable(0, 32));
        problem.Constraints.Add(new SolverConstraint(ComparisonOperator.Equal, 32, new LinearTerm(0, 3, 7), LinearTerm.FromConstant(0x12345678)));
        Assert.Equal(SolverStatus.Satisfiable, Solve(solver, problem).Status);
    }

    [Theory]
    [MemberData(nameof(Solvers))]
    public void TwoVariables_WithPath(string solver)
    {
        // x * 3 + 7 == 0x12345678 (path), y > x (target)
        var problem = new SolverProblem();
        problem.Variables.Add(new SolverVariable(0, 32));
        problem.Variables.Add(new SolverVariable(1, 32));
        problem.Constraints.Add(new SolverConstraint(ComparisonOperator.GreaterThan, 32, LinearTerm.FromVariable(1), LinearTerm.FromVariable(0)));
        problem.Constraints.Add(new SolverConstraint(ComparisonOperator.Equal, 32, new LinearTerm(0, 3, 7), LinearTerm.FromConstant(0x12345678)));
        var result = Solve(solver, problem);
        Assert.Equal(SolverStatus.Satisfiable, result.Status);
    }

    [Theory]
    [MemberData(nameof(Solvers))]
    public void Variable_ExtendedToWiderComparison(string solver)
    {
        // (long)x + 0x1_0000_0000 == 7 * y + 1 with x: int, y: long; x is fixed to -5 by the path
        var problem = new SolverProblem();
        problem.Variables.Add(new SolverVariable(0, 32));
        problem.Variables.Add(new SolverVariable(1, 64));
        problem.Constraints.Add(new SolverConstraint(ComparisonOperator.Equal, 64, new LinearTerm(1, 7, 1, SignExtend: true), new LinearTerm(0, 1, 0x1_0000_0000, SignExtend: true)));
        problem.Constraints.Add(new SolverConstraint(ComparisonOperator.Equal, 32, LinearTerm.FromVariable(0), LinearTerm.FromConstant(unchecked((uint)-5))));
        var result = Solve(solver, problem);
        Assert.Equal(SolverStatus.Satisfiable, result.Status);
        Assert.Equal(unchecked((uint)-5), result.Model![0]);
    }

    [Theory]
    [MemberData(nameof(Solvers))]
    public void Ranges_AreRespected(string solver)
    {
        // 10 <= x <= 20 and x * 2 > 30 (unsigned)
        var problem = new SolverProblem();
        problem.Variables.Add(new SolverVariable(0, 64) { Minimum = 10, Maximum = 20, CurrentValue = 10 });
        problem.Constraints.Add(new SolverConstraint(ComparisonOperator.GreaterThanUnsigned, 64, new LinearTerm(0, 2, 0), LinearTerm.FromConstant(30)));
        var result = Solve(solver, problem);
        Assert.Equal(SolverStatus.Satisfiable, result.Status);
        Assert.InRange(result.Model![0], 16UL, 20UL);
    }

    [Theory]
    [MemberData(nameof(Solvers))]
    public void Inequalities_Signed(string solver)
    {
        // x < -1000 and x > -1010 (target and path)
        var problem = new SolverProblem();
        problem.Variables.Add(new SolverVariable(0, 32) { CurrentValue = 5 });
        problem.Constraints.Add(new SolverConstraint(ComparisonOperator.LessThan, 32, LinearTerm.FromVariable(0), LinearTerm.FromConstant(unchecked((uint)-1000))));
        problem.Constraints.Add(new SolverConstraint(ComparisonOperator.GreaterThan, 32, LinearTerm.FromVariable(0), LinearTerm.FromConstant(unchecked((uint)-1010))));
        var result = Solve(solver, problem);
        Assert.Equal(SolverStatus.Satisfiable, result.Status);
        Assert.InRange(BitVector.ToSigned(result.Model![0], 32), -1009, -1001);
    }

    [Theory]
    [MemberData(nameof(Solvers))]
    public void NoSolution_IsUnsatisfiable(string solver)
    {
        // x * 2 == 3
        var problem = new SolverProblem();
        problem.Variables.Add(new SolverVariable(0, 32));
        problem.Constraints.Add(new SolverConstraint(ComparisonOperator.Equal, 32, new LinearTerm(0, 2, 0), LinearTerm.FromConstant(3)));
        Assert.Equal(SolverStatus.Unsatisfiable, Solve(solver, problem).Status);
    }

    [Fact]
    public void BuiltIn_ContradictoryInequalities_IsNotSatisfiable()
    {
        // x < 5 and x > 10: the built-in solver can't prove it, but must not return a wrong model
        var problem = new SolverProblem();
        problem.Variables.Add(new SolverVariable(0, 32));
        problem.Constraints.Add(new SolverConstraint(ComparisonOperator.LessThan, 32, LinearTerm.FromVariable(0), LinearTerm.FromConstant(5)));
        problem.Constraints.Add(new SolverConstraint(ComparisonOperator.GreaterThan, 32, LinearTerm.FromVariable(0), LinearTerm.FromConstant(10)));
        Assert.NotEqual(SolverStatus.Satisfiable, Solve("built-in", problem).Status);
    }

    [Fact]
    public void BuiltIn_ConstantConstraint_False_IsUnsatisfiable()
    {
        var problem = new SolverProblem();
        problem.Constraints.Add(new SolverConstraint(ComparisonOperator.Equal, 32, LinearTerm.FromConstant(1), LinearTerm.FromConstant(2)));
        Assert.Equal(SolverStatus.Unsatisfiable, Solve("built-in", problem).Status);
    }

    [Fact]
    public void Factory_Auto_FallsBackToBuiltIn()
    {
        var solver = ConstraintSolvers.Create(SolverKind.Auto, out var warning);
        if (Z3Solver.IsAvailable(out _))
        {
            Assert.Null(warning);
            Assert.Equal("built-in+z3", solver.Name);
        }
        else
        {
            Assert.NotNull(warning);
            Assert.Contains("Z3 is not available", warning, StringComparison.Ordinal);
            Assert.Equal("built-in", solver.Name);
        }

        Assert.Equal("built-in", ConstraintSolvers.Create(SolverKind.BuiltIn, out _).Name);
    }

    [Fact]
    public void Factory_Z3_ThrowsWhenNotAvailable()
    {
        Assert.SkipWhen(Z3Solver.IsAvailable(out _), "Z3 is available");
        Assert.Throws<SolverNotAvailableException>(() => ConstraintSolvers.Create(SolverKind.Z3, out _));
    }
}

public sealed class ExpressionSolverTests
{
    public static TheoryData<string> Solvers => ["built-in", "z3"];

    private static readonly SolverExpression X = SolverExpression.Variable(0, 32);
    private static readonly SolverExpression Y = SolverExpression.Variable(1, 32);

    private static SolverExpression C(ulong value, int width = 32) => SolverExpression.Constant(value, width);

    private static IConstraintSolver CreateSolver(string name)
    {
        if (name == "z3")
        {
            Assert.SkipUnless(Z3Solver.IsAvailable(out var error), "Z3 is not available: " + error);
            return Z3Solver.Create();
        }

        return new BuiltInSolver();
    }

    private static IReadOnlyDictionary<int, ulong> AssertSolved(string solverName, SolverProblem problem)
    {
        var result = CreateSolver(solverName).Solve(problem, TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(SolverStatus.Satisfiable, result.Status);
        Assert.All(problem.Constraints, c => Assert.True(BitVector.IsSatisfied(c, problem, result.Model!), c.ToString()));
        Assert.All(problem.Variables, v => Assert.True(BitVector.IsInRange(v, result.Model![v.Id])));
        return result.Model!;
    }

    private static SolverProblem Problem(int variableCount, int width = 32, params SolverConstraint[] constraints)
    {
        var problem = new SolverProblem();
        for (var i = 0; i < variableCount; i++)
            problem.Variables.Add(new SolverVariable(i, width));

        problem.Constraints.AddRange(constraints);
        return problem;
    }

    [Fact]
    public void Expression_Evaluate()
    {
        var values = new Dictionary<int, ulong> { [0] = 0xFFFFFFFF, [1] = 3 };
        Assert.Equal(2UL, (X + Y).Evaluate(values) - 0); // -1 + 3
        Assert.Equal(0xFFFFFFFFUL, new BinaryExpression(BinaryOperator.DivideUnsigned, Y, C(0)).Evaluate(values));
        Assert.Equal(3UL, new BinaryExpression(BinaryOperator.RemainderUnsigned, Y, C(0)).Evaluate(values));
        Assert.Equal(0xFFFFFFFFUL, new BinaryExpression(BinaryOperator.ShiftRightSigned, X, C(40)).Evaluate(values));
        Assert.Equal(0UL, new BinaryExpression(BinaryOperator.ShiftLeft, Y, C(32)).Evaluate(values));
        Assert.Equal(0xFFFFFFFFFFFFFFFFUL, X.Resize(64, signed: true).Evaluate(values));
        Assert.Equal(0xFFFFFFFFUL, X.Resize(64, signed: false).Evaluate(values));
        Assert.Equal(0xFFUL, X.Resize(8, signed: false).Evaluate(values));
        Assert.Equal(1UL, new ConditionExpression(ComparisonOperator.LessThan, X, Y, 32).Evaluate(values));
        Assert.Equal(0UL, new ConditionExpression(ComparisonOperator.LessThanUnsigned, X, Y, 32).Evaluate(values));
        Assert.Equal("((v0 + v1) == 0x2222221)", "(" + new SolverConstraint(ComparisonOperator.Equal, X + Y, C(0x2222221)) + ")");
    }

    [Fact]
    public void Constraint_DifferentWidths_Throws()
    {
        Assert.Throws<ArgumentException>(() => new SolverConstraint(ComparisonOperator.Equal, X, C(1, 64)));
    }

    [Theory]
    [MemberData(nameof(Solvers))]
    public void CoupledLinearEquations(string solver)
    {
        // a + b == 0x2222221 && a - b == 0x2468AD: needs both equations at once
        var model = AssertSolved(solver, Problem(2, 32,
            new SolverConstraint(ComparisonOperator.Equal, X - Y, C(0x2468AD)),
            new SolverConstraint(ComparisonOperator.Equal, X + Y, C(0x2222221))));
        Assert.Equal(0x2222221UL, (model[0] + model[1]) & 0xFFFFFFFF);
    }

    [Theory]
    [MemberData(nameof(Solvers))]
    public void ThreeEquations(string solver)
    {
        var z = SolverExpression.Variable(2, 32);
        AssertSolved(solver, Problem(3, 32,
            new SolverConstraint(ComparisonOperator.Equal, X + Y + z, C(600)),
            new SolverConstraint(ComparisonOperator.Equal, X - Y + (C(3) * z), C(1000)),
            new SolverConstraint(ComparisonOperator.Equal, (C(5) * X) + Y, C(800))));
    }

    [Theory]
    [MemberData(nameof(Solvers))]
    public void XorShift(string solver)
    {
        // ((x ^ 0x5555) << 3) + 1 == 0x12341
        var expression = new BinaryExpression(BinaryOperator.ShiftLeft, X ^ C(0x5555), C(3)) + C(1);
        AssertSolved(solver, Problem(1, 32, new SolverConstraint(ComparisonOperator.Equal, expression, C(0x12341))));
    }

    [Theory]
    [MemberData(nameof(Solvers))]
    public void MaskAndShiftRight(string solver)
    {
        // (x >> 8) & 0xFF == 0x41 && x & 0xFF == 0x42
        AssertSolved(solver, Problem(1, 32,
            new SolverConstraint(ComparisonOperator.Equal, new BinaryExpression(BinaryOperator.ShiftRightUnsigned, X, C(8)) & C(0xFF), C(0x41)),
            new SolverConstraint(ComparisonOperator.Equal, X & C(0xFF), C(0x42))));
    }

    [Theory]
    [MemberData(nameof(Solvers))]
    public void BytesOfALittleEndianValue(string solver)
    {
        // zext(b0) | zext(b1) << 8 == 0x4142, then as a sum
        var b0 = SolverExpression.Variable(0, 8).Resize(32, signed: false);
        var b1 = SolverExpression.Variable(1, 8).Resize(32, signed: false);
        var model = AssertSolved(solver, Problem(2, 8, new SolverConstraint(ComparisonOperator.Equal, b0 + (C(256) * b1), C(0x4142))));
        Assert.Equal(0x42UL, model[0]);
        Assert.Equal(0x41UL, model[1]);
    }

    [Theory]
    [MemberData(nameof(Solvers))]
    public void ConditionValue(string solver)
    {
        // ((x == 5) ? 1 : 0) == 0 && x >u 3 && x <u 7: x is 4 or 6
        var model = AssertSolved(solver, Problem(1, 32,
            new SolverConstraint(ComparisonOperator.Equal, new ConditionExpression(ComparisonOperator.Equal, X, C(5), 32), C(0)),
            new SolverConstraint(ComparisonOperator.GreaterThanUnsigned, X, C(3)),
            new SolverConstraint(ComparisonOperator.LessThanUnsigned, X, C(7))));
        Assert.Contains(model[0], new ulong[] { 4, 6 });
    }

    [Theory]
    [MemberData(nameof(Solvers))]
    public void ExtensionAndTruncation(string solver)
    {
        // (long)x * 1000 > 5_000_000_000 && (short)x == -2 (as int)
        var wide = C(1000, 64) * X.Resize(64, signed: true);
        var low = X.Resize(16, signed: false).Resize(32, signed: true);
        AssertSolved(solver, Problem(1, 32,
            new SolverConstraint(ComparisonOperator.GreaterThan, wide, C(5_000_000_000, 64)),
            new SolverConstraint(ComparisonOperator.Equal, low, C(unchecked((uint)-2)))));
    }

    [Theory]
    [MemberData(nameof(Solvers))]
    public void DivisionAndRemainder(string solver)
    {
        // x /u 10 == 1234 && x %u 10 == 7
        var model = AssertSolved(solver, Problem(1, 32,
            new SolverConstraint(ComparisonOperator.Equal, new BinaryExpression(BinaryOperator.DivideUnsigned, X, C(10)), C(1234)),
            new SolverConstraint(ComparisonOperator.Equal, new BinaryExpression(BinaryOperator.RemainderUnsigned, X, C(10)), C(7))));
        Assert.Equal(12347UL, model[0]);
    }

    [Fact]
    public void Contradiction_IsUnsatisfiable()
    {
        // x + y == 1 && x + y == 2
        var result = new BuiltInSolver().Solve(Problem(2, 32,
            new SolverConstraint(ComparisonOperator.Equal, X + Y, C(1)),
            new SolverConstraint(ComparisonOperator.Equal, X + Y, C(2))), TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(SolverStatus.Unsatisfiable, result.Status);
    }

    [Fact]
    public void LinearConstraint_ToExpression()
    {
        var problem = Problem(1, 16);
        var constraint = new SolverConstraint(ComparisonOperator.Equal, 32, new LinearTerm(0, 3, 7, SignExtend: true), LinearTerm.FromConstant(1));
        Assert.Equal("((3 * sext32(v0)) + 7)", constraint.GetLeft(problem).ToString());
        Assert.Equal("1", constraint.GetRight(problem).ToString());
        Assert.Equal(ComparisonOperator.NotEqual, constraint.Negate().Operator);
    }
}
