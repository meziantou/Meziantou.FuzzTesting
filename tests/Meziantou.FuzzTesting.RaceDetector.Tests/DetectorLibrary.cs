using System.Runtime.InteropServices;

namespace Meziantou.FuzzTesting.RaceDetector.Tests;

/// <summary>The native library of the detector, which needs Rust: see src/race-detector/README.md.</summary>
internal static class DetectorLibrary
{
    private const string PathVariable = "MEZIANTOU_RACE_TEST_LIBRARY";

    /// <summary>The path of the library. Without it, the test is skipped on a development machine and fails on CI.</summary>
    public static string GetPath()
    {
        var configured = Environment.GetEnvironmentVariable(PathVariable);
        var path = string.IsNullOrEmpty(configured) ? FindInRepository() : configured;
        if (File.Exists(path))
        {
            return path;
        }

        var message = $"The race detector is not built (expected: '{path}'). Run 'cargo build --release' in src/race-detector";
        Assert.SkipWhen(string.IsNullOrEmpty(configured) && !IsContinuousIntegration(), message);
        throw new FileNotFoundException(message, path);
    }

    private static bool IsContinuousIntegration() => string.Equals(Environment.GetEnvironmentVariable("CI"), "true", StringComparison.OrdinalIgnoreCase);

    private static string FindInRepository()
    {
        var name = OperatingSystem.IsWindows() ? "meziantou_race_detector.dll"
            : OperatingSystem.IsMacOS() ? "libmeziantou_race_detector.dylib"
            : "libmeziantou_race_detector.so";
        for (var directory = AppContext.BaseDirectory; directory is not null; directory = Path.GetDirectoryName(directory))
        {
            var crate = Path.Combine(directory, "src", "race-detector");
            if (Directory.Exists(crate))
            {
                return Path.Combine(crate, "target", "release", name);
            }
        }

        return name;
    }

    /// <summary>The name of the variable that gives the library to .NET depends on the architecture.</summary>
    public static string RuntimeVariable => RuntimeInformation.ProcessArchitecture is Architecture.Arm64 ? "CORECLR_PROFILER_PATH_ARM64" : "CORECLR_PROFILER_PATH_64";
}
