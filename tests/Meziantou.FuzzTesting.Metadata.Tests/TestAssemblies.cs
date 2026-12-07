using System.Reflection;

namespace Meziantou.FuzzTesting.Metadata.Tests;

/// <param name="Name">Display name, used as the theory data.</param>
/// <param name="Path">Original assembly.</param>
/// <param name="ProbeDirectories">Where its references are (besides its own folder and the shared framework).</param>
/// <param name="Source">Where it comes from (for the report).</param>
internal sealed record TestAssembly(string Name, string Path, string[] ProbeDirectories, string Source);

internal static class TestEnvironment
{
    public static string RepositoryRoot => GetMetadata("RepositoryRoot");

    public static string NuGetPackageRoot => GetMetadata("NuGetPackageRoot");

    public static string Configuration => GetMetadata("Configuration");

    public static string TargetFramework => "net" + Environment.Version.Major + ".0";

    public static string OutputDirectory => AppContext.BaseDirectory;

    public static string FrameworkDirectory => System.IO.Path.GetDirectoryName(typeof(object).Assembly.Location)!;

    public static string CreateTempDirectory(string name)
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "srm-spike", TargetFramework, Sanitize(name) + "-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(path);
        return path;
    }

    private static string Sanitize(string name) => string.Concat(name.Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' ? c : '_'));

    private static string GetMetadata(string key) =>
        typeof(TestEnvironment).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == key).Value!;
}

internal static class TestAssemblies
{
    private static readonly Lazy<Dictionary<string, TestAssembly>> Catalog = new(Create);

    public static TestAssembly Get(string name) => Catalog.Value[name];

    public static IEnumerable<string> Names => Catalog.Value.Keys.Order(StringComparer.Ordinal);

    public static TheoryData<string> All()
    {
        var data = new TheoryData<string>();
        foreach (var name in Names)
        {
            data.Add(name);
        }

        return data;
    }

    private static Dictionary<string, TestAssembly> Create()
    {
        var result = new Dictionary<string, TestAssembly>(StringComparer.Ordinal);
        var output = TestEnvironment.OutputDirectory;

        // Samples and the repo's own assemblies (they are copied to the test output)
        Add("Samples.Targets", Path.Combine(output, "Samples.Targets.dll"), [], "samples");
        foreach (var file in Directory.EnumerateFiles(output, "Meziantou.FuzzTesting.*.dll"))
        {
            Add(Path.GetFileNameWithoutExtension(file), file, [], "repo");
        }

        // Outputs of the other test projects, when they are built
        foreach (var project in Directory.EnumerateDirectories(Path.Combine(TestEnvironment.RepositoryRoot, "tests")))
        {
            var name = Path.GetFileName(project);
            var file = Path.Combine(project, "bin", TestEnvironment.Configuration, TestEnvironment.TargetFramework, name + ".dll");
            if (File.Exists(file) && !result.ContainsKey(name))
            {
                Add(name, file, [], "test project");
            }
        }

        // Third-party assemblies copied to the output by the package references
        foreach (var name in new[] { "xunit.v3.core", "xunit.v3.assert", "Microsoft.Testing.Platform", "ILVerification" })
        {
            Add(name, Path.Combine(output, name + ".dll"), [], "package reference");
        }

        // Popular assemblies from the local NuGet cache
        var nuget = TestEnvironment.NuGetPackageRoot;
        var roslynCommon = Path.Combine(nuget, "microsoft.codeanalysis.common", "5.0.0", "lib", "net9.0");
        AddNuGet("System.Text.Json (NuGet)", Path.Combine(nuget, "system.text.json", "11.0.0", "lib", "net10.0", "System.Text.Json.dll"), []);
        AddNuGet("Newtonsoft.Json (NuGet)", Path.Combine(nuget, "newtonsoft.json", "13.0.4", "lib", "net6.0", "Newtonsoft.Json.dll"), []);
        AddNuGet("FSharp.Core (NuGet)", Path.Combine(nuget, "fsharp.core", "11.0.100", "lib", "netstandard2.1", "FSharp.Core.dll"), []);
        AddNuGet("Mono.Cecil (NuGet)", Path.Combine(nuget, "mono.cecil", "0.11.6", "lib", "netstandard2.0", "Mono.Cecil.dll"), []);
        AddNuGet("Mono.Cecil.Pdb (NuGet)", Path.Combine(nuget, "mono.cecil", "0.11.6", "lib", "netstandard2.0", "Mono.Cecil.Pdb.dll"), []);
        AddNuGet("Microsoft.CodeAnalysis (NuGet)", Path.Combine(roslynCommon, "Microsoft.CodeAnalysis.dll"), []);
        AddNuGet("Microsoft.CodeAnalysis.CSharp (NuGet)", Path.Combine(nuget, "microsoft.codeanalysis.csharp", "5.0.0", "lib", "net9.0", "Microsoft.CodeAnalysis.CSharp.dll"), [roslynCommon]);

        // ReadyToRun assemblies of the shared framework: the copy must be IL-only
        Add("System.Collections.Immutable (framework, R2R)", Path.Combine(TestEnvironment.FrameworkDirectory, "System.Collections.Immutable.dll"), [], "shared framework");
        Add("System.Text.RegularExpressions (framework, R2R)", Path.Combine(TestEnvironment.FrameworkDirectory, "System.Text.RegularExpressions.dll"), [], "shared framework");

        // Compiled by the tests: every C# construct the rewriter must handle, with an external and an embedded PDB
        Add(CompiledSample.ExternalPdbName, CompiledSample.ExternalPdb.Value, [], "Roslyn (external PDB)");
        Add(CompiledSample.EmbeddedPdbName, CompiledSample.EmbeddedPdb.Value, [], "Roslyn (embedded PDB)");
        return result;

        void AddNuGet(string name, string path, string[] probe)
        {
            if (!File.Exists(path))
                throw new FileNotFoundException($"'{path}' isn't in the NuGet cache: restore the test project", path);

            Add(name, path, probe, "NuGet cache");
        }

        void Add(string name, string path, string[] probe, string source)
        {
            if (File.Exists(path))
            {
                result[name] = new TestAssembly(name, path, probe, source);
            }
        }
    }
}
