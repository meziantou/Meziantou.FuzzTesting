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
