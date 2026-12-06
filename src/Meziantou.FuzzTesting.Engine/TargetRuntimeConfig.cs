using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json.Nodes;

namespace Meziantou.FuzzTesting.Engine;

/// <summary>
/// The agent is started with the runtime configuration of the fuzz target, so it runs on the same runtime and
/// frameworks as the target (e.g. ASP.NET Core).
/// </summary>
internal static class TargetRuntimeConfig
{
    /// <summary>Returns the path of a runtimeconfig.json file for the target, creating one in <paramref name="workDirectory"/> if the target has none.</summary>
    public static string GetOrCreate(string targetAssemblyPath, string workDirectory)
    {
        var existing = Path.ChangeExtension(targetAssemblyPath, ".runtimeconfig.json");
        if (File.Exists(existing))
            return existing;

        var (version, frameworks) = ReadFrameworks(targetAssemblyPath);
        var frameworkArray = new JsonArray();
        foreach (var framework in frameworks)
        {
            frameworkArray.Add(new JsonObject { ["name"] = framework, ["version"] = version });
        }

        var json = new JsonObject
        {
            ["runtimeOptions"] = new JsonObject
            {
                ["tfm"] = "net" + version[..version.LastIndexOf('.')],
                ["rollForward"] = "LatestMinor",
                ["frameworks"] = frameworkArray,
            },
        };

        Directory.CreateDirectory(workDirectory);
        var path = Path.Combine(workDirectory, Path.GetFileNameWithoutExtension(targetAssemblyPath) + ".fuzz.runtimeconfig.json");
        File.WriteAllText(path, json.ToJsonString());
        return path;
    }

    internal static (string Version, List<string> Frameworks) ReadFrameworks(string assemblyPath)
    {
        Version? runtimeVersion = null;
        var usesAspNetCore = false;
        using (var stream = File.OpenRead(assemblyPath))
        using (var peReader = new PEReader(stream))
        {
            var reader = peReader.GetMetadataReader();
            foreach (var handle in reader.AssemblyReferences)
            {
                var reference = reader.GetAssemblyReference(handle);
                var name = reader.GetString(reference.Name);
                if (name == "System.Runtime" && (runtimeVersion is null || reference.Version > runtimeVersion))
                {
                    runtimeVersion = reference.Version;
                }

                if (name.StartsWith("Microsoft.AspNetCore.", StringComparison.Ordinal))
                {
                    usesAspNetCore = true;
                }
            }
        }

        // Libraries targeting .NET Standard run on the current runtime
        var major = runtimeVersion is { Major: >= 5 } ? runtimeVersion.Major : Environment.Version.Major;
        var frameworks = new List<string> { "Microsoft.NETCore.App" };
        if (usesAspNetCore)
        {
            frameworks.Add("Microsoft.AspNetCore.App");
        }

        return ($"{major}.0.0", frameworks);
    }
}
