namespace Meziantou.FuzzTesting.Core;

/// <summary>The folders of the shared frameworks (Microsoft.NETCore.App, Microsoft.AspNetCore.App...) the current process runs on.</summary>
public static class FrameworkDirectories
{
    public static IReadOnlyList<string> GetCurrent()
    {
        var applicationDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory));
        var result = new List<string>();
        if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string assemblies)
        {
            foreach (var assembly in assemblies.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                var directory = Path.GetDirectoryName(Path.GetFullPath(assembly));
                if (directory is not null && !string.Equals(directory, applicationDirectory, StringComparison.Ordinal) && !result.Contains(directory, StringComparer.Ordinal))
                {
                    result.Add(directory);
                }
            }
        }

        if (result.Count == 0 && Path.GetDirectoryName(typeof(object).Assembly.Location) is { Length: > 0 } runtimeDirectory)
        {
            result.Add(runtimeDirectory);
        }

        return result;
    }
}
