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

    /// <summary>Log more details, such as the list of the instrumented assemblies.</summary>
    public bool Verbose { get; init; }

    /// <summary>
    /// Directory of the instrumented assemblies, shared with the other commands and targets of the project (e.g.
    /// <c>&lt;project&gt;/.fuzz/.instrumented</c>). Defaults to a temporary directory, deleted after the command.
    /// </summary>
    public string? InstrumentationCacheDirectory { get; init; }

    internal AgentProcessOptions CreateAgentOptions(string targetAssemblyPath, string? workDirectory, int maxInputLength, int blockTraceSize = 0, int agentCount = 1, Action<string>? log = null) => new()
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
        SpinWaitMicroseconds = AgentProcessOptions.GetDefaultSpinWaitMicroseconds(agentCount),
        Log = log ?? Log,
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
    /// <summary>
    /// Gets the folder of the target instrumented with <paramref name="options"/> from the cache in
    /// <paramref name="cacheDirectory"/>, instrumenting it if needed (see <see cref="InstrumentationCache"/>), and logs a
    /// summary. The list of the instrumented assemblies is logged when <paramref name="verbose"/> is set or when it changed.
    /// </summary>
    /// <param name="targetPath">The target assembly.</param>
    /// <param name="cacheDirectory">The cache of the instrumented snapshots.</param>
    /// <param name="options">The instrumentation options.</param>
    /// <param name="verbose">Log the instrumented assemblies even when they didn't change.</param>
    /// <param name="log">Receives the log lines.</param>
    /// <param name="agentPath">The agent that runs the target (it tells which shared frameworks the target runs on).</param>
    /// <param name="inProcess">The target runs in this process, on its shared frameworks.</param>
    public static InstrumentedTarget Instrument(string targetPath, string cacheDirectory, InstrumentationOptions options, bool verbose, Action<string> log, string? agentPath = null, bool inProcess = false)
    {
        var watch = Stopwatch.StartNew();
        options = TargetFrameworkDirectories.Resolve(options, targetPath, agentPath, inProcess, log);
        var result = InstrumentationCache.Acquire(cacheDirectory, targetPath, options, log);
        var summary = result.Summary;
        foreach (var warning in summary.Warnings)
        {
            log("WARNING: " + warning);
        }

        var count = summary.InstrumentedAssemblies.Count;
        var line = string.Create(CultureInfo.InvariantCulture, $"INFO: Instrumented {count} assemblies ({(result.FromCache ? count : 0)} from cache, {summary.BlockCount} blocks, {summary.ComparisonCount} comparisons) in {watch.ElapsedMilliseconds}ms");
        if (summary.HasDependencyManifest && summary.SkippedDependencies.Count > 0)
        {
            line += string.Create(CultureInfo.InvariantCulture, $"; {summary.SkippedDependencies.Count} package assemblies not instrumented (use --include to add them{(verbose ? "" : ", -v to list them")})");
        }

        log(line);
        if (verbose || result.AssemblySetChanged)
        {
            foreach (var assembly in summary.InstrumentedAssemblies.Order(StringComparer.Ordinal))
            {
                log("INFO:   " + assembly);
            }
        }

        if (verbose)
        {
            foreach (var assembly in summary.SkippedDependencies.Order(StringComparer.Ordinal))
            {
                log("INFO:   " + assembly + " (package, not instrumented)");
            }

            log("INFO: Instrumented assemblies: " + result.Directory);
        }

        if (!summary.HasDependencyManifest)
        {
            log("INFO: no .deps.json file found for the target: all the assemblies but the framework are instrumented");
        }

        if (count == 0)
        {
            log("WARNING: no assembly was instrumented. Check the include/exclude filters.");
        }

        return result;
    }
}
