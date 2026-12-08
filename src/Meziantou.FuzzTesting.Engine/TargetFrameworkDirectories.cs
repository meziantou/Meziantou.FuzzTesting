using System.Diagnostics;
using Meziantou.FuzzTesting.Core;
using Meziantou.FuzzTesting.Instrumentation;

namespace Meziantou.FuzzTesting.Engine;

/// <summary>The folders of the shared frameworks the target runs on, where the framework assemblies named by <c>--include</c> are instrumented from.</summary>
internal static class TargetFrameworkDirectories
{
    /// <summary>Returns the options with <see cref="InstrumentationOptions.FrameworkDirectories"/> set, if an include pattern names framework assemblies.</summary>
    public static InstrumentationOptions Resolve(InstrumentationOptions options, string targetPath, string? agentPath, bool inProcess, Action<string> log)
    {
        if (options.FrameworkDirectories.Count > 0 || !options.Include.Any(AssemblyInstrumenter.NamesFrameworkAssemblies))
            return options;

        IReadOnlyList<string> directories;
        try
        {
            directories = inProcess ? FrameworkDirectories.GetCurrent() : GetFromAgent(targetPath, agentPath);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
        {
            log("WARNING: Cannot find the shared frameworks of the target: the framework assemblies named by --include are not instrumented. " + ex.Message);
            return options;
        }

        var result = options.Clone();
        foreach (var directory in directories)
        {
            result.FrameworkDirectories.Add(directory);
        }

        return result;
    }

    // The agent runs on the runtime of the target (its runtimeconfig.json): it tells which folders the runtime uses
    private static List<string> GetFromAgent(string targetPath, string? agentPath)
    {
        var workDirectory = Directory.CreateTempSubdirectory("mzfz-fx-").FullName;
        try
        {
            var startInfo = new ProcessStartInfo(DotNetHost.Path)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
            };

            startInfo.ArgumentList.Add("exec");
            startInfo.ArgumentList.Add("--runtimeconfig");
            startInfo.ArgumentList.Add(TargetRuntimeConfig.GetOrCreate(Path.GetFullPath(targetPath), workDirectory));
            startInfo.ArgumentList.Add(agentPath ?? AgentLocator.GetDefaultAgentPath());
            startInfo.ArgumentList.Add("--framework-directories");

            using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Cannot start the agent");
            var errorTask = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            var error = errorTask.GetAwaiter().GetResult();
            if (process.ExitCode != 0)
                throw new InvalidOperationException($"The agent exited with code {process.ExitCode}: {error.Trim()}");

            return [.. output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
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
