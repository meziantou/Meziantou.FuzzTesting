using System.Diagnostics.CodeAnalysis;
using Meziantou.FuzzTesting.Core;

namespace Meziantou.FuzzTesting.Engine;

/// <summary>
/// The folders of a fuzzing project, named after the target as <c>Type.Method</c> (see <see cref="GetTargetFolderName"/>):
/// <list type="bullet">
/// <item><c>Corpus/&lt;target&gt;/</c>: seed inputs (committed);</item>
/// <item><c>Regressions/&lt;target&gt;/</c>: inputs of fixed crashes (committed), run as tests and loaded as seeds;</item>
/// <item><c>.fuzz/&lt;target&gt;/</c>: the working corpus, crashes and statistics of the fuzzer (not committed).</item>
/// </list>
/// </summary>
public static class FuzzProjectLayout
{
    public const string CorpusFolderName = "Corpus";
    public const string RegressionsFolderName = "Regressions";
    public const string WorkingFolderName = ".fuzz";

    public static string GetCorpusDirectory(string projectDirectory, string targetName) => Path.Combine(projectDirectory, CorpusFolderName, targetName);

    public static string GetRegressionsDirectory(string projectDirectory, string targetName) => Path.Combine(projectDirectory, RegressionsFolderName, targetName);

    public static string GetWorkingDirectory(string projectDirectory, string targetName) => Path.Combine(projectDirectory, WorkingFolderName, targetName);

    /// <summary>
    /// The name of the folders of a target: <c>Type.Method</c>, from the full name of its method
    /// (<see cref="FuzzTargetInfo.FullName"/>, <c>Namespace.Type.Method</c>). It doesn't depend on
    /// <see cref="FuzzTargetAttribute.Name"/>, and targets with the same method name in different types don't share it.
    /// </summary>
    public static string GetTargetFolderName(string fullName)
    {
        ArgumentException.ThrowIfNullOrEmpty(fullName);
        return TryGetTargetFolderName(fullName, out var folderName) ? folderName : fullName.Trim();
    }

    /// <summary>
    /// Gets the folder name of a target from the name it is given with on the command line, without loading the
    /// assembly: possible when the name is <c>Type.Method</c> or <c>Namespace.Type.Method</c>, not when it is the
    /// method name or a name given with <see cref="FuzzTargetAttribute.Name"/>.
    /// </summary>
    public static bool TryGetTargetFolderName(string targetName, [NotNullWhen(true)] out string? folderName)
    {
        ArgumentNullException.ThrowIfNull(targetName);
        var name = targetName;
        var parenthesis = name.IndexOf('(', StringComparison.Ordinal);
        if (parenthesis >= 0)
        {
            name = name[..parenthesis];
        }

        name = name.Trim();
        var methodSeparator = name.LastIndexOf('.');
        if (methodSeparator <= 0 || methodSeparator == name.Length - 1)
        {
            folderName = null;
            return false;
        }

        // The type, without its namespace and declaring types (Namespace.Outer+Inner.Method => Inner.Method)
        var type = name[..methodSeparator];
        type = type[(type.LastIndexOfAny(['.', '+']) + 1)..];
        folderName = type + name[methodSeparator..];
        return type.Length > 0;
    }

    /// <summary>
    /// Finds the target a name designates, like the agent does: the name of the target, <c>Type.Method</c> or
    /// <c>Namespace.Type.Method</c>. When <paramref name="targetName"/> is <see langword="null"/>, the only target.
    /// Returns <see langword="null"/> if no target or several targets match.
    /// </summary>
    public static FuzzTargetInfo? FindTarget(IReadOnlyList<FuzzTargetInfo> targets, string? targetName)
    {
        ArgumentNullException.ThrowIfNull(targets);
        if (string.IsNullOrEmpty(targetName))
            return targets.Count == 1 ? targets[0] : null;

        var matches = targets.Where(target =>
            string.Equals(target.Name, targetName, StringComparison.Ordinal) ||
            string.Equals(target.FullName, targetName, StringComparison.Ordinal) ||
            string.Equals(GetTargetFolderName(target.FullName), targetName, StringComparison.Ordinal)).ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    /// <summary>
    /// Gets the folder name of a target of an assembly. The targets are listed (by an agent process) unless the name gives
    /// the folder (see <see cref="TryGetTargetFolderName"/>) and <paramref name="alwaysList"/> is <see langword="false"/>.
    /// When the target can't be found, the folder is derived from <paramref name="targetName"/> (the error is reported
    /// when the target is loaded).
    /// </summary>
    public static string ResolveTargetFolderName(string assemblyPath, string? targetName, bool alwaysList = true)
    {
        ArgumentNullException.ThrowIfNull(assemblyPath);
        if (!alwaysList && targetName is not null && TryGetTargetFolderName(targetName, out var folderName))
            return folderName;

        try
        {
            var target = FindTarget(FuzzTargetLister.List(assemblyPath), targetName);
            if (target is not null)
                return GetTargetFolderName(target.FullName);
        }
        catch (Exception ex) when (ex is FuzzTargetException or IOException)
        {
        }

        return string.IsNullOrEmpty(targetName) ? Path.GetFileNameWithoutExtension(assemblyPath) : GetTargetFolderName(targetName);
    }

    /// <summary>Makes a path relative to the project directory, to print it, when it is in the project directory.</summary>
    public static string GetDisplayPath(string projectDirectory, string path)
    {
        ArgumentNullException.ThrowIfNull(projectDirectory);
        ArgumentNullException.ThrowIfNull(path);
        var relativePath = Path.GetRelativePath(Path.GetFullPath(projectDirectory), Path.GetFullPath(path));
        return relativePath == ".." || relativePath.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) || Path.IsPathRooted(relativePath) ? path : relativePath;
    }

    /// <summary>Writes a <c>.gitignore</c> file ignoring everything into the working directory (<c>.fuzz/</c>), if there is none.</summary>
    public static void IgnoreWorkingDirectory(string workingDirectory)
    {
        var path = Path.Combine(workingDirectory, ".gitignore");
        if (File.Exists(path))
            return;

        try
        {
            Directory.CreateDirectory(workingDirectory);
            File.WriteAllText(path, "# Created by Meziantou.FuzzTesting: the working files of the fuzzer are not committed" + Environment.NewLine + "*" + Environment.NewLine);
        }
        catch (IOException)
        {
            // Another worker created it, or the directory is read-only: the file is a convenience
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// Lists the input files of a directory and its subdirectories, sorted by path: all the files except the crash
    /// reports (<c>*.txt</c>) and the hidden files and directories (starting with <c>.</c>, e.g. <c>.instrumented</c>).
    /// Returns nothing if the directory doesn't exist.
    /// </summary>
    public static IEnumerable<string> EnumerateInputFiles(string directory)
    {
        ArgumentNullException.ThrowIfNull(directory);
        if (!Directory.Exists(directory))
            return [];

        return Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Where(file => IsInputFile(file) && !IsInHiddenDirectory(directory, file))
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    private static bool IsInHiddenDirectory(string directory, string file)
    {
        var relativeDirectory = Path.GetDirectoryName(Path.GetRelativePath(directory, file));
        return !string.IsNullOrEmpty(relativeDirectory) && relativeDirectory.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(segment => segment.StartsWith('.'));
    }

    /// <summary>Returns <see langword="false"/> for crash reports (<c>*.txt</c>) and hidden files.</summary>
    public static bool IsInputFile(string path)
    {
        var name = Path.GetFileName(path);
        return !name.StartsWith('.') && !name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Gets the crash kind from the name of a crash file (<c>&lt;kind&gt;-&lt;hash&gt;</c>, e.g. <c>stackoverflow-1ad427114a7b521f</c>).</summary>
    public static bool TryGetCrashKind(string path, out CrashKind kind)
    {
        var name = Path.GetFileName(path);
        foreach (var value in Enum.GetValues<CrashKind>())
        {
            var prefix = value.ToFileName() + "-";
            if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && name.Length > prefix.Length)
            {
                kind = value;
                return true;
            }
        }

        kind = default;
        return false;
    }

    /// <summary>
    /// Returns <see langword="true"/> for the crashes that must be reproduced in an agent process: those that kill the
    /// process (stack overflow, out of memory, fail fast...) or that only the agent detects (timeout, large allocation).
    /// </summary>
    public static bool RequiresAgent(CrashKind kind) => kind != CrashKind.Exception;
}
