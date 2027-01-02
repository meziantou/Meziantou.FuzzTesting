using System.Diagnostics;

namespace Meziantou.FuzzTesting.RaceDetector.Tests;

/// <summary>Runs <c>dotnet fuzz</c> with the library of the tests.</summary>
internal sealed class Tool : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("race-tool-");

    public static string SamplesPath { get; } = Path.Combine(AppContext.BaseDirectory, "Samples.Targets.dll");

    public static string ProgramPath { get; } = Path.Combine(AppContext.BaseDirectory, "RaceDetector.Targets.dll");

    /// <summary>The variables of the tool.</summary>
    public Dictionary<string, string> Variables { get; } = new(StringComparer.Ordinal) { ["MEZIANTOU_RACE_LIBRARY"] = DetectorLibrary.GetPath() };

    public string CrashDirectory => Path.Combine(_directory.FullName, "output", "crashes");

    /// <summary>The inputs that were saved, without their reports.</summary>
    public IEnumerable<string> SavedInputs => Directory.Exists(CrashDirectory) ? Directory.GetFiles(CrashDirectory).Where(path => !path.EndsWith(".txt", StringComparison.Ordinal)) : [];

    public void Dispose() => _directory.Delete(recursive: true);

    public string WriteFile(string name, ReadOnlySpan<byte> content)
    {
        // With the separators of the platform, as in the output of the command
        var path = Path.GetFullPath(Path.Combine(_directory.FullName, name));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
        return path;
    }

    /// <summary>Runs inputs of a sample.</summary>
    public Task<(int ExitCode, string Output)> RaceAsync(string target, params string[] arguments)
        => RunAsync(["race", "--assembly", SamplesPath, "--target", target, "--output", Path.Combine(_directory.FullName, "output"), .. arguments]);

    public Task<(int ExitCode, string Output)> ReproAsync(string target, string input)
        => RunAsync("repro", "--assembly", SamplesPath, "--target", target, input);

    public async Task<(int ExitCode, string Output)> RunAsync(params string[] arguments)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var start = new ProcessStartInfo("dotnet", [Path.Combine(AppContext.BaseDirectory, "dotnet-fuzz.dll"), .. arguments])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = _directory.FullName,
        };
        foreach (var (name, value) in Variables)
        {
            start.Environment[name] = value;
        }

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        var text = await output + await error;
        TestContext.Current.TestOutputHelper?.WriteLine(text);
        return (process.ExitCode, text);
    }
}
