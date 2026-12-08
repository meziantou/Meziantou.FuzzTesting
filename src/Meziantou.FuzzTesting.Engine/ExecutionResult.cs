namespace Meziantou.FuzzTesting.Engine;

public enum ExecutionStatus
{
    /// <summary>The target returned normally (or threw an ignored exception).</summary>
    Success,

    /// <summary>The input crashed the target, see <see cref="ExecutionResult.Crash"/>.</summary>
    Crash,

    /// <summary>
    /// The custom mutator failed (exception, invalid size, or it killed the process), see
    /// <see cref="ExecutionResult.MutatorError"/>. The target didn't run.
    /// </summary>
    MutatorError,
}

public enum CrashKind
{
    /// <summary>The target threw an exception.</summary>
    Exception,

    /// <summary>An exception on another thread terminated the process.</summary>
    UnhandledException,

    /// <summary>The execution took longer than the timeout.</summary>
    Timeout,

    StackOverflow,

    /// <summary>The process ran out of memory or went over the memory limit.</summary>
    OutOfMemory,

    /// <summary>One execution allocated more than the malloc limit.</summary>
    LargeAllocation,

    /// <summary><see cref="Environment.FailFast(string)"/> was called.</summary>
    FailFast,

    /// <summary>Access violation / segmentation fault.</summary>
    AccessViolation,

    /// <summary>The process exited during the execution (e.g. <see cref="Environment.Exit(int)"/>).</summary>
    UnexpectedExit,
}

public static class CrashKindExtensions
{
    /// <summary>Short name used in crash file names.</summary>
    public static string ToFileName(this CrashKind kind) => kind switch
    {
        CrashKind.Exception => "exception",
        CrashKind.UnhandledException => "unhandled-exception",
        CrashKind.Timeout => "timeout",
        CrashKind.StackOverflow => "stackoverflow",
        CrashKind.OutOfMemory => "oom",
        CrashKind.LargeAllocation => "large-alloc",
        CrashKind.FailFast => "failfast",
        CrashKind.AccessViolation => "access-violation",
        CrashKind.UnexpectedExit => "exit",
        _ => "crash",
    };
}

public sealed class CrashInfo
{
    public required CrashKind Kind { get; init; }

    public string? ExceptionType { get; init; }

    public string? Message { get; init; }

    /// <summary>The exception (type, message, stack trace) or the stack printed by the runtime.</summary>
    public string? StackTrace { get; init; }

    /// <summary>The frames used to deduplicate the crash (normalized, recursion folded).</summary>
    public IReadOnlyList<string> Frames { get; init; } = [];

    public int? ExitCode { get; init; }

    /// <summary>What the agent wrote on the standard error during the execution.</summary>
    public string? Output { get; init; }

    /// <summary>Identifies crashes with the same cause: same kind, exception type and top frames.</summary>
    public required string Hash { get; init; }

    public override string ToString() => $"{Kind.ToFileName()}-{Hash}: {ExceptionType} {Message}".TrimEnd();
}

public sealed class ExecutionResult
{
    public required ExecutionStatus Status { get; init; }

    public TimeSpan Duration { get; init; }

    public long AllocatedBytes { get; init; }

    public CrashInfo? Crash { get; init; }

    /// <summary>The target threw an exception listed in <see cref="FuzzTargetAttribute.IgnoredExceptions"/>.</summary>
    public bool IgnoredException { get; init; }

    /// <summary>The error of the custom mutator, when <see cref="Status"/> is <see cref="ExecutionStatus.MutatorError"/>.</summary>
    public string? MutatorError { get; init; }

    public bool IsCrash => Status == ExecutionStatus.Crash;
}
