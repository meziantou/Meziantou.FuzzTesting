using System.Diagnostics;
using System.Globalization;
using Meziantou.FuzzTesting.Instrumentation;

namespace Meziantou.FuzzTesting.Engine.Tools;

/// <summary>Options shared by the tools that run inputs on a fuzz target (minimize, cmin, coverage).</summary>
public abstract class TargetToolOptions
{
    /// <summary>The (not instrumented) assembly containing the fuzz target.</summary>
    public required string TargetAssemblyPath { get; init; }

    /// <summary>The name of the fuzz target. Can be omitted when the assembly contains a single target.</summary>
    public string? TargetName { get; init; }

    /// <summary>Path of Meziantou.FuzzTesting.Agent.dll. Defaults to the agent shipped with the engine.</summary>
    public string? AgentPath { get; init; }

    public TimeSpan? Timeout { get; init; }

    public int? MemoryLimitMB { get; init; }

    public int? MallocLimitMB { get; init; }

    public int? StackSizeKB { get; init; }

    /// <summary>Receives progress and information messages.</summary>
    public Action<string>? Log { get; init; }

    internal AgentProcessOptions CreateAgentOptions(string targetAssemblyPath, string? workDirectory, int maxInputLength, int blockTraceSize = 0) => new()
    {
        TargetAssemblyPath = targetAssemblyPath,
        TargetName = TargetName,
        AgentPath = AgentPath,
        WorkDirectory = workDirectory,
        MaxInputLength = Math.Max(maxInputLength, 1024 * 1024),
        Timeout = Timeout,
        MemoryLimitMB = MemoryLimitMB,
        MallocLimitMB = MallocLimitMB,
        StackSizeKB = StackSizeKB,
        BlockTraceSize = blockTraceSize,
        Log = Log,
    };

    internal string GetTargetAssemblyPath()
    {
        var path = Path.GetFullPath(TargetAssemblyPath);
        if (!File.Exists(path))
            throw new FileNotFoundException("The target assembly does not exist", path);

        return path;
    }
}

/// <summary>Lists the input files of paths that are files or directories.</summary>
public static class InputFiles
{
    /// <summary>
    /// Returns the files, and the files of the directories (not recursive, without the <c>.txt</c> crash reports and the
    /// hidden files), in a stable order.
    /// </summary>
    public static List<string> Enumerate(IEnumerable<string> paths)
    {
        var files = new List<string>();
        foreach (var path in paths)
        {
            if (Directory.Exists(path))
            {
                files.AddRange(Directory.EnumerateFiles(path).Where(f => !f.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) && !Path.GetFileName(f).StartsWith('.')).Order(StringComparer.Ordinal));
            }
            else if (File.Exists(path))
            {
                files.Add(path);
            }
            else
            {
                throw new FileNotFoundException($"Input '{path}' not found.", path);
            }
        }

        return files;
    }
}

internal static class TargetInstrumentation
{
    /// <summary>Instruments the folder of the target into <paramref name="instrumentedDirectory"/> and returns the path of the instrumented target.</summary>
    public static string Instrument(string targetPath, string instrumentedDirectory, InstrumentationOptions options, Action<string> log)
    {
        var watch = Stopwatch.StartNew();
        var result = new AssemblyInstrumenter().InstrumentDirectory(Path.GetDirectoryName(targetPath)!, instrumentedDirectory, options, targetPath);
        foreach (var warning in result.Warnings)
        {
            log("WARNING: " + warning);
        }

        log(string.Create(CultureInfo.InvariantCulture, $"INFO: Instrumented {result.InstrumentedAssemblies.Count} assemblies ({result.CachedAssemblies.Count} from cache, {result.BlockCount} blocks, {result.ComparisonCount} comparisons) in {watch.ElapsedMilliseconds}ms"));
        foreach (var assembly in result.InstrumentedAssemblies.Concat(result.CachedAssemblies))
        {
            log("INFO:   " + assembly);
        }

        if (result.DependencyManifestPath is null)
        {
            log("INFO: no .deps.json file found for the target: all the assemblies but the framework are instrumented");
        }
        else if (result.SkippedDependencies.Count > 0)
        {
            log(string.Create(CultureInfo.InvariantCulture, $"INFO: {result.SkippedDependencies.Count} package assemblies not instrumented (only user code is instrumented by default, use --include to add dependencies)"));
        }

        if (result.InstrumentedAssemblies.Count == 0 && result.CachedAssemblies.Count == 0)
        {
            log("WARNING: no assembly was instrumented. Check the include/exclude filters.");
        }

        return Path.Combine(instrumentedDirectory, Path.GetFileName(targetPath));
    }
}
