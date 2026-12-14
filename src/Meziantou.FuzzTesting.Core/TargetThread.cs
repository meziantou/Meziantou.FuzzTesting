using System.Runtime.InteropServices;

namespace Meziantou.FuzzTesting.Core;

/// <summary>Creates the threads that run a fuzz target.</summary>
public static partial class TargetThread
{
    /// <summary>
    /// The stack Windows keeps to handle a stack overflow. A release build of the runtime only reserves some on the main
    /// thread. On the others, an overflow leaves 12 KB below the saved registers on x64, of which the last page is not usable,
    /// and the runtime needs 7.5 KB of the 8 KB left. The size of the saved registers depends on the CPU: with a bit more,
    /// the handler overflows too, and the process dies with an access violation exit code and nothing on stderr.
    /// </summary>
    internal const int StackOverflowReserve = 64 * 1024;

    /// <summary>Creates a thread with <paramref name="stackSizeKB"/> of stack, on which the runtime can report a stack overflow.</summary>
    public static Thread Create(Action start, int stackSizeKB)
    {
        ArgumentNullException.ThrowIfNull(start);

        // The reserve is in addition to the stack of the target: a stack overflow happens at the same depth
        var stackSize = stackSizeKB * 1024L + (OperatingSystem.IsWindows() ? StackOverflowReserve : 0);
        return new Thread(
            () =>
            {
                ReserveStackForOverflow();
                start();
            },
            maxStackSize: (int)Math.Min(stackSize, int.MaxValue))
        {
            Name = "Fuzz target",
        };
    }

    private static void ReserveStackForOverflow()
    {
        if (!OperatingSystem.IsWindows())
            return;

        // Not an error when it fails: the target can run, only the report of a stack overflow is less reliable
        var size = (uint)StackOverflowReserve;
        _ = SetThreadStackGuarantee(ref size);
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")]
    private static partial int SetThreadStackGuarantee(ref uint stackSizeInBytes);
}
