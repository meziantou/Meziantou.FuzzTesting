using System.Text.Json;

namespace Meziantou.FuzzTesting.Instrumentation;

/// <summary>Where an assembly of the target folder comes from, according to the <c>.deps.json</c> file of the target.</summary>
public enum AssemblyOrigin
{
    /// <summary>The target folder has no dependency manifest: the origin is unknown.</summary>
    Unknown,

    /// <summary>The target or one of its project references (user code).</summary>
    Project,

    /// <summary>An assembly referenced directly by path (<c>&lt;Reference Include="..." /&gt;</c>).</summary>
    Reference,

    /// <summary>An assembly of a NuGet package.</summary>
    Package,

    /// <summary>An assembly of the runtime (self-contained applications).</summary>
    Runtime,

    /// <summary>An assembly of the folder that the dependency manifest doesn't list.</summary>
    NotListed,
}

/// <summary>Reads the origin of the assemblies of an application from its <c>.deps.json</c> file.</summary>
public sealed class DependencyManifest
{
    private readonly Dictionary<string, AssemblyOrigin> _origins;

    private DependencyManifest(string path, Dictionary<string, AssemblyOrigin> origins)
    {
        Path = path;
        _origins = origins;
    }

    /// <summary>The path of the <c>.deps.json</c> file.</summary>
    public string Path { get; }

    /// <summary>Returns the origin of the assembly named <paramref name="assemblyName"/> (file name without extension).</summary>
    public AssemblyOrigin GetOrigin(string assemblyName) => _origins.TryGetValue(assemblyName, out var origin) ? origin : AssemblyOrigin.NotListed;

    /// <summary>
    /// Finds the manifest of the application: <c>&lt;main assembly&gt;.deps.json</c> when <paramref name="mainAssemblyPath"/> is set,
    /// otherwise the only <c>.deps.json</c> file of <paramref name="directory"/>. Returns <see langword="null"/> when there is none.
    /// </summary>
    public static DependencyManifest? Find(string directory, string? mainAssemblyPath)
    {
        string? path;
        if (mainAssemblyPath is not null)
        {
            path = System.IO.Path.Combine(directory, System.IO.Path.GetFileNameWithoutExtension(mainAssemblyPath) + ".deps.json");
            if (!File.Exists(path))
                return null;
        }
        else
        {
            var candidates = Directory.GetFiles(directory, "*.deps.json", SearchOption.TopDirectoryOnly);
            if (candidates.Length != 1)
                return null;

            path = candidates[0];
        }

        return Load(path);
    }

    /// <summary>Reads a <c>.deps.json</c> file. Returns <see langword="null"/> when it is not valid.</summary>
    public static DependencyManifest? Load(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var document = JsonDocument.Parse(stream);
            var root = document.RootElement;
            if (!root.TryGetProperty("libraries", out var libraries) || libraries.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("targets", out var targets) || targets.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var origins = new Dictionary<string, AssemblyOrigin>(StringComparer.OrdinalIgnoreCase);
            foreach (var target in targets.EnumerateObject())
            {
                if (target.Value.ValueKind != JsonValueKind.Object)
                    continue;

                foreach (var library in target.Value.EnumerateObject())
                {
                    var origin = GetOrigin(libraries, library.Name);
                    AddAssets(library.Value, "runtime", origin, origins);
                    AddAssets(library.Value, "runtimeTargets", origin, origins);
                    AddAssets(library.Value, "native", origin, origins);
                }
            }

            return new DependencyManifest(path, origins);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static AssemblyOrigin GetOrigin(JsonElement libraries, string name)
    {
        if (!libraries.TryGetProperty(name, out var library) || library.ValueKind != JsonValueKind.Object || !library.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String)
            return AssemblyOrigin.Package;

        return type.GetString() switch
        {
            "project" => AssemblyOrigin.Project,
            "reference" => AssemblyOrigin.Reference,
            "runtimepack" => AssemblyOrigin.Runtime,
            _ => AssemblyOrigin.Package,
        };
    }

    private static void AddAssets(JsonElement library, string propertyName, AssemblyOrigin origin, Dictionary<string, AssemblyOrigin> origins)
    {
        if (library.ValueKind != JsonValueKind.Object || !library.TryGetProperty(propertyName, out var assets) || assets.ValueKind != JsonValueKind.Object)
            return;

        foreach (var asset in assets.EnumerateObject())
        {
            var name = System.IO.Path.GetFileNameWithoutExtension(asset.Name);
            if (name.Length == 0)
                continue;

            // When two libraries provide the same file name, keep the most "user code" one
            if (!origins.TryGetValue(name, out var existing) || origin < existing)
            {
                origins[name] = origin;
            }
        }
    }
}
