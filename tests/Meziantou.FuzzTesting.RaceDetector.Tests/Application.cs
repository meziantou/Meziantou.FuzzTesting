using System.Text.Json.Nodes;

namespace Meziantou.FuzzTesting.RaceDetector.Tests;

/// <summary>A copy of RaceDetector.Targets, where the library has another origin.</summary>
internal sealed class Application : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("race-");

    /// <param name="origin">The type of the library in the <c>.deps.json</c> file, or <see langword="null"/> to remove this file</param>
    public Application(string? origin)
    {
        foreach (var file in Directory.GetFiles(AppContext.BaseDirectory, "RaceDetector.*"))
        {
            File.Copy(file, Path.Combine(_directory.FullName, Path.GetFileName(file)));
        }

        var manifest = Path.Combine(_directory.FullName, "RaceDetector.Targets.deps.json");
        if (origin is null)
        {
            File.Delete(manifest);
            return;
        }

        var root = JsonNode.Parse(File.ReadAllText(manifest))!;
        var library = root["libraries"]!.AsObject().Single(library => library.Key.StartsWith("RaceDetector.Library/", StringComparison.Ordinal));
        library.Value!["type"] = origin;
        File.WriteAllText(manifest, root.ToJsonString());
    }

    public Task<Execution> RunAsync(string? include, string? exclude, params string[] arguments)
    {
        Dictionary<string, string> variables = [];
        if (include is not null)
        {
            variables.Add("MEZIANTOU_RACE_INCLUDE", include);
        }

        if (exclude is not null)
        {
            variables.Add("MEZIANTOU_RACE_EXCLUDE", exclude);
        }

        return Execution.RunWithAsync(Path.Combine(_directory.FullName, "RaceDetector.Targets.dll"), variables, arguments);
    }

    public void Dispose() => _directory.Delete(recursive: true);
}
