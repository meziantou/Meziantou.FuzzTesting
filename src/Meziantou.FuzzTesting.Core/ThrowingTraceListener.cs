using System.Diagnostics;
using Meziantou.FuzzTesting.Core;

// The namespace of the agent, where these types were first defined: the name of the exception is part of the crash
// reports and of their signatures
namespace Meziantou.FuzzTesting.Agent;

/// <summary>
/// Turns <c>Debug.Assert</c> and <c>Trace.Assert</c> failures into exceptions instead of terminating the process, and records
/// them in the current <see cref="AssertionScope"/>: the code under test may catch the exception.
/// </summary>
public sealed class ThrowingTraceListener : TraceListener
{
    private static readonly Lock InstallLock = new();
    private static readonly ThrowingTraceListener ScopeListener = new() { OnlyInScope = true };

    /// <summary>Ignore the assertions that fail outside of an <see cref="AssertionScope"/>: the next listeners get them.</summary>
    private bool OnlyInScope { get; init; }

    /// <summary>
    /// Adds a listener for the assertions that fail in an <see cref="AssertionScope"/>, before the other listeners of the process
    /// (the one of the test framework), which still get the other assertions.
    /// </summary>
    public static void InstallForScopes()
    {
        lock (InstallLock)
        {
            if (Trace.Listeners.Count > 0 && ReferenceEquals(Trace.Listeners[0], ScopeListener))
                return;

            Trace.Listeners.Remove(ScopeListener);
            Trace.Listeners.Insert(0, ScopeListener);
        }
    }

    public override void Fail(string? message, string? detailMessage)
    {
        var scope = AssertionScope.Current;
        if (scope is null && OnlyInScope)
            return;

        var exception = new DebugAssertException(string.IsNullOrEmpty(detailMessage) ? message : message + Environment.NewLine + detailMessage);
        scope?.Record(exception, new StackTrace(fNeedFileInfo: true));
        throw exception;
    }

    public override void Write(string? message)
    {
    }

    public override void WriteLine(string? message)
    {
    }
}

public sealed class DebugAssertException : Exception
{
    private readonly string? _stackTrace;

    public DebugAssertException()
    {
    }

    public DebugAssertException(string? message)
        : base(message)
    {
    }

    public DebugAssertException(string? message, Exception? innerException)
        : base(message, innerException)
    {
    }

    internal DebugAssertException(string? message, string stackTrace)
        : base(message)
    {
        _stackTrace = stackTrace;
    }

    /// <inheritdoc />
    public override string? StackTrace => _stackTrace ?? base.StackTrace;
}
