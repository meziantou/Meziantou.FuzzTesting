using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Meziantou.FuzzTesting.Agent;

/// <summary>
/// The hard memory limit of the agent on macOS, which has neither Job Objects nor cgroups: a limit on the growth of the
/// address space of the process (<c>RLIMIT_AS</c>), set by the agent itself once the runtime and the target are loaded.
/// A native or managed allocation above it fails (<see cref="OutOfMemoryException"/>) instead of growing the memory
/// until the engine's polling sees it.
/// </summary>
internal static partial class AddressSpaceLimit
{
    private const int RlimitAs = 5;

    /// <summary>
    /// The memory kept to report the out of memory (stack trace, JIT): without it, the report brings the working set over
    /// the limit, and the polling of the engine may kill the agent first. The same crash would have two hashes.
    /// </summary>
    private const long ReportMargin = 16L * 1024 * 1024;

    /// <summary>
    /// Limits the address space to its current size plus the memory the process may still use: <paramref name="limitBytes"/>
    /// minus its current working set and <see cref="ReportMargin"/> (so it is reached before the engine's check of the working set), plus
    /// <paramref name="reservedBytes"/> for the mappings the agent makes after (the stack of the target thread).
    /// Returns the error, or <see langword="null"/> when the limit is set.
    /// </summary>
    public static unsafe string? TryApply(long limitBytes, long reservedBytes)
    {
        if (!OperatingSystem.IsMacOS())
            return "only used on macOS";

        using var process = Process.GetCurrentProcess();
        var allowance = Math.Max(limitBytes - process.WorkingSet64 - ReportMargin, 64L * 1024 * 1024) + reservedBytes;
        var limit = new RLimit();
        if (GetRLimit(RlimitAs, &limit) != 0)
            return "getrlimit failed with error " + Marshal.GetLastPInvokeError();

        var current = (ulong)process.VirtualMemorySize64 + (ulong)allowance;
        if (current >= limit.Max)
            return null; // The existing limit is lower

        limit.Current = current;
        if (SetRLimit(RlimitAs, &limit) != 0)
            return "setrlimit failed with error " + Marshal.GetLastPInvokeError();

        return null;
    }

    /// <summary>Removes the limit set by <see cref="TryApply"/>, so the agent can report an out of memory.</summary>
    public static unsafe void Lift()
    {
        if (!OperatingSystem.IsMacOS())
            return;

        var limit = new RLimit();
        if (GetRLimit(RlimitAs, &limit) == 0 && limit.Current != limit.Max)
        {
            limit.Current = limit.Max;
            _ = SetRLimit(RlimitAs, &limit);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RLimit
    {
        public ulong Current;
        public ulong Max;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("libc", EntryPoint = "getrlimit", SetLastError = true)]
    private static unsafe partial int GetRLimit(int resource, RLimit* limit);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("libc", EntryPoint = "setrlimit", SetLastError = true)]
    private static unsafe partial int SetRLimit(int resource, RLimit* limit);
}
