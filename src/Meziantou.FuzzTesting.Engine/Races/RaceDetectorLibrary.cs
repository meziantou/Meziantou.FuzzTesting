using System.Runtime.InteropServices;

namespace Meziantou.FuzzTesting.Engine.Races;

/// <summary>Finds the native library of the race detector, and the variables that make .NET load it.</summary>
internal static class RaceDetectorLibrary
{
    /// <summary>The version of the detector that this engine understands.</summary>
    public const int Version = 1;

    public const string FolderName = "race-detector";

    /// <summary>Another library to use, for the tests and the development of the detector.</summary>
    public const string PathVariable = "MEZIANTOU_RACE_LIBRARY";

    private const string ClassId = "{65CDE301-BC68-4514-BE29-81B5C6FCAED4}";

    // MAX_PATH of Windows, with the null character
    private const int WindowsMaxPath = 260;

    // .NET 10 only reads the first prefix, and .NET 11 reads both
    private static readonly string[] s_prefixes = ["CORECLR_", "DOTNET_"];

    private static string FileName => OperatingSystem.IsWindows() ? "meziantou_race_detector.dll"
        : OperatingSystem.IsMacOS() ? "libmeziantou_race_detector.dylib"
        : "libmeziantou_race_detector.so";

    private static string SystemName => OperatingSystem.IsWindows() ? "win"
        : OperatingSystem.IsMacOS() ? "osx"
        : IsMusl() ? "linux-musl"
        : "linux";

    /// <summary>Adds the variables that load the detector in a process, and in the processes that it starts.</summary>
    /// <param name="environment">The variables of the process.</param>
    /// <param name="libraryPath">Another library to use.</param>
    /// <param name="temporaryDirectory">Where to copy the library when .NET can't load it from its own folder.</param>
    /// <exception cref="FuzzerException">The detector can't be loaded.</exception>
    public static void AddVariables(IDictionary<string, string?> environment, string? libraryPath, string temporaryDirectory)
    {
        ThrowIfDisabled(environment);
        environment["CORECLR_ENABLE_PROFILING"] = "1";
        environment["CORECLR_PROFILER"] = ClassId;
        foreach (var (variable, path) in Find(libraryPath))
        {
            environment[variable] = GetLoadablePath(path, Path.Combine(temporaryDirectory, variable));
        }
    }

    /// <summary>
    /// On Windows, .NET silently starts without the detector when its path is too long. This is common for a tool: its folder
    /// contains its name and its version twice.
    /// </summary>
    private static string GetLoadablePath(string path, string temporaryDirectory)
    {
        if (!OperatingSystem.IsWindows() || path.Length < WindowsMaxPath)
            return path;

        var copy = Path.Combine(temporaryDirectory, FileName);
        if (!File.Exists(copy))
        {
            Directory.CreateDirectory(temporaryDirectory);
            File.Copy(path, copy);
        }

        return copy;
    }

    /// <summary>The library for each architecture that this machine can run: .NET chooses the variable of its own architecture.</summary>
    private static List<(string Variable, string Path)> Find(string? libraryPath)
    {
        if (string.IsNullOrEmpty(libraryPath))
        {
            libraryPath = Environment.GetEnvironmentVariable(PathVariable);
        }

        if (!string.IsNullOrEmpty(libraryPath))
        {
            libraryPath = Path.GetFullPath(libraryPath);
            if (!File.Exists(libraryPath))
                throw new FuzzerException($"The race detector '{libraryPath}' was not found.");

            return [(GetPathVariable(RuntimeInformation.OSArchitecture), libraryPath)];
        }

        var result = new List<(string, string)>();
        foreach (var (architecture, name) in new[] { (Architecture.X64, "x64"), (Architecture.Arm64, "arm64") })
        {
            var relativePath = Path.Combine(FolderName, SystemName + "-" + name, FileName);
            foreach (var root in new[] { AppContext.BaseDirectory, Path.GetDirectoryName(typeof(RaceDetectorLibrary).Assembly.Location)! })
            {
                var path = Path.Combine(root, relativePath);
                if (File.Exists(path))
                {
                    result.Add((GetPathVariable(architecture), path));
                    break;
                }
            }
        }

        if (result.Count == 0)
            throw new FuzzerException($"The race detector doesn't support this machine, or it is not installed: no library for {RuntimeInformation.RuntimeIdentifier} in the '{FolderName}' folder.");

        return result;
    }

    private static string GetPathVariable(Architecture architecture) => architecture switch
    {
        Architecture.X64 => "CORECLR_PROFILER_PATH_64",
        Architecture.Arm64 => "CORECLR_PROFILER_PATH_ARM64",
        _ => throw new FuzzerException($"The race detector doesn't support this architecture: {architecture}. It needs an x64 or Arm64 process."),
    };

    /// <summary>.NET starts without the detector when its configuration forbids it, and only says it in some cases.</summary>
    private static void ThrowIfDisabled(IDictionary<string, string?> environment)
    {
        foreach (var prefix in s_prefixes)
        {
            if (environment.TryGetValue(prefix + "ENABLE_PROFILING", out var enabled) && enabled == "1" &&
                (!environment.TryGetValue(prefix + "PROFILER", out var profiler) || !string.Equals(profiler, ClassId, StringComparison.OrdinalIgnoreCase)))
            {
                throw new FuzzerException($"Another profiler is configured ({prefix}ENABLE_PROFILING=1, {prefix}PROFILER={profiler}): .NET can only load one, so the race detector can't be used. Remove these environment variables.");
            }
        }

        foreach (var name in new[] { "DOTNET_EnableDiagnostics", "DOTNET_EnableDiagnostics_Profiler", "COMPlus_EnableDiagnostics", "COMPlus_EnableDiagnostics_Profiler" })
        {
            if (environment.TryGetValue(name, out var value) && value?.Trim() is "0" or "0x0")
                throw new FuzzerException($"{name}=0 disables the profilers of .NET, so the race detector can't be used. Remove this environment variable.");
        }
    }

    private static bool IsMusl()
        => OperatingSystem.IsLinux() &&
           (RuntimeInformation.RuntimeIdentifier.Contains("musl", StringComparison.Ordinal) ||
            RuntimeInformation.RuntimeIdentifier.StartsWith("alpine", StringComparison.Ordinal));
}
