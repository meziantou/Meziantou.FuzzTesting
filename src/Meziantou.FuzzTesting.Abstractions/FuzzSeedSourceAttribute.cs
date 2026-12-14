namespace Meziantou.FuzzTesting;

/// <summary>
/// Inputs computed by code, to start fuzzing from and to run as regression tests like <see cref="FuzzSeedAttribute"/>: the
/// ones returned by a static method without parameters, property or field, of any accessibility. Put several on a
/// <see cref="FuzzTargetAttribute">fuzz target</see> to combine several sources.
/// </summary>
/// <remarks>
/// <para>
/// The member is an <see cref="IEnumerable{T}"/> (or an array, a list...) of <c>byte[]</c>, <c>ReadOnlyMemory&lt;byte&gt;</c>
/// or <see cref="string"/>, or of pairs that also give each input the name shown by the tests and the fuzzer:
/// <c>(string Name, byte[] Data)</c>, <c>(string Name, ReadOnlyMemory&lt;byte&gt; Data)</c> or
/// <c>(string Name, string Text)</c>. The texts are encoded with <see cref="LosslessUtf8Encoding"/>: in UTF-8, unpaired
/// surrogates included.
/// </para>
/// <para>The member is read when the target is fuzzed or its inputs are replayed, not when the targets are listed.</para>
/// </remarks>
/// <example>
/// <code>
/// [FuzzTarget("csv-reader")]
/// [FuzzSeedSource(nameof(GetReaderSeeds))]
/// private static void Reader(byte dialect, string text) => CsvReader.Read(text, dialect);
///
/// private static IEnumerable&lt;(string Name, byte[] Data)> GetReaderSeeds()
/// {
///     yield return ("quoted", [1, .. "\"a\",b"u8]);
/// }
/// </code>
/// </example>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true, Inherited = false)]
public sealed class FuzzSeedSourceAttribute : Attribute
{
    /// <param name="memberName">The name of the static method, property or field.</param>
    public FuzzSeedSourceAttribute(string memberName)
    {
        MemberName = memberName;
    }

    /// <summary>The name of the static method, property or field.</summary>
    public string MemberName { get; }

    /// <summary>The type that declares the member. Default: the type that declares the fuzz target.</summary>
    public Type? MemberType { get; set; }
}
