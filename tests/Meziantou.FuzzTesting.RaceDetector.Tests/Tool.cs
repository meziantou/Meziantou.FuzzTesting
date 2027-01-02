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

    public string GetPath(string name) => Path.Combine(_directory.FullName, name);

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

    public Task<(int ExitCode, string Output)> RunAsync(params string[] arguments) => RunAsync(interrupt: null, arguments);

    /// <param name="interrupt">
    /// When it ends, the tool is asked to stop. SIGTERM is handled like the SIGINT of Ctrl+C, which is ignored when a shell starts
    /// the tests in the background. Not for Windows.
    /// </param>
    public async Task<(int ExitCode, string Output)> RunAsync(Task? interrupt, string[] arguments)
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
        if (interrupt is not null)
        {
            await interrupt;
            using var kill = Process.Start("kill", ["-TERM", process.Id.ToString(CultureInfo.InvariantCulture)]);
            await kill.WaitForExitAsync(cancellationToken);
        }

        try
        {
            await process.WaitForExitAsync(cancellationToken).WaitAsync(TimeSpan.FromMinutes(10), cancellationToken);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }

        var text = await output + await error;
        TestContext.Current.TestOutputHelper?.WriteLine(text);
        return (process.ExitCode, text);
    }
}
