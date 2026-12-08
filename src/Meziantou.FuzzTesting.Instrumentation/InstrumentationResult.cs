namespace Meziantou.FuzzTesting.Instrumentation;

public sealed class InstrumentationResult
{
    /// <summary>Assemblies instrumented by this call (relative paths).</summary>
    public List<string> InstrumentedAssemblies { get; } = [];

    /// <summary>Assemblies already instrumented by a previous call and unchanged since.</summary>
    public List<string> CachedAssemblies { get; } = [];

    /// <summary>Assemblies copied without instrumentation (excluded, native, reference assemblies...).</summary>
    public List<string> SkippedAssemblies { get; } = [];

    /// <summary>Package assemblies not instrumented because only user code is instrumented by default. A subset of <see cref="SkippedAssemblies"/>.</summary>
    public List<string> SkippedDependencies { get; } = [];

    /// <summary>The <c>.deps.json</c> file used to find the user code, or <see langword="null"/> when the folder has none.</summary>
    public string? DependencyManifestPath { get; set; }

    public List<string> Warnings { get; } = [];

    /// <summary>Number of blocks instrumented by this call.</summary>
    public int BlockCount { get; set; }

    /// <summary>Number of comparison sites instrumented by this call.</summary>
    public int ComparisonCount { get; set; }
}

public readonly record struct AssemblyInstrumentationResult(bool IsInstrumented, int BlockCount, int ComparisonCount)
{
    public static AssemblyInstrumentationResult NotInstrumented => default;
}
