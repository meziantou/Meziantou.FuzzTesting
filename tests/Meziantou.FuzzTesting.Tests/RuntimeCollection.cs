namespace Meziantou.FuzzTesting.Tests;

/// <summary>Tests that use the static state of <see cref="Runtime.FuzzRuntime"/> must not run in parallel.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class RuntimeCollection
{
    public const string Name = "FuzzRuntime";
}
