using Meziantou.FuzzTesting.Engine;

namespace Meziantou.FuzzTesting.Tests;

public sealed class FuzzProjectLayoutTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("fuzz-layout-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Directories()
    {
        Assert.Equal(Path.Combine("p", "Corpus", "Parse"), FuzzProjectLayout.GetCorpusDirectory("p", "Parse"));
        Assert.Equal(Path.Combine("p", "Regressions", "Parse"), FuzzProjectLayout.GetRegressionsDirectory("p", "Parse"));
        Assert.Equal(Path.Combine("p", ".fuzz", "Parse"), FuzzProjectLayout.GetWorkingDirectory("p", "Parse"));
    }

    [Theory]
    [InlineData("Parse", "Parse")]
    [InlineData("Parser.Parse", "Parse")]
    [InlineData("MyLib.Fuzzing.Parser.Parse", "Parse")]
    [InlineData("MyLib.Fuzzing.Parser.Parse(ReadOnlySpan<byte>)", "Parse")]
    [InlineData("Parse(System.String)", "Parse")]
    public void GetTargetFolderName(string target, string expected)
    {
        Assert.Equal(expected, FuzzProjectLayout.GetTargetFolderName(target));
    }

    [Fact]
    public void EnumerateInputFiles_SkipsReportsAndHiddenFiles()
    {
        File.WriteAllText(Path.Combine(_directory, "b"), "");
        File.WriteAllText(Path.Combine(_directory, "a"), "");
        File.WriteAllText(Path.Combine(_directory, "a.txt"), "");
        File.WriteAllText(Path.Combine(_directory, ".gitkeep"), "");
        Directory.CreateDirectory(Path.Combine(_directory, "sub"));
        File.WriteAllText(Path.Combine(_directory, "sub", "c"), "");

        Directory.CreateDirectory(Path.Combine(_directory, ".instrumented", "nested"));
        File.WriteAllText(Path.Combine(_directory, ".instrumented", "Target.dll"), "");
        File.WriteAllText(Path.Combine(_directory, ".instrumented", "nested", "d"), "");

        var files = FuzzProjectLayout.EnumerateInputFiles(_directory).Select(f => Path.GetRelativePath(_directory, f)).ToArray();
        Assert.Equal(["a", "b", Path.Combine("sub", "c")], files);
        Assert.Empty(FuzzProjectLayout.EnumerateInputFiles(Path.Combine(_directory, "missing")));

        // The directory itself may be hidden
        Assert.Equal([Path.Combine(_directory, ".instrumented", "nested", "d")], FuzzProjectLayout.EnumerateInputFiles(Path.Combine(_directory, ".instrumented", "nested")));
    }

    [Theory]
    [InlineData("Parse", "MyLib.Parser.Parse", new[] { "Parse" })]
    [InlineData("json", "MyLib.Parser.ParseJson", new[] { "json", "ParseJson" })]
    [InlineData("Json.Parse", "MyLib.Parser.ParseJson", new[] { "Parse", "ParseJson" })]
    [InlineData("Parse", "MyLib.Outer+Parser.Parse", new[] { "Parse" })]
    public void GetTargetFolderNames(string name, string fullName, string[] expected)
    {
        Assert.Equal(expected, FuzzProjectLayout.GetTargetFolderNames(name, fullName));
    }

    [Theory]
    [InlineData("exception-1ad427114a7b521f", CrashKind.Exception)]
    [InlineData("stackoverflow-1ad427114a7b521f", CrashKind.StackOverflow)]
    [InlineData("large-alloc-1ad4", CrashKind.LargeAllocation)]
    [InlineData("unhandled-exception-1ad4", CrashKind.UnhandledException)]
    public void TryGetCrashKind(string name, CrashKind expected)
    {
        Assert.True(FuzzProjectLayout.TryGetCrashKind(Path.Combine("Regressions", "Parse", name), out var kind));
        Assert.Equal(expected, kind);
    }

    [Theory]
    [InlineData("sample")]
    [InlineData("exception-")]
    [InlineData("3a7bd3e2360a3d29eea436fcfb7e44c735d117c4")]
    public void TryGetCrashKind_NotACrash(string name)
    {
        Assert.False(FuzzProjectLayout.TryGetCrashKind(name, out _));
    }

    [Fact]
    public void RequiresAgent()
    {
        Assert.False(FuzzProjectLayout.RequiresAgent(CrashKind.Exception));
        Assert.True(FuzzProjectLayout.RequiresAgent(CrashKind.StackOverflow));
        Assert.True(FuzzProjectLayout.RequiresAgent(CrashKind.Timeout));
    }

    [Fact]
    public void IgnoreWorkingDirectory_DoesNotOverwrite()
    {
        var working = Path.Combine(_directory, ".fuzz");
        FuzzProjectLayout.IgnoreWorkingDirectory(working);
        Assert.Contains("*", File.ReadAllLines(Path.Combine(working, ".gitignore")));

        File.WriteAllText(Path.Combine(working, ".gitignore"), "custom");
        FuzzProjectLayout.IgnoreWorkingDirectory(working);
        Assert.Equal("custom", File.ReadAllText(Path.Combine(working, ".gitignore")));
    }
}
