namespace Meziantou.FuzzTesting.Engine;

/// <summary>Finds the <c>dotnet</c> executable used to start the agent.</summary>
internal static class DotNetHost
{
    private static readonly Lazy<string> HostPath = new(FindHostPath);

    public static string Path => HostPath.Value;

    private static string FindHostPath()
    {
        var fileName = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";

        // Running with "dotnet app.dll"
        var processPath = Environment.ProcessPath;
        if (processPath is not null && string.Equals(System.IO.Path.GetFileName(processPath), fileName, StringComparison.OrdinalIgnoreCase))
            return processPath;

        var hostPath = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        if (!string.IsNullOrEmpty(hostPath) && File.Exists(hostPath))
            return hostPath;

        // <dotnet root>/shared/Microsoft.NETCore.App/<version>/System.Private.CoreLib.dll
        var frameworkDirectory = System.IO.Path.GetDirectoryName(typeof(object).Assembly.Location);
        if (frameworkDirectory is not null)
        {
            var candidate = System.IO.Path.GetFullPath(System.IO.Path.Combine(frameworkDirectory, "..", "..", "..", fileName));
            if (File.Exists(candidate))
                return candidate;
        }

        foreach (var variable in new[] { "DOTNET_ROOT", "DOTNET_ROOT(x86)" })
        {
            var root = Environment.GetEnvironmentVariable(variable);
            if (!string.IsNullOrEmpty(root) && File.Exists(System.IO.Path.Combine(root, fileName)))
                return System.IO.Path.Combine(root, fileName);
        }

        return fileName;
    }
}
