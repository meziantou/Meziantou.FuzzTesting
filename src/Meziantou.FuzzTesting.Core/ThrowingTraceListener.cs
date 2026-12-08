using System.Diagnostics;

// The namespace of the agent, where these types were first defined: the name of the exception is part of the crash
// reports and of their signatures
namespace Meziantou.FuzzTesting.Agent;

/// <summary>Turns <c>Debug.Assert</c> and <c>Trace.Assert</c> failures into exceptions instead of terminating the process.</summary>
public sealed class ThrowingTraceListener : TraceListener
{
    public override void Fail(string? message, string? detailMessage)
    {
        throw new DebugAssertException(string.IsNullOrEmpty(detailMessage) ? message : message + Environment.NewLine + detailMessage);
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
}
