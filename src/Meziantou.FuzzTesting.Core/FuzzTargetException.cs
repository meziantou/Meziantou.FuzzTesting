namespace Meziantou.FuzzTesting.Core;

/// <summary>A fuzz target is invalid or can't be found.</summary>
public sealed class FuzzTargetException : Exception
{
    public FuzzTargetException()
    {
    }

    public FuzzTargetException(string message)
        : base(message)
    {
    }

    public FuzzTargetException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
