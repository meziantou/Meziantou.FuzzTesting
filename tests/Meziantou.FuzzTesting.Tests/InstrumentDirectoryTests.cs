using System.Reflection.PortableExecutable;
using Meziantou.FuzzTesting.Instrumentation;

namespace Meziantou.FuzzTesting.Tests;

public sealed class InstrumentDirectoryTests : IDisposable
{
    private readonly string _input;
    private readonly string _output;

    public InstrumentDirectoryTests()
    {
        var root = Directory.CreateTempSubdirectory("fuzz-dir-").FullName;
        _input = Path.Combine(root, "in");
        _output = Path.Combine(root, "out");
        Directory.CreateDirectory(Path.Combine(_input, "sub"));

        var samples = typeof(Samples.Targets.InstrumentationSamples).Assembly.Location;
        File.Copy(samples, Path.Combine(_input, "Samples.Targets.dll"));
        File.Copy(Path.ChangeExtension(samples, ".pdb"), Path.Combine(_input, "Samples.Targets.pdb"));
        File.Copy(typeof(FuzzInput).Assembly.Location, Path.Combine(_input, "Meziantou.FuzzTesting.Abstractions.dll"));
        File.WriteAllText(Path.Combine(_input, "sub", "data.txt"), "hello");
        File.WriteAllBytes(Path.Combine(_input, "native.dll"), [0x4D, 0x5A, 0, 0]);
    }

    public void Dispose()
    {
        Directory.Delete(Path.GetDirectoryName(_input)!, recursive: true);
    }

    [Fact]
    public void InstrumentsAssembliesAndCopiesOtherFiles()
    {
        var result = new AssemblyInstrumenter().InstrumentDirectory(_input, _output);

        Assert.Equal(["Samples.Targets.dll"], result.InstrumentedAssemblies);
        Assert.Contains("Meziantou.FuzzTesting.Abstractions.dll", result.SkippedAssemblies);
        Assert.Contains("native.dll", result.SkippedAssemblies);
        Assert.True(result.BlockCount > 0);
        Assert.Equal("hello", File.ReadAllText(Path.Combine(_output, "sub", "data.txt")));
        Assert.True(File.Exists(Path.Combine(_output, "Samples.Targets.pdb")));
        Assert.True(File.Exists(Path.Combine(_output, "Samples.Targets" + InstrumentationMap.FileExtension)));
        Assert.Equal(File.ReadAllBytes(Path.Combine(_input, "Meziantou.FuzzTesting.Abstractions.dll")), File.ReadAllBytes(Path.Combine(_output, "Meziantou.FuzzTesting.Abstractions.dll")));
        Assert.NotEqual(File.ReadAllBytes(Path.Combine(_input, "Samples.Targets.dll")), File.ReadAllBytes(Path.Combine(_output, "Samples.Targets.dll")));
    }

    [Fact]
    public void SecondRun_UsesCache()
    {
        var instrumenter = new AssemblyInstrumenter();
        instrumenter.InstrumentDirectory(_input, _output);
        var result = instrumenter.InstrumentDirectory(_input, _output);
        Assert.Empty(result.InstrumentedAssemblies);
        Assert.Equal(["Samples.Targets.dll"], result.CachedAssemblies);
    }

    [Fact]
    public void ChangedOptions_InstrumentAgain()
    {
        var instrumenter = new AssemblyInstrumenter();
        instrumenter.InstrumentDirectory(_input, _output);
        var options = new InstrumentationOptions { InstrumentComparisons = false };
        var result = instrumenter.InstrumentDirectory(_input, _output, options);
        Assert.Equal(["Samples.Targets.dll"], result.InstrumentedAssemblies);
    }

    [Fact]
    public void ExcludedAssembly_IsCopied()
    {
        var options = new InstrumentationOptions();
        options.Exclude.Add("Samples.*");
        var result = new AssemblyInstrumenter().InstrumentDirectory(_input, _output, options);
        Assert.Empty(result.InstrumentedAssemblies);
        Assert.Equal(File.ReadAllBytes(Path.Combine(_input, "Samples.Targets.dll")), File.ReadAllBytes(Path.Combine(_output, "Samples.Targets.dll")));
        Assert.False(File.Exists(Path.Combine(_output, "Samples.Targets" + InstrumentationMap.FileExtension)));
    }

    [Fact]
    public void Include_DoesNotRestrictUserCode()
    {
        var options = new InstrumentationOptions();
        options.Include.Add("Other*");
        var result = new AssemblyInstrumenter().InstrumentDirectory(_input, _output, options);
        Assert.Equal(["Samples.Targets.dll"], result.InstrumentedAssemblies);
    }

    [Fact]
    public void DependencyManifest_OnlyUserCodeIsInstrumented()
    {
        File.Copy(Path.Combine(_input, "Samples.Targets.dll"), Path.Combine(_input, "ThirdParty.dll"));
        File.Copy(Path.Combine(_input, "Samples.Targets.dll"), Path.Combine(_input, "Unlisted.dll"));
        WriteManifest();

        var result = new AssemblyInstrumenter().InstrumentDirectory(_input, _output, options: null, Path.Combine(_input, "App.dll"));

        Assert.Equal(Path.Combine(_input, "App.deps.json"), result.DependencyManifestPath);
        Assert.Equal(["Samples.Targets.dll"], result.InstrumentedAssemblies);
        Assert.Equal(["ThirdParty.dll", "Unlisted.dll"], result.SkippedDependencies.Order(StringComparer.Ordinal));
        Assert.Equal(File.ReadAllBytes(Path.Combine(_input, "ThirdParty.dll")), File.ReadAllBytes(Path.Combine(_output, "ThirdParty.dll")));
    }

    [Fact]
    public void DependencyManifest_IncludeAddsDependencies()
    {
        File.Copy(Path.Combine(_input, "Samples.Targets.dll"), Path.Combine(_input, "ThirdParty.dll"));
        WriteManifest();
        var options = new InstrumentationOptions();
        options.Include.Add("Third*");

        var result = new AssemblyInstrumenter().InstrumentDirectory(_input, _output, options);

        Assert.Equal(["Samples.Targets.dll", "ThirdParty.dll"], result.InstrumentedAssemblies.Order(StringComparer.Ordinal));
        Assert.Empty(result.SkippedDependencies);
    }

    [Fact]
    public void IncludedFrameworkAssembly_IsInstrumentedFromTheFramework()
    {
        var options = new InstrumentationOptions();
        options.Include.Add("System.Text.Json");
        options.FrameworkDirectories.Add(Path.GetDirectoryName(typeof(object).Assembly.Location)!);

        var result = new AssemblyInstrumenter().InstrumentDirectory(_input, _output, options);

        // The ReadyToRun copy of the framework is instrumented as IL only, and only the assembly the pattern names
        Assert.Equal(["Samples.Targets.dll", "System.Text.Json.dll"], result.InstrumentedAssemblies.Order(StringComparer.Ordinal));
        Assert.Empty(result.Warnings);
        using (var peReader = new PEReader(File.OpenRead(Path.Combine(_output, "System.Text.Json.dll"))))
        {
            Assert.Equal(CorFlags.ILOnly, peReader.PEHeaders.CorHeader!.Flags & (CorFlags.ILOnly | CorFlags.ILLibrary));
        }

        // The JSON wrappers are loaded in the context of the target and bind to the instrumented copy: the calls are still redirected
        Assert.Contains(LoadMap("Samples.Targets").Comparisons, point => point.Kind?.StartsWith("Utf8JsonReader.", StringComparison.Ordinal) == true);
    }

    [Fact]
    public void FrameworkAssembly_NotNamedExplicitly_IsNotInstrumented()
    {
        var options = new InstrumentationOptions();
        options.Include.Add("*");
        options.FrameworkDirectories.Add(Path.GetDirectoryName(typeof(object).Assembly.Location)!);

        var result = new AssemblyInstrumenter().InstrumentDirectory(_input, _output, options);

        Assert.Equal(["Samples.Targets.dll"], result.InstrumentedAssemblies);
        Assert.Contains(LoadMap("Samples.Targets").Comparisons, point => point.Kind?.StartsWith("Utf8JsonReader.", StringComparison.Ordinal) == true);
    }

    private InstrumentationMap LoadMap(string name) => InstrumentationMap.Load(Path.Combine(_output, name + InstrumentationMap.FileExtension));

    [Fact]
    public void DependencyManifest_Load()
    {
        WriteManifest();
        var manifest = DependencyManifest.Load(Path.Combine(_input, "App.deps.json"));

        Assert.NotNull(manifest);
        Assert.Equal(AssemblyOrigin.Project, manifest.GetOrigin("Samples.Targets"));
        Assert.Equal(AssemblyOrigin.Project, manifest.GetOrigin("samples.targets"));
        Assert.Equal(AssemblyOrigin.Package, manifest.GetOrigin("ThirdParty"));
        Assert.Equal(AssemblyOrigin.Reference, manifest.GetOrigin("Direct"));
        Assert.Equal(AssemblyOrigin.Package, manifest.GetOrigin("NativeLib"));
        Assert.Equal(AssemblyOrigin.NotListed, manifest.GetOrigin("Unlisted"));
    }

    [Fact]
    public void DependencyManifest_Find()
    {
        Assert.Null(DependencyManifest.Find(_input, mainAssemblyPath: null));

        WriteManifest();
        Assert.NotNull(DependencyManifest.Find(_input, mainAssemblyPath: null));
        Assert.NotNull(DependencyManifest.Find(_input, Path.Combine(_input, "App.dll")));
        Assert.Null(DependencyManifest.Find(_input, Path.Combine(_input, "Other.dll")));

        File.WriteAllText(Path.Combine(_input, "Other.deps.json"), "{}");
        Assert.Null(DependencyManifest.Find(_input, mainAssemblyPath: null));
        Assert.Null(DependencyManifest.Find(_input, Path.Combine(_input, "Other.dll")));
    }

    private void WriteManifest()
    {
        File.WriteAllText(Path.Combine(_input, "App.deps.json"), """
            {
              "runtimeTarget": { "name": ".NETCoreApp,Version=v10.0", "signature": "" },
              "targets": {
                ".NETCoreApp,Version=v10.0": {
                  "App/1.0.0": { "runtime": { "App.dll": {} } },
                  "Samples.Targets/1.0.0": { "runtime": { "Samples.Targets.dll": {} } },
                  "ThirdParty/2.0.0": { "runtime": { "lib/net8.0/ThirdParty.dll": {} } },
                  "Meziantou.FuzzTesting.Abstractions/1.0.0": { "runtime": { "lib/net10.0/Meziantou.FuzzTesting.Abstractions.dll": {} } },
                  "NativeLib/1.0.0": { "runtimeTargets": { "runtimes/linux-x64/native/NativeLib.so": { "rid": "linux-x64", "assetType": "native" } } },
                  "Direct/1.0.0.0": { "runtime": { "Direct.dll": {} } }
                }
              },
              "libraries": {
                "App/1.0.0": { "type": "project" },
                "Samples.Targets/1.0.0": { "type": "project" },
                "ThirdParty/2.0.0": { "type": "package" },
                "Meziantou.FuzzTesting.Abstractions/1.0.0": { "type": "package" },
                "NativeLib/1.0.0": { "type": "package" },
                "Direct/1.0.0.0": { "type": "reference" }
              }
            }
            """);
    }

    [Theory]
    [InlineData("MyLibrary", AssemblyOrigin.Unknown, null, true)]
    [InlineData("MyLibrary", AssemblyOrigin.Project, null, true)]
    [InlineData("MyLibrary", AssemblyOrigin.Reference, null, true)]
    [InlineData("MyLibrary", AssemblyOrigin.Package, null, false)]
    [InlineData("MyLibrary", AssemblyOrigin.NotListed, null, false)]
    [InlineData("MyLibrary", AssemblyOrigin.Runtime, null, false)]
    [InlineData("MyLibrary", AssemblyOrigin.Package, "My*", true)]
    [InlineData("MyLibrary", AssemblyOrigin.Package, "*", true)]
    [InlineData("System.Text.Json", AssemblyOrigin.Package, null, false)]
    [InlineData("System.Text.Json", AssemblyOrigin.Package, "*", false)]
    [InlineData("System.Text.Json", AssemblyOrigin.Package, "Sys*", false)]
    [InlineData("System.Text.Json", AssemblyOrigin.Package, "System.Text.Json", true)]
    [InlineData("System.Text.Json", AssemblyOrigin.Package, "system.text.*", true)]
    [InlineData("System.Text.Json", AssemblyOrigin.Package, "System.*", true)]
    [InlineData("Microsoft.Extensions.Logging", AssemblyOrigin.Package, "Microsoft.Extensions.*", true)]
    [InlineData("System", AssemblyOrigin.Unknown, "System", true)]
    [InlineData("xunit.v3.core", AssemblyOrigin.Package, "xunit.v3.core", true)]
    [InlineData("Meziantou.FuzzTesting.Abstractions", AssemblyOrigin.Project, "Meziantou.FuzzTesting.Abstractions", false)]
    [InlineData("System.Private.CoreLib", AssemblyOrigin.Unknown, "System.Private.CoreLib", false)]
    [InlineData("netstandard", AssemblyOrigin.Unknown, "netstandard", false)]
    public void IsIncluded(string name, AssemblyOrigin origin, string? include, bool expected)
    {
        var options = new InstrumentationOptions();
        if (include is not null)
        {
            options.Include.Add(include);
        }

        Assert.Equal(expected, AssemblyInstrumenter.IsIncluded(name, options, origin));
    }

    [Fact]
    public void Exclude_WinsOverInclude()
    {
        var options = new InstrumentationOptions();
        options.Include.Add("System.Text.Json");
        options.Exclude.Add("System.*");
        Assert.False(AssemblyInstrumenter.IsIncluded("System.Text.Json", options, AssemblyOrigin.Package));
        Assert.False(AssemblyInstrumenter.IsIncluded("MyLibrary", new InstrumentationOptions { Exclude = { "My*" } }, AssemblyOrigin.Project));
    }

    [Theory]
    [InlineData("System.*.Json", "System.Text.Json", true)]
    [InlineData("Microsoft.*.Abstractions", "Microsoft.Extensions.Logging.Abstractions", true)]
    [InlineData("Microsoft.*.Abstractions", "Microsoft.Extensions.Logging", false)]
    public void Include_FrameworkPatternWithAWildcardInTheMiddle(string include, string assemblyName, bool expected)
    {
        Assert.True(AssemblyInstrumenter.NamesFrameworkAssemblies(include));
        Assert.Equal(expected, AssemblyInstrumenter.IsIncluded(assemblyName, new InstrumentationOptions { Include = { include } }, AssemblyOrigin.Package));
    }

    [Theory]
    [InlineData("abc", "abc", true)]
    [InlineData("abc", "ABC", true)]
    [InlineData("abc", "a*", true)]
    [InlineData("abc", "*c", true)]
    [InlineData("abc", "a?c", true)]
    [InlineData("abc", "*", true)]
    [InlineData("abc", "a*b*c", true)]
    [InlineData("abc", "ab", false)]
    [InlineData("abc", "?", false)]
    [InlineData("a.b.c", "a.*.d", false)]
    [InlineData("", "*", true)]
    [InlineData("", "", true)]
    [InlineData("*", "*?", true)]
    [InlineData("a.*.b", "a.*", true)]
    [InlineData("a.*", "a.*.b", false)]
    public void GlobMatching(string value, string pattern, bool expected)
    {
        Assert.Equal(expected, Glob.IsMatch(value, pattern));
    }
}
