namespace Meziantou.FuzzTesting;

/// <summary>
/// Marks a static property, or a static method without parameters, that returns fuzz targets defined at run time
/// (<see cref="IEnumerable{T}"/> of <see cref="FuzzTargetDefinition"/>). The targets are listed and fuzzed like the
/// methods marked with <see cref="FuzzTargetAttribute"/>; the member is called each time the targets of the assembly
/// are listed or one of them is loaded, so it should be fast and return the same targets every time.
/// </summary>
/// <example>
/// <code>
/// public static class ParserTargets
/// {
///     [FuzzTargetProvider]
///     public static IEnumerable&lt;FuzzTargetDefinition&gt; Targets =>
///         MyFuzzTargets.All.Select(t => new FuzzTargetDefinition(t.Name, data => t.Run(data)) { Seeds = t.GetSeeds() });
/// }
/// </code>
/// </example>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
public sealed class FuzzTargetProviderAttribute : Attribute
{
}
