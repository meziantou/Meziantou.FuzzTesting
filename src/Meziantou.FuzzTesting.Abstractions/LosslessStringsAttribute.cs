namespace Meziantou.FuzzTesting;

/// <summary>
/// Decodes the <c>string</c> parameters of the fuzz targets with <see cref="LosslessUtf8Encoding"/>: the invalid UTF-8 gives
/// unpaired surrogates instead of U+FFFD. The bytes the parameters read are the same with and without it.
/// </summary>
/// <remarks>
/// On a parameter, it applies to this parameter (a <c>string</c>, or a collection of strings). On an assembly, it applies to
/// the parameters of all the fuzz targets whose method is in this assembly, except those with <c>[LosslessStrings(false)]</c>.
/// The reads of <see cref="FuzzInput"/> are not changed: give them <see cref="LosslessUtf8Encoding.Instance"/>.
/// </remarks>
/// <example>
/// <code>
/// [FuzzTarget]
/// public static void Parse(ParserOptions options, [LosslessStrings] string text) => Parser.Parse(text, options);
/// </code>
/// </example>
[AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Assembly, AllowMultiple = false, Inherited = false)]
public sealed class LosslessStringsAttribute : Attribute
{
    public LosslessStringsAttribute()
        : this(enabled: true)
    {
    }

    /// <param name="enabled"><see langword="false"/> to use the default decoding for a parameter when the attribute is on the assembly.</param>
    public LosslessStringsAttribute(bool enabled)
    {
        Enabled = enabled;
    }

    public bool Enabled { get; }
}
