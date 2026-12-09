namespace Meziantou.FuzzTesting.Solver;

public enum SolverKind
{
    /// <summary>The built-in solver, then Z3 when it is available and the built-in solver found nothing.</summary>
    Auto,

    /// <summary>The built-in solver only.</summary>
    BuiltIn,

    /// <summary>Z3 only; fails if the native library is not available.</summary>
    Z3,
}

public static class ConstraintSolvers
{
    /// <summary>
    /// Creates a solver. <paramref name="warning"/> is set when Z3 can't be used in <see cref="SolverKind.Auto"/> mode.
    /// <paramref name="deterministic"/>: the solvers stop after an amount of work instead of a time, so a problem has the
    /// same result on every run (see <see cref="BuiltInSolver(bool)"/> and <see cref="Z3Solver.Create(bool)"/>).
    /// </summary>
    public static IConstraintSolver Create(SolverKind kind, out string? warning, bool deterministic = false)
    {
        warning = null;
        switch (kind)
        {
            case SolverKind.BuiltIn:
                return new BuiltInSolver(deterministic);

            case SolverKind.Z3:
                return Z3Solver.Create(deterministic);

            default:
                if (Z3Solver.IsAvailable(out var error))
                    return new FallbackSolver(new BuiltInSolver(deterministic), Z3Solver.Create(deterministic));

                warning = "Z3 is not available, using the built-in solver: " + error;
                return new BuiltInSolver(deterministic);
        }
    }

    /// <summary>Tries the solvers in order until one finds a solution or proves there is none.</summary>
    private sealed class FallbackSolver(params IConstraintSolver[] solvers) : IConstraintSolver
    {
        public string Name => string.Join('+', solvers.Select(s => s.Name));

        public SolverResult Solve(SolverProblem problem, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            var result = SolverResult.Unknown;
            foreach (var solver in solvers)
            {
                result = solver.Solve(problem, timeout, cancellationToken);
                if (result.Status != SolverStatus.Unknown)
                    return result;
            }

            return result;
        }
    }
}
