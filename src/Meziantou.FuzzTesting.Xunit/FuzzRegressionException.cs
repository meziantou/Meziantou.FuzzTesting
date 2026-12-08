namespace Meziantou.FuzzTesting.Xunit;

/// <summary>An input of a fuzz target makes it crash again.</summary>
/// <remarks>
/// When the target runs in the test process, <see cref="TargetException"/> is the exception it threw, and
/// <see cref="StackTrace"/> is the stack trace of that exception without the frames of the fuzzer that called the
/// target. <see cref="Exception.InnerException"/> is the inner exception of <see cref="TargetException"/>, so the test
/// reports show the cause of the crash once.
/// </remarks>
public sealed class FuzzRegressionException : Exception
{
    private readonly string? _stackTrace;

    public FuzzRegressionException()
    {
    }

    public FuzzRegressionException(string message)
        : base(message)
    {
    }

    public FuzzRegressionException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    internal FuzzRegressionException(string message, Exception targetException, string? stackTrace)
        : base(message, targetException.InnerException)
    {
        TargetException = targetException;
        _stackTrace = stackTrace;
    }

    /// <summary>The exception thrown by the fuzz target, when it ran in the test process.</summary>
    public Exception? TargetException { get; }

    /// <inheritdoc />
    public override string? StackTrace => _stackTrace ?? base.StackTrace;
}
