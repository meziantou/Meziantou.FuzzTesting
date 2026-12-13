using System.Diagnostics;
using System.Text.Json;

namespace Meziantou.FuzzTesting.Cli;

/// <summary>Builds the project containing the fuzz targets and finds the output assembly.</summary>
internal static class ProjectBuilder
{
    private static readonly string[] ProjectExtensions = [".csproj", ".fsproj", ".vbproj"];

    /// <exception cref="CliException">The project is not found or the build failed.</exception>
    public static string ResolveProjectFile(string path)
    {
        path = Path.GetFullPath(path);
        if (File.Exists(path))
            return path;

        if (!Directory.Exists(path))
            throw new CliException($"Project '{path}' not found.");

        var projects = Directory.EnumerateFiles(path)
            .Where(file => ProjectExtensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase))
            .ToList();

        return projects.Count switch
        {
            1 => projects[0],
            0 => throw new CliException($"No project file found in '{path}'. Use --project <path> or --assembly <path>."),
            _ => throw new CliException($"Several project files found in '{path}': specify one with --project."),
        };
    }

    /// <summary>Builds the project and returns the path of the output assembly.</summary>
    public static async Task<string> BuildAsync(string projectPath, string configuration, string? framework, bool build, TextWriter output, CancellationToken cancellationToken)
    {
        var projectFile = ResolveProjectFile(projectPath);
        framework ??= await GetDefaultFrameworkAsync(projectFile, configuration, cancellationToken);

        if (build)
        {
            output.WriteLine($"INFO: Building {projectFile} ({configuration}{(framework is null ? "" : ", " + framework)})");
            var arguments = new List<string> { "build", projectFile, "-c", configuration, "-nologo", "-v:q", "-clp:NoSummary" };
            if (framework is not null)
            {
                arguments.Add("-f");
                arguments.Add(framework);
            }

            var (exitCode, stdout, stderr) = await RunDotNetAsync(arguments, cancellationToken);
            if (exitCode != 0)
            {
                output.WriteLine(stdout);
                output.WriteLine(stderr);
                throw new CliException($"The build of '{projectFile}' failed (exit code {exitCode}).");
            }
        }

        var properties = await GetPropertiesAsync(projectFile, configuration, framework, cancellationToken, "TargetPath");
        var targetPath = properties.GetValueOrDefault("TargetPath");
        if (string.IsNullOrEmpty(targetPath))
            throw new CliException($"Cannot find the output assembly of '{projectFile}'.");

        if (!File.Exists(targetPath))
            throw new CliException($"The output assembly '{targetPath}' does not exist. Build the project or remove --no-build.");

        return targetPath;
    }

    private static async Task<string?> GetDefaultFrameworkAsync(string projectFile, string configuration, CancellationToken cancellationToken)
    {
        var properties = await GetPropertiesAsync(projectFile, configuration, framework: null, cancellationToken, "TargetFramework", "TargetFrameworks");
        if (!string.IsNullOrEmpty(properties.GetValueOrDefault("TargetFramework")))
            return null;

        // Multi-targeting: use the first framework
        var frameworks = properties.GetValueOrDefault("TargetFrameworks");
        return frameworks?.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
    }

    private static async Task<Dictionary<string, string>> GetPropertiesAsync(string projectFile, string configuration, string? framework, CancellationToken cancellationToken, params string[] names)
    {
        var arguments = new List<string> { "msbuild", projectFile, "-nologo", "-p:Configuration=" + configuration };
        if (framework is not null)
        {
            arguments.Add("-p:TargetFramework=" + framework);
        }

        foreach (var name in names)
        {
            arguments.Add("-getProperty:" + name);
        }

        // In a file: the output may also contain messages of MSBuild (e.g. when it can't start its server)
        var resultFile = Path.Combine(Path.GetTempPath(), "mzfz-properties-" + Guid.NewGuid().ToString("N"));
        arguments.Add("-getResultOutputFile:" + resultFile);
        string content;
        try
        {
            var (exitCode, stdout, stderr) = await RunDotNetAsync(arguments, cancellationToken);
            if (exitCode != 0)
                throw new CliException($"Cannot evaluate '{projectFile}': {stdout}{stderr}".Trim());

            content = (await File.ReadAllTextAsync(resultFile, cancellationToken)).Trim();
        }
        finally
        {
            File.Delete(resultFile);
        }

        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (names.Length == 1)
        {
            // A single property is written as is
            result[names[0]] = content;
            return result;
        }

        using var document = JsonDocument.Parse(content);
        foreach (var property in document.RootElement.GetProperty("Properties").EnumerateObject())
        {
            result[property.Name] = property.Value.GetString() ?? "";
        }

        return result;
    }

    private static async Task<(int ExitCode, string Output, string Error)> RunDotNetAsync(IEnumerable<string> arguments, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        // Don't inherit the settings of the SDK running this tool (e.g. when started by "dotnet run" or tests)
        startInfo.Environment.Remove("MSBuildExtensionsPath");
        startInfo.Environment.Remove("MSBuildSDKsPath");
        startInfo.Environment.Remove("MSBUILD_EXE_PATH");

        using var process = Process.Start(startInfo) ?? throw new CliException("Cannot start dotnet.");
        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is AggregateException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // A process of the tree already exited: the build is canceled anyway
            }

            throw;
        }

        return (process.ExitCode, await stdoutTask, await stderrTask);
    }
}

internal sealed class CliException : Exception
{
    public CliException()
    {
    }

    public CliException(string message)
        : base(message)
    {
    }

    public CliException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
