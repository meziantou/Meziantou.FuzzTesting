using System.Text;

namespace Meziantou.FuzzTesting;

/// <summary>
/// An input to start fuzzing from, and to run as a regression test (with <c>Meziantou.FuzzTesting.Xunit</c>). Put
/// several on a <see cref="FuzzTargetAttribute">fuzz target</see> to give several inputs.
/// </summary>
/// <example>
/// <code>
/// [FuzzTarget]
/// [FuzzSeed("GET / HTTP/1.1\r\n\r\n")]
/// [FuzzSeed(new byte[] { 0x89, 0x50, 0x4E, 0x47 })]
/// public static void Parse(ReadOnlySpan&lt;byte&gt; data) => Parser.Parse(data);
/// </code>
/// </example>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true, Inherited = false)]
public sealed class FuzzSeedAttribute : Attribute
{
    /// <summary>An input given as bytes.</summary>
    public FuzzSeedAttribute(params byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        Data = data;
    }

    /// <summary>An input given as text, encoded in UTF-8.</summary>
    public FuzzSeedAttribute(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        Data = Encoding.UTF8.GetBytes(text);
        Text = text;
    }

    /// <summary>The input.</summary>
    public byte[] Data { get; }

    /// <summary>The text the input was created from, if any.</summary>
    public string? Text { get; }

    /// <summary>A name for the input, shown in test names. Defaults to the text or the bytes in hexadecimal.</summary>
    public string? Name { get; set; }
}
