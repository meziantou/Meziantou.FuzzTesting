using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Z3;

namespace Meziantou.FuzzTesting.Solver;

/// <summary>
/// Solves the problems with Z3 (<c>Microsoft.Z3</c>). The native library (<c>libz3</c>) is loaded from the path in
/// the <c>Z3_LIBRARY_PATH</c> environment variable, else from <c>runtimes/&lt;rid&gt;/native</c> next to this assembly
/// (shipped for Windows, macOS and Linux, x64 and arm64), else with the default probing of the runtime (deps.json).
/// </summary>
public sealed class Z3Solver : IConstraintSolver
{
    public const string LibraryPathVariable = "Z3_LIBRARY_PATH";

    private static readonly Lazy<string?> AvailabilityError = new(GetAvailabilityError);
    private static int s_resolverRegistered;

    // Deterministic: Z3 stops after this amount of work (its resource limit) per millisecond of the timeout, about the
    // same duration on a recent machine; the timeout, 10 times longer, only stops a problem that the limit doesn't
    private const uint ResourceLimitPerMillisecond = 5_000;
    private const int DeterministicTimeoutFactor = 10;

    private readonly bool _deterministic;

    private Z3Solver(bool deterministic) => _deterministic = deterministic;

    public string Name => "z3";

    /// <summary>Returns <see langword="true"/> if the native Z3 library can be loaded.</summary>
    public static bool IsAvailable(out string? error)
    {
        error = AvailabilityError.Value;
        return error is null;
    }

    public static Z3Solver Create() => Create(deterministic: false);

    /// <summary>
    /// <paramref name="deterministic"/>: Z3 stops after an amount of work (its <c>rlimit</c>) instead of at the timeout, so
    /// a problem has the same result on every run.
    /// </summary>
    public static Z3Solver Create(bool deterministic)
    {
        if (!IsAvailable(out var error))
            throw new SolverNotAvailableException("Z3 is not available: " + error);

        return new Z3Solver(deterministic);
    }

    public SolverResult Solve(SolverProblem problem, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(problem);

        using var context = new Context(new Dictionary<string, string>(StringComparer.Ordinal) { ["model"] = "true" });
        using var solver = context.MkSolver();
        var parameters = context.MkParams();
        var milliseconds = Math.Clamp(timeout.TotalMilliseconds, 1, uint.MaxValue / DeterministicTimeoutFactor);
        if (_deterministic)
        {
            parameters.Add("rlimit", (uint)Math.Min(milliseconds * ResourceLimitPerMillisecond, uint.MaxValue));
            milliseconds *= DeterministicTimeoutFactor;
        }

        parameters.Add("timeout", (uint)milliseconds);
        solver.Parameters = parameters;

        var variables = new Dictionary<int, BitVecExpr>();
        foreach (var variable in problem.Variables)
        {
            var expr = context.MkBVConst("v" + variable.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), (uint)variable.Width);
            variables[variable.Id] = expr;

            var wide = Resize(context, expr, variable.Width, 64, signExtend: true);
            if (variable.Minimum is { } min)
                solver.Assert(context.MkBVSGE(wide, context.MkBV(unchecked((ulong)min), 64)));

            if (variable.Maximum is { } max)
                solver.Assert(context.MkBVSLE(wide, context.MkBV(unchecked((ulong)max), 64)));
        }

        foreach (var constraint in problem.Constraints)
        {
            var left = ToExpression(context, variables, constraint.GetLeft(problem));
            var right = ToExpression(context, variables, constraint.GetRight(problem));
            solver.Assert(ToComparison(context, constraint.Operator, left, right));
        }

        cancellationToken.ThrowIfCancellationRequested();
        var status = solver.Check();
        if (status == Status.UNSATISFIABLE)
            return SolverResult.Unsatisfiable;

        if (status != Status.SATISFIABLE)
            return SolverResult.Unknown;

        var model = new Dictionary<int, ulong>();
        foreach (var variable in problem.Variables)
        {
            var value = (BitVecNum)solver.Model.Evaluate(variables[variable.Id], completion: true);
            model[variable.Id] = (ulong)(value.BigInteger & new BigInteger(BitVector.Mask(variable.Width)));
        }

        return new SolverResult(SolverStatus.Satisfiable, model);
    }

    private static BitVecExpr ToExpression(Context context, Dictionary<int, BitVecExpr> variables, SolverExpression expression)
    {
        switch (expression)
        {
            case VariableExpression variable:
                return variables[variable.VariableId];

            case ConstantExpression constant:
                return context.MkBV(constant.Value & BitVector.Mask(constant.Width), (uint)constant.Width);

            case UnaryExpression unary:
                var operand = ToExpression(context, variables, unary.Operand);
                return unary.Operator == UnaryOperator.Negate ? context.MkBVNeg(operand) : context.MkBVNot(operand);

            case BinaryExpression binary:
                var left = ToExpression(context, variables, binary.Left);
                var right = ToExpression(context, variables, binary.Right);
                return binary.Operator switch
                {
                    BinaryOperator.Add => context.MkBVAdd(left, right),
                    BinaryOperator.Subtract => context.MkBVSub(left, right),
                    BinaryOperator.Multiply => context.MkBVMul(left, right),
                    BinaryOperator.DivideSigned => context.MkBVSDiv(left, right),
                    BinaryOperator.DivideUnsigned => context.MkBVUDiv(left, right),
                    BinaryOperator.RemainderSigned => context.MkBVSRem(left, right),
                    BinaryOperator.RemainderUnsigned => context.MkBVURem(left, right),
                    BinaryOperator.And => context.MkBVAND(left, right),
                    BinaryOperator.Or => context.MkBVOR(left, right),
                    BinaryOperator.Xor => context.MkBVXOR(left, right),
                    BinaryOperator.ShiftLeft => context.MkBVSHL(left, right),
                    BinaryOperator.ShiftRightSigned => context.MkBVASHR(left, right),
                    _ => context.MkBVLSHR(left, right),
                };

            case ExtendExpression extend:
                return Resize(context, ToExpression(context, variables, extend.Operand), extend.Operand.Width, extend.TargetWidth, extend.Signed);

            case ConditionExpression condition:
                var comparison = ToComparison(context, condition.Operator, ToExpression(context, variables, condition.Left), ToExpression(context, variables, condition.Right));
                return (BitVecExpr)context.MkITE(comparison, context.MkBV(1, (uint)condition.Width), context.MkBV(0, (uint)condition.Width));

            default:
                throw new ArgumentException("Unsupported expression " + expression.GetType().Name, nameof(expression));
        }
    }

    private static BitVecExpr Resize(Context context, BitVecExpr expr, int fromWidth, int toWidth, bool signExtend)
    {
        if (toWidth == fromWidth)
            return expr;

        if (toWidth < fromWidth)
            return context.MkExtract((uint)toWidth - 1, 0, expr);

        return signExtend ? context.MkSignExt((uint)(toWidth - fromWidth), expr) : context.MkZeroExt((uint)(toWidth - fromWidth), expr);
    }

    private static BoolExpr ToComparison(Context context, ComparisonOperator op, BitVecExpr left, BitVecExpr right) => op switch
    {
        ComparisonOperator.Equal => context.MkEq(left, right),
        ComparisonOperator.NotEqual => context.MkNot(context.MkEq(left, right)),
        ComparisonOperator.LessThan => context.MkBVSLT(left, right),
        ComparisonOperator.LessThanOrEqual => context.MkBVSLE(left, right),
        ComparisonOperator.GreaterThan => context.MkBVSGT(left, right),
        ComparisonOperator.GreaterThanOrEqual => context.MkBVSGE(left, right),
        ComparisonOperator.LessThanUnsigned => context.MkBVULT(left, right),
        ComparisonOperator.LessThanOrEqualUnsigned => context.MkBVULE(left, right),
        ComparisonOperator.GreaterThanUnsigned => context.MkBVUGT(left, right),
        ComparisonOperator.GreaterThanOrEqualUnsigned => context.MkBVUGE(left, right),
        _ => throw new ArgumentOutOfRangeException(nameof(op)),
    };

    private static string? GetAvailabilityError()
    {
        // The methods that use Microsoft.Z3 types are not inlined: loading the assembly can fail when they are compiled
        try
        {
            RegisterResolver();
        }
        catch (Exception ex) when (ex is FileNotFoundException or FileLoadException or BadImageFormatException)
        {
            return $"the Microsoft.Z3 assembly can't be loaded ({FirstLine(ex.Message)})";
        }

        try
        {
            Probe();
            return null;
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException or TypeInitializationException)
        {
            var message = ex.InnerException?.Message ?? ex.Message;
            return $"the native library libz3 could not be loaded for {RuntimeInformation.RuntimeIdentifier} ({FirstLine(message)}). Set {LibraryPathVariable} to the path of libz3 {GetExpectedVersion()}.";
        }
    }

    private static string FirstLine(string message) => message.Split('\n')[0].Trim();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Probe()
    {
        using var context = new Context();
        using var expr = context.MkBV(1, 8);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string GetExpectedVersion() => typeof(Context).Assembly.GetName().Version?.ToString(3) ?? "";

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RegisterResolver()
    {
        if (Interlocked.Exchange(ref s_resolverRegistered, 1) != 0)
            return;

        NativeLibrary.SetDllImportResolver(typeof(Context).Assembly, Resolve);
    }

    private static IntPtr Resolve(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (!libraryName.Contains("z3", StringComparison.OrdinalIgnoreCase))
            return IntPtr.Zero;

        var path = Environment.GetEnvironmentVariable(LibraryPathVariable);
        if (!string.IsNullOrEmpty(path))
            return NativeLibrary.TryLoad(path, out var handle) ? handle : IntPtr.Zero;

        // The files copied by the build of Meziantou.FuzzTesting.Solver: deps.json doesn't list them for a project reference
        if (GetRuntimeIdentifier() is { } rid)
        {
            var fileName = OperatingSystem.IsWindows() ? "libz3.dll" : OperatingSystem.IsMacOS() ? "libz3.dylib" : "libz3.so";
            foreach (var directory in new[] { Path.GetDirectoryName(typeof(Z3Solver).Assembly.Location), AppContext.BaseDirectory })
            {
                if (string.IsNullOrEmpty(directory))
                    continue;

                var candidate = Path.Combine(directory, "runtimes", rid, "native", fileName);
                if (File.Exists(candidate) && NativeLibrary.TryLoad(candidate, out var handle))
                    return handle;
            }
        }

        return IntPtr.Zero;
    }

    private static string? GetRuntimeIdentifier()
    {
        var os = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : OperatingSystem.IsLinux() ? "linux" : null;
        var architecture = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => "x64",
            Architecture.Arm64 => "arm64",
            _ => null,
        };

        return os is null || architecture is null ? null : os + "-" + architecture;
    }
}

/// <summary>The requested solver can't be used on this machine.</summary>
public sealed class SolverNotAvailableException : Exception
{
    public SolverNotAvailableException()
    {
    }

    public SolverNotAvailableException(string message)
        : base(message)
    {
    }

    public SolverNotAvailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
