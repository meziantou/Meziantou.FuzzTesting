namespace Meziantou.FuzzTesting.Xunit;

/// <summary>An input of a fuzz target makes it crash again.</summary>
public sealed class FuzzRegressionException : Exception
{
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
}
