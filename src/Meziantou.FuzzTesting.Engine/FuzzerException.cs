namespace Meziantou.FuzzTesting.Engine;

/// <summary>An error caused by the inputs or the options of a fuzzing tool (e.g. an input that doesn't crash).</summary>
public sealed class FuzzerException : Exception
{
    public FuzzerException()
    {
    }

    public FuzzerException(string message)
        : base(message)
    {
    }

    public FuzzerException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
