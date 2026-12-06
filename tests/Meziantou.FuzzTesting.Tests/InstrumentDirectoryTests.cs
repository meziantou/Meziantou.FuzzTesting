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
    public void Include_RestrictsInstrumentedAssemblies()
    {
        var options = new InstrumentationOptions();
        options.Include.Add("Other*");
        var result = new AssemblyInstrumenter().InstrumentDirectory(_input, _output, options);
        Assert.Empty(result.InstrumentedAssemblies);
    }

    [Theory]
    [InlineData("System.Text.Json", true)]
    [InlineData("System", true)]
    [InlineData("Microsoft.Extensions.Logging", true)]
    [InlineData("Meziantou.FuzzTesting.Abstractions", true)]
    [InlineData("netstandard", true)]
    [InlineData("MyLibrary", false)]
    [InlineData("SystemX", false)]
    public void DefaultExcludes(string name, bool excluded)
    {
        Assert.Equal(!excluded, AssemblyInstrumenter.IsIncluded(name, new InstrumentationOptions()));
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
    public void GlobMatching(string value, string pattern, bool expected)
    {
        Assert.Equal(expected, Glob.IsMatch(value, pattern));
    }
}
