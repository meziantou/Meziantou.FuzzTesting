using System.Diagnostics;
using Meziantou.FuzzTesting.Core;

namespace Meziantou.FuzzTesting.Engine;

/// <summary>Lists the fuzz targets of an assembly. The assembly is loaded by the agent, with the runtime of the target.</summary>
public static class FuzzTargetLister
{
    /// <summary>
    /// Finds the target a name designates (the name of the target, <c>Type.Method</c> or <c>Namespace.Type.Method</c>;
    /// the only target when <paramref name="targetName"/> is <see langword="null"/>) by listing the targets, so a wrong
    /// name is reported before the target is instrumented. The errors are those of the agent.
    /// </summary>
    /// <exception cref="FuzzTargetException">The assembly can't be loaded, or no target or several targets match.</exception>
    public static FuzzTargetInfo Resolve(string assemblyPath, string? targetName, string? agentPath = null)
    {
        var targets = List(assemblyPath, agentPath);
        var assemblyName = Path.GetFileNameWithoutExtension(assemblyPath);
        if (targets.Count == 0)
            throw new FuzzTargetException($"No method with [FuzzTarget] nor [FuzzTargetProvider] found in '{assemblyName}'.");

        if (string.IsNullOrEmpty(targetName))
        {
            if (targets.Count == 1)
                return targets[0];

            throw new FuzzTargetException($"'{assemblyName}' contains several fuzz targets, select one with --target: {string.Join(", ", targets.Select(t => t.Name))}.");
        }

        var matches = targets.Where(target =>
            string.Equals(target.Name, targetName, StringComparison.Ordinal) ||
            string.Equals(target.FullName, targetName, StringComparison.Ordinal) ||
            string.Equals(FuzzProjectLayout.GetTargetFolderName(target.FullName), targetName, StringComparison.Ordinal)).ToList();
        return matches.Count switch
        {
            1 => matches[0],
            0 => throw new FuzzTargetException($"Fuzz target '{targetName}' not found. Available targets: {string.Join(", ", targets.Select(t => t.Name))}."),
            _ => throw new FuzzTargetException($"Fuzz target '{targetName}' is ambiguous: {string.Join(", ", matches.Select(t => t.FullName))}. Use the full name."),
        };
    }

    /// <exception cref="FuzzTargetException">The assembly can't be loaded.</exception>
    public static IReadOnlyList<FuzzTargetInfo> List(string assemblyPath, string? agentPath = null)
    {
        assemblyPath = Path.GetFullPath(assemblyPath);
        if (!File.Exists(assemblyPath))
            throw new FileNotFoundException("The assembly does not exist", assemblyPath);

        var workDirectory = Directory.CreateTempSubdirectory("mzfz-list-").FullName;
        try
        {
            var startInfo = new ProcessStartInfo(DotNetHost.Path)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                WorkingDirectory = Path.GetDirectoryName(assemblyPath)!,
            };

            startInfo.ArgumentList.Add("exec");
            startInfo.ArgumentList.Add("--runtimeconfig");
            startInfo.ArgumentList.Add(TargetRuntimeConfig.GetOrCreate(assemblyPath, workDirectory));
            startInfo.ArgumentList.Add(agentPath ?? AgentLocator.GetDefaultAgentPath());
            startInfo.ArgumentList.Add("--list");
            startInfo.ArgumentList.Add("--assembly");
            startInfo.ArgumentList.Add(assemblyPath);

            using var process = Process.Start(startInfo) ?? throw new FuzzTargetException("Cannot start the agent");
            var errorTask = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            var error = errorTask.GetAwaiter().GetResult();
            if (process.ExitCode != 0)
                throw new FuzzTargetException($"Cannot list the fuzz targets of '{assemblyPath}' (exit code {process.ExitCode}): {error.Trim()}");

            try
            {
                return FuzzTargetInfo.DeserializeList(output);
            }
            catch (System.Text.Json.JsonException ex)
            {
                throw new FuzzTargetException($"Cannot list the fuzz targets of '{assemblyPath}': invalid output of the agent: {output.Trim()}", ex);
            }
        }
        finally
        {
            try
            {
                Directory.Delete(workDirectory, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
