using System.Diagnostics;
using Meziantou.FuzzTesting.Core;

namespace Meziantou.FuzzTesting.Engine;

/// <summary>Lists the fuzz targets of an assembly. The assembly is loaded by the agent, with the runtime of the target.</summary>
public static class FuzzTargetLister
{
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
