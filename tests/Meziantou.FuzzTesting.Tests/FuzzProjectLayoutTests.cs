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
    [InlineData("Parser.Parse", "Parser.Parse")]
    [InlineData("MyLib.Fuzzing.Parser.Parse", "Parser.Parse")]
    [InlineData("MyLib.Fuzzing.Parser.Parse(ReadOnlySpan<byte>)", "Parser.Parse")]
    [InlineData("MyLib.Fuzzing.Outer+Parser.Parse", "Parser.Parse")]
    [InlineData(" MyLib.Parser.Parse ", "Parser.Parse")]
    public void GetTargetFolderName(string target, string expected)
    {
        Assert.Equal(expected, FuzzProjectLayout.GetTargetFolderName(target));
        Assert.True(FuzzProjectLayout.TryGetTargetFolderName(target, out var folderName));
        Assert.Equal(expected, folderName);
    }

    [Theory]
    [InlineData("Parse")]
    [InlineData("Parse(System.String)")]
    [InlineData(".Parse")]
    [InlineData("Parser.")]
    public void TryGetTargetFolderName_TheTypeIsUnknown(string target)
    {
        // The method name, or the name of the target: the targets of the assembly must be listed
        Assert.False(FuzzProjectLayout.TryGetTargetFolderName(target, out _));
        Assert.Equal(target.Trim(), FuzzProjectLayout.GetTargetFolderName(target));
    }

    [Fact]
    public void FindTarget()
    {
        Core.FuzzTargetInfo[] targets =
        [
            new() { Name = "Parse", FullName = "MyLib.JsonTargets.Parse" },
            new() { Name = "Parse", FullName = "MyLib.XmlTargets.Parse" },
            new() { Name = "header", FullName = "MyLib.HttpTargets.ParseHeader" },
        ];

        Assert.Same(targets[0], FuzzProjectLayout.FindTarget(targets, "JsonTargets.Parse"));
        Assert.Same(targets[1], FuzzProjectLayout.FindTarget(targets, "MyLib.XmlTargets.Parse"));
        Assert.Same(targets[2], FuzzProjectLayout.FindTarget(targets, "header"));
        Assert.Same(targets[2], FuzzProjectLayout.FindTarget(targets, "HttpTargets.ParseHeader"));
        Assert.Null(FuzzProjectLayout.FindTarget(targets, "Parse")); // Ambiguous
        Assert.Null(FuzzProjectLayout.FindTarget(targets, "Missing"));
        Assert.Null(FuzzProjectLayout.FindTarget(targets, targetName: null));
        Assert.Same(targets[2], FuzzProjectLayout.FindTarget([targets[2]], targetName: null));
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
    public void FindUnmatchedFolders_SuggestsTheFolderOfTheTarget()
    {
        Core.FuzzTargetInfo[] targets =
        [
            new() { Name = "CsvReader", FullName = "MyLib.Fuzzing.CsvTargets.CsvReader" },
            new() { Name = "header", FullName = "MyLib.Fuzzing.HttpTargets.ParseHeader" },
        ];

        Directory.CreateDirectory(Path.Combine(_directory, "Corpus", "CsvTargets.CsvReader"));
        Directory.CreateDirectory(Path.Combine(_directory, "Corpus", "MyLib.Fuzzing.CsvTargets.CsvReader")); // With the namespace
        Directory.CreateDirectory(Path.Combine(_directory, "Corpus", "Other.CsvTargets.CsvReader")); // With another namespace
        Directory.CreateDirectory(Path.Combine(_directory, "Corpus", "header")); // The name of the target
        Directory.CreateDirectory(Path.Combine(_directory, "Corpus", ".hidden"));
        Directory.CreateDirectory(Path.Combine(_directory, "Regressions", "HttpTargets.ParseHeader"));
        Directory.CreateDirectory(Path.Combine(_directory, "Regressions", "Removed.Target"));

        var folders = FuzzProjectLayout.FindUnmatchedFolders(_directory, targets);
        Assert.Equal(
            [
                (Path.Combine("Corpus", "MyLib.Fuzzing.CsvTargets.CsvReader"), "CsvTargets.CsvReader"),
                (Path.Combine("Corpus", "Other.CsvTargets.CsvReader"), "CsvTargets.CsvReader"),
                (Path.Combine("Corpus", "header"), "HttpTargets.ParseHeader"),
                (Path.Combine("Regressions", "Removed.Target"), null),
            ],
            folders.Select(folder => (folder.RelativePath, folder.Suggestion)));
        Assert.Equal(Path.Combine(_directory, "Regressions", "Removed.Target"), folders[^1].Path);

        var warnings = FuzzProjectLayout.GetLayoutWarnings(_directory, targets);
        Assert.Equal(4, warnings.Count);
        Assert.StartsWith(Path.Combine("Corpus", "MyLib.Fuzzing.CsvTargets.CsvReader") + " matches no fuzz target: its inputs are not used.", warnings[0], StringComparison.Ordinal);
        Assert.EndsWith("(rename it to " + Path.Combine("Corpus", "CsvTargets.CsvReader") + "?)", warnings[0], StringComparison.Ordinal);
        Assert.DoesNotContain("rename it", warnings[3], StringComparison.Ordinal);
    }

    [Fact]
    public void FindUnmatchedFolders_NoProjectFolders()
    {
        Assert.Empty(FuzzProjectLayout.FindUnmatchedFolders(_directory, [new() { Name = "Parse", FullName = "MyLib.Parser.Parse" }]));
        Assert.Empty(FuzzProjectLayout.GetLayoutWarnings(_directory, [new() { Name = "Parse", FullName = "MyLib.Parser.Parse" }]));
    }

    [Fact]
    public void FindTargetsSharingFolders()
    {
        Core.FuzzTargetInfo[] targets =
        [
            new() { Name = "Parse", FullName = "A.Parsers.Parse", Parameters = "(string)" },
            new() { Name = "Parse", FullName = "B.Parsers.Parse", Parameters = "(string)" },
            new() { Name = "Parse", FullName = "B.Other.Parse", Parameters = "(string)" },
            new() { Name = "Read", FullName = "B.Parsers.Read", Parameters = "(int)" },
            new() { Name = "Read", FullName = "B.Parsers.Read", Parameters = "(long)" }, // Overload
        ];

        var groups = FuzzProjectLayout.FindTargetsSharingFolders(targets);
        Assert.Equal(2, groups.Count);
        Assert.Equal([targets[0], targets[1]], groups[0]);
        Assert.Equal([targets[3], targets[4]], groups[1]);

        var warnings = FuzzProjectLayout.GetLayoutWarnings(_directory, targets);
        Assert.Equal(2, warnings.Count);
        Assert.StartsWith("The targets A.Parsers.Parse(string), B.Parsers.Parse(string) share the folders " + Path.Combine("Corpus", "Parsers.Parse") + ", ", warnings[0], StringComparison.Ordinal);

        // Only the targets sharing the folder of the target being fuzzed
        Assert.Single(FuzzProjectLayout.GetLayoutWarnings(_directory, targets, "Parsers.Read"));
        Assert.Empty(FuzzProjectLayout.GetLayoutWarnings(_directory, targets, "Other.Parse"));
    }

    [Fact]
    public void GetDisplayPath()
    {
        Assert.Equal(Path.Combine("Corpus", "Parser.Parse"), FuzzProjectLayout.GetDisplayPath(_directory, Path.Combine(_directory, "Corpus", "Parser.Parse")));
        var outside = Path.Combine(Path.GetTempPath(), "seeds");
        Assert.Equal(outside, FuzzProjectLayout.GetDisplayPath(_directory, outside));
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
