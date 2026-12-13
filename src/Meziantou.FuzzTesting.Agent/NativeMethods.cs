using System.Runtime.InteropServices;

namespace Meziantou.FuzzTesting.Agent;

internal static partial class NativeMethods
{
    private const uint SemFailCriticalErrors = 0x0001;
    private const uint SemNoGpFaultErrorBox = 0x0002;

    /// <summary>Prevents Windows from showing a dialog when the agent crashes: the process must exit so the engine can continue.</summary>
    public static void DisableCrashDialogs()
    {
        if (OperatingSystem.IsWindows())
        {
            _ = SetErrorMode(SemFailCriticalErrors | SemNoGpFaultErrorBox);
        }
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")]
    private static partial uint SetErrorMode(uint mode);
}
