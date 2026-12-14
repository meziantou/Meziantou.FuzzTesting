namespace Meziantou.FuzzTesting;

/// <summary>
/// The tokens the fuzzer inserts into the inputs (keywords, punctuation, magic numbers), like the entries of a <c>--dict</c>
/// file: the ones returned by a static method without parameters, property or field, of any accessibility. Several
/// <see cref="FuzzTargetAttribute">fuzz targets</see> can share a member, and a target can have several dictionaries.
/// </summary>
/// <remarks>
/// <para>
/// The member is an <see cref="IEnumerable{T}"/> (or an array, a list...) of <c>byte[]</c>, <c>ReadOnlyMemory&lt;byte&gt;</c>
/// or <see cref="string"/>. The texts are encoded with <see cref="LosslessUtf8Encoding"/>: a character above U+007F is
/// several bytes, use <c>byte[]</c> for the tokens of a binary format.
/// </para>
/// <para>The member is read when the target is fuzzed, not when the targets are listed.</para>
/// </remarks>
/// <example>
/// <code>
/// private static readonly string[] Tokens = ["\"", ",", "\r\n"];
///
/// [FuzzTarget]
/// [FuzzDictionary(nameof(Tokens))]
/// public static void Parse(string text) => CsvReader.Read(text);
/// </code>
/// </example>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true, Inherited = false)]
public sealed class FuzzDictionaryAttribute : Attribute
{
    /// <param name="memberName">The name of the static method, property or field.</param>
    public FuzzDictionaryAttribute(string memberName)
    {
        MemberName = memberName;
    }

    /// <summary>The name of the static method, property or field.</summary>
    public string MemberName { get; }

    /// <summary>The type that declares the member. Default: the type that declares the fuzz target.</summary>
    public Type? MemberType { get; set; }
}
