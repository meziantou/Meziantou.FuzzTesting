using System.Diagnostics;
using Meziantou.FuzzTesting.Agent;

namespace Meziantou.FuzzTesting.Core;

/// <summary>
/// Remembers the first assertion that fails during an execution of a fuzz target (see <see cref="ThrowingTraceListener"/>), so
/// that it is reported even when the code under test catches the exception the assertion throws.
/// </summary>
/// <remarks>
/// The scope flows with the execution context: it gets the failures of the tasks and threads started by the execution, and
/// several executions can run at the same time (xUnit tests). An assertion that fails after the end of its execution (a task
/// that is still running) is recorded in the scope of that execution: the next one doesn't report it. A thread started before
/// the execution, or without the execution context, has no scope of this execution: its failure is only the exception it throws.
/// </remarks>
public sealed class AssertionScope
{
    private static readonly AsyncLocal<AssertionScope?> CurrentScope = new();

    private Assertion? _failure;

    private AssertionScope()
    {
    }

    internal static AssertionScope? Current => CurrentScope.Value;

    /// <summary>The first assertion that failed in the scope.</summary>
    public DebugAssertException? Failure => Volatile.Read(ref _failure)?.Exception;

    /// <summary>Starts a scope on the current thread, in place of the one of the previous execution.</summary>
    public static AssertionScope Start()
    {
        var scope = new AssertionScope();
        CurrentScope.Value = scope;
        return scope;
    }

    /// <summary>Ends the scope of the current thread.</summary>
    public static void End() => CurrentScope.Value = null;

    /// <summary>
    /// Returns the exception to report for an execution: the first assertion that failed, even if the target then threw another
    /// exception or none, otherwise the exception the target threw. An assertion the target ignores
    /// (<see cref="FuzzTargetAttribute.IgnoredExceptions"/> contains a base type such as <see cref="Exception"/>) is not reported.
    /// </summary>
    public Exception? GetReportedException(FuzzTargetDescriptor target, Exception? exception)
    {
        ArgumentNullException.ThrowIfNull(target);
        var failure = Volatile.Read(ref _failure);
        if (failure is null || ReferenceEquals(failure.Exception, exception) || target.IsIgnoredException(failure.Exception))
            return exception;

        // The code under test caught the exception: its stack trace ends at the method that caught it (or is not complete yet,
        // on another thread). The stack of the assertion goes down to the target, so the frames that identify the crash are the
        // same whether or not it is caught.
        return new DebugAssertException(failure.Exception.Message, failure.StackTrace.ToString());
    }

    internal void Record(DebugAssertException exception, StackTrace stackTrace) => Interlocked.CompareExchange(ref _failure, new Assertion(exception, stackTrace), comparand: null);

    private sealed record Assertion(DebugAssertException Exception, StackTrace StackTrace);
}
