namespace Meziantou.FuzzTesting.Engine;

/// <summary>
/// The folders of a fuzzing project:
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
    /// The name of the folders of a target: the method name, whether the target is given as <c>Method</c>,
    /// <c>Type.Method</c> or <c>Namespace.Type.Method</c>.
    /// </summary>
    public static string GetTargetFolderName(string targetName)
    {
        ArgumentException.ThrowIfNullOrEmpty(targetName);
        var name = targetName;
        var parenthesis = name.IndexOf('(', StringComparison.Ordinal);
        if (parenthesis >= 0)
        {
            name = name[..parenthesis];
        }

        name = name[(name.LastIndexOf('.') + 1)..].Trim();
        return name.Length > 0 ? name : targetName;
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
    /// reports (<c>*.txt</c>) and the hidden files (starting with <c>.</c>). Returns nothing if the directory doesn't exist.
    /// </summary>
    public static IEnumerable<string> EnumerateInputFiles(string directory)
    {
        ArgumentNullException.ThrowIfNull(directory);
        if (!Directory.Exists(directory))
            return [];

        return Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Where(IsInputFile)
            .Order(StringComparer.Ordinal)
            .ToList();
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
