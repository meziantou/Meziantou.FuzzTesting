using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Meziantou.FuzzTesting.Instrumentation;

namespace Meziantou.FuzzTesting.Engine;

/// <summary>
/// The instrumented copies of build outputs, shared by the targets of a project (<c>.fuzz/.instrumented/</c>).
/// </summary>
/// <remarks>
/// <para>
/// Each copy (a <em>snapshot</em>) is a folder named after the build output folder, the main assembly and the
/// instrumentation options (the <em>slot</em>), and the files of the build output (name, size, modification time):
/// a rebuild that changes the output gives a new snapshot, the same build with the same options reuses it.
/// </para>
/// <para>
/// Snapshots are never modified once created, so a session keeps its assemblies when the project is rebuilt: they are
/// instrumented into a temporary folder, renamed when complete. They are created under a lock (<c>.lock</c>), so
/// sessions started at the same time instrument once. A session holds a shared lock on the <c>.lock</c> file of its
/// snapshot; the older snapshots of the same slot are deleted when no session uses them.
/// </para>
/// </remarks>
public static class InstrumentationCache
{
    /// <summary>The name of the cache folder, in the working folder of the project (<c>.fuzz</c>).</summary>
    public const string FolderName = ".instrumented";

    private const string LockFileName = ".lock";
    private const string SummaryFileName = ".instrumentation.json";
    private const string TemporaryPrefix = ".tmp-";
    private static readonly TimeSpan LockTimeout = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan LockRetryDelay = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan LockWaitMessageDelay = TimeSpan.FromSeconds(1);

    /// <summary>The cache folder of a fuzzing project: <c>&lt;project&gt;/.fuzz/.instrumented</c>. Creates the <c>.gitignore</c> of <c>.fuzz</c>.</summary>
    public static string GetProjectDirectory(string projectDirectory)
    {
        var workingDirectory = Path.GetFullPath(Path.Combine(projectDirectory, FuzzProjectLayout.WorkingFolderName));
        FuzzProjectLayout.IgnoreWorkingDirectory(workingDirectory);
        return Path.Combine(workingDirectory, FolderName);
    }

    /// <summary>
    /// Returns a snapshot of the folder of <paramref name="targetPath"/> instrumented with <paramref name="options"/>,
    /// creating it if needed. The snapshot is not deleted before the result is disposed.
    /// </summary>
    internal static InstrumentedTarget Acquire(string cacheDirectory, string targetPath, InstrumentationOptions options, Action<string> log)
    {
        cacheDirectory = Path.GetFullPath(cacheDirectory);
        targetPath = Path.GetFullPath(targetPath);
        var sourceDirectory = Path.GetDirectoryName(targetPath)!;
        var slot = ComputeSlot(sourceDirectory, targetPath, options);
        var name = slot + "-" + ComputeStamp(sourceDirectory);
        var snapshotDirectory = Path.Combine(cacheDirectory, name);
        var targetFileName = Path.GetFileName(targetPath);

#pragma warning disable CA2000 // Returned to the caller
        var existing = TryOpen(snapshotDirectory, targetFileName, fromCache: true);
#pragma warning restore CA2000
        if (existing is not null)
            return existing;

        Directory.CreateDirectory(cacheDirectory);
        using (AcquireCacheLock(cacheDirectory, log))
        {
            // Another process may have created it while this one was waiting for the lock
#pragma warning disable CA2000 // Returned to the caller
            existing = TryOpen(snapshotDirectory, targetFileName, fromCache: true);
#pragma warning restore CA2000
            if (existing is not null)
                return existing;

            var previous = FindSnapshots(cacheDirectory, slot)
                .Where(path => !string.Equals(Path.GetFileName(path), name, StringComparison.Ordinal))
                .Select(path => (Path: path, Summary: TryReadSummary(path)))
                .Where(item => item.Summary is not null)
                .OrderByDescending(item => Directory.GetLastWriteTimeUtc(item.Path))
                .Select(item => item.Summary)
                .FirstOrDefault();

            var temporaryDirectory = Path.Combine(cacheDirectory, TemporaryPrefix + Guid.NewGuid().ToString("N"));
            var summary = Create(sourceDirectory, temporaryDirectory, targetPath, options);
            var directory = Publish(temporaryDirectory, snapshotDirectory);
            var result = TryOpen(directory, targetFileName, fromCache: false)
                ?? throw new FuzzerException($"Cannot open the instrumented assemblies in '{directory}'.");

            result.AssemblySetChanged = previous is null || !previous.InstrumentedAssemblies.Order(StringComparer.Ordinal).SequenceEqual(summary.InstrumentedAssemblies.Order(StringComparer.Ordinal), StringComparer.Ordinal);
            DeleteUnusedSnapshots(cacheDirectory, slot, keep: Path.GetFileName(directory));
            return result;
        }
    }

    /// <summary>
    /// Deletes the instrumented assemblies that previous versions kept in the output folder of each target
    /// (<c>.instrumented</c> and <c>.concolic</c>), now in the cache of the project.
    /// </summary>
    internal static void DeleteLegacyDirectories(string outputDirectory)
    {
        foreach (var name in new[] { FolderName, ".concolic" })
        {
            var path = Path.GetFullPath(Path.Combine(outputDirectory, name));
            // Only a folder with the cache file of the previous versions at its root, not a folder of the user. It can be
            // the cache folder (--output without project): the previous versions had the assemblies at its root.
            if (!File.Exists(Path.Combine(path, ".fuzz-instrumentation-cache.json")))
                continue;

            TryDeleteDirectory(path);
        }
    }

    internal static string ComputeSlot(string sourceDirectory, string targetPath, InstrumentationOptions options)
    {
        var key = new StringBuilder();
        key.Append("v1\n");
        key.Append(sourceDirectory).Append('\n');
        key.Append(Path.GetFileName(targetPath)).Append('\n');
        key.Append(string.Join(',', options.Include)).Append('\n');
        key.Append(string.Join(',', options.Exclude)).Append('\n');
        key.Append(options.InstrumentComparisons).Append(options.TraceBlocks).Append(options.Symbolic).Append(options.WriteMap).Append('\n');
        key.Append(string.Join(',', options.FrameworkDirectories)).Append('\n');
        return Hash(key.ToString());
    }

    /// <summary>Identifies the content of the build output (file names, sizes and modification times) and the version of the instrumenter.</summary>
    internal static string ComputeStamp(string sourceDirectory)
    {
        var key = new StringBuilder();
        key.Append(typeof(AssemblyInstrumenter).Assembly.ManifestModule.ModuleVersionId.ToString("N")).Append('\n');
        foreach (var file in Directory.EnumerateFiles(sourceDirectory, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            var info = new FileInfo(file);
            key.Append(Path.GetRelativePath(sourceDirectory, file)).Append('|').Append(info.Length).Append('|').Append(info.LastWriteTimeUtc.Ticks).Append('\n');
        }

        return Hash(key.ToString());
    }

    private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..8];

    private static IEnumerable<string> FindSnapshots(string cacheDirectory, string slot) => Directory.EnumerateDirectories(cacheDirectory, slot + "-*");

    private static InstrumentationSummary Create(string sourceDirectory, string temporaryDirectory, string targetPath, InstrumentationOptions options)
    {
        var result = new AssemblyInstrumenter().InstrumentDirectory(sourceDirectory, temporaryDirectory, options, targetPath);
        var summary = new InstrumentationSummary
        {
            SourceDirectory = sourceDirectory,
            InstrumentedAssemblies = [.. result.InstrumentedAssemblies.Concat(result.CachedAssemblies)],
            SkippedDependencies = [.. result.SkippedDependencies],
            HasDependencyManifest = result.DependencyManifestPath is not null,
            Warnings = [.. result.Warnings],
            BlockCount = result.BlockCount,
            ComparisonCount = result.ComparisonCount,
        };

        File.WriteAllText(Path.Combine(temporaryDirectory, SummaryFileName), JsonSerializer.Serialize(summary));
        File.WriteAllBytes(Path.Combine(temporaryDirectory, LockFileName), []);
        return summary;
    }

    /// <summary>Renames the complete snapshot to its final name. Returns the folder of the snapshot.</summary>
    private static string Publish(string temporaryDirectory, string snapshotDirectory)
    {
        // An incomplete snapshot (a deletion that didn't finish) is replaced
        if (Directory.Exists(snapshotDirectory))
        {
            TryDeleteDirectory(snapshotDirectory);
        }

        try
        {
            Directory.Move(temporaryDirectory, snapshotDirectory);
            return snapshotDirectory;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Still in use: the temporary folder is used as is (deleted once unused, like the older snapshots)
            return temporaryDirectory;
        }
    }

    /// <summary>Opens a complete snapshot and takes a shared lock on it. Returns <see langword="null"/> if it doesn't exist, is incomplete or is being deleted.</summary>
    private static InstrumentedTarget? TryOpen(string directory, string targetFileName, bool fromCache)
    {
        FileStream? lockFile = null;
        try
        {
            // Read access and FileShare.ReadWrite: a shared lock (flock LOCK_SH on Unix), so the snapshot can't be deleted
            lockFile = new FileStream(Path.Combine(directory, LockFileName), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var summary = TryReadSummary(directory);
            if (summary is null)
            {
                lockFile.Dispose();
                return null;
            }

            return new InstrumentedTarget(directory, Path.Combine(directory, targetFileName), summary, fromCache, lockFile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            lockFile?.Dispose();
            return null;
        }
    }

    private static InstrumentationSummary? TryReadSummary(string directory)
    {
        try
        {
            return JsonSerializer.Deserialize<InstrumentationSummary>(File.ReadAllText(Path.Combine(directory, SummaryFileName)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static FileStream AcquireCacheLock(string cacheDirectory, Action<string> log)
    {
        var path = Path.Combine(cacheDirectory, LockFileName);
        var watch = Stopwatch.StartNew();
        var logged = false;
        while (true)
        {
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (watch.Elapsed < LockTimeout)
            {
                if (!logged && watch.Elapsed >= LockWaitMessageDelay)
                {
                    logged = true;
                    log("INFO: Waiting for another process instrumenting the assemblies (" + path + ")");
                }

                Thread.Sleep(LockRetryDelay);
            }
            catch (IOException ex)
            {
                throw new FuzzerException($"Timed out waiting for the lock '{path}' held by another process.", ex);
            }
        }
    }

    /// <summary>
    /// Deletes, when no session uses them, the snapshots of the slot other than <paramref name="keep"/>, the snapshots of
    /// build outputs that no longer exist, and the temporary folders. The caller holds the cache lock.
    /// </summary>
    private static void DeleteUnusedSnapshots(string cacheDirectory, string slot, string keep)
    {
        foreach (var directory in Directory.EnumerateDirectories(cacheDirectory).ToList())
        {
            var name = Path.GetFileName(directory);
            if (string.Equals(name, keep, StringComparison.Ordinal))
                continue;

            var delete = name.StartsWith(TemporaryPrefix, StringComparison.Ordinal)
                || name.StartsWith(slot + "-", StringComparison.Ordinal)
                || TryReadSummary(directory) is { SourceDirectory: { } source } && !Directory.Exists(source);
            if (!delete)
                continue;

            var lockPath = Path.Combine(directory, LockFileName);
            if (File.Exists(lockPath))
            {
                try
                {
                    // An exclusive lock fails while a session holds its shared lock
                    using var exclusive = new FileStream(lockPath, FileMode.Open, FileAccess.Read, FileShare.None);

                    // Without its summary, the snapshot is incomplete: a session that opens it from now on doesn't use it
                    File.Delete(Path.Combine(directory, SummaryFileName));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue;
                }
            }

            TryDeleteDirectory(directory);
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>What a snapshot contains, saved in the snapshot (<c>.instrumentation.json</c>).</summary>
internal sealed class InstrumentationSummary
{
    /// <summary>The build output that was instrumented.</summary>
    public string? SourceDirectory { get; init; }

    /// <summary>The instrumented assemblies (relative paths).</summary>
    public List<string> InstrumentedAssemblies { get; init; } = [];

    /// <summary>The package assemblies not instrumented because only user code is instrumented by default.</summary>
    public List<string> SkippedDependencies { get; init; } = [];

    /// <summary>Whether the build output has a <c>.deps.json</c> file telling which assemblies are user code.</summary>
    public bool HasDependencyManifest { get; init; }

    public List<string> Warnings { get; init; } = [];

    public int BlockCount { get; init; }

    public int ComparisonCount { get; init; }
}

/// <summary>A snapshot of instrumented assemblies, kept while this object is not disposed.</summary>
internal sealed class InstrumentedTarget : IDisposable
{
    private readonly FileStream _lock;

    internal InstrumentedTarget(string directory, string targetPath, InstrumentationSummary summary, bool fromCache, FileStream lockFile)
    {
        Directory = directory;
        TargetPath = targetPath;
        Summary = summary;
        FromCache = fromCache;
        _lock = lockFile;
    }

    /// <summary>The folder of the instrumented assemblies.</summary>
    public string Directory { get; }

    /// <summary>The instrumented copy of the target assembly.</summary>
    public string TargetPath { get; }

    public InstrumentationSummary Summary { get; }

    /// <summary>The snapshot existed: nothing was instrumented.</summary>
    public bool FromCache { get; }

    /// <summary>The snapshot was created and its instrumented assemblies differ from the previous snapshot (or there is none).</summary>
    public bool AssemblySetChanged { get; internal set; }

    public void Dispose() => _lock.Dispose();
}
