using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Meziantou.FuzzTesting.Engine;

/// <summary>
/// A hard memory limit enforced by the operating system on the agent process: a Job Object on Windows,
/// a cgroup v2 on Linux when the current cgroup is writable. Both include unmanaged memory.
/// </summary>
internal abstract partial class ProcessMemoryLimit : IDisposable
{
    public abstract string Description { get; }

    /// <summary>The memory limit, in bytes.</summary>
    public abstract long LimitBytes { get; }

    /// <summary>
    /// The memory of the process that the limit applies to, for the periodic check of the engine. It must not reach the
    /// limit before the operating system enforces it: with a Job Object, allocations fail in the agent, which reports
    /// the out of memory with its stack trace; a check that kills the agent first would report another crash.
    /// </summary>
    public abstract long GetUsage(Process process);

    /// <summary>What <see cref="GetUsage"/> measures ("working set").</summary>
    public abstract string UsageName { get; }

    /// <summary>Creates the limit, or returns <see langword="null"/> with the reason when it is not available.</summary>
    /// <param name="limitBytes">The limit.</param>
    /// <param name="error">Why the limit is not available.</param>
    /// <param name="unsupported">
    /// <see langword="true"/> when the machine has no way to set a hard limit (macOS, Linux without cgroup v2): this is
    /// expected, not a failure to report as a warning.
    /// </param>
    public static ProcessMemoryLimit? TryCreate(long limitBytes, out string? error, out bool unsupported)
    {
        error = null;
        unsupported = false;
        try
        {
            if (OperatingSystem.IsWindows())
                return WindowsJobObject.Create(limitBytes);

            if (OperatingSystem.IsLinux())
                return LinuxCgroup.TryCreateCgroup(limitBytes, out error, out unsupported);

            error = "not supported on this operating system";
            unsupported = true;
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            error = ex.Message;
            return null;
        }
    }

    public abstract void Assign(Process process);

    public abstract void Dispose();

    private sealed partial class WindowsJobObject : ProcessMemoryLimit
    {
        private const int JobObjectExtendedLimitInformationClass = 9;
        private const uint JobObjectLimitProcessMemory = 0x100;
        private const uint JobObjectLimitDieOnUnhandledException = 0x400;
        private const uint JobObjectLimitKillOnJobClose = 0x2000;

        private readonly SafeFileHandle _handle;
        private readonly long _limit;

        private WindowsJobObject(SafeFileHandle handle, long limit)
        {
            _handle = handle;
            _limit = limit;
        }

        public override string Description => $"Job Object (process memory limit {_limit / (1024 * 1024)} MB)";

        public override long LimitBytes => _limit;

        // The process memory limit of a Job Object applies to the committed private memory, not to the working set,
        // which also counts shared pages (images, mapped files) and can be above the limit while allocations still succeed
        public override long GetUsage(Process process) => process.PrivateMemorySize64;

        public override string UsageName => "private memory";

        public static WindowsJobObject Create(long limitBytes)
        {
            var handle = CreateJobObjectW(IntPtr.Zero, null);
            if (handle.IsInvalid)
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());

            var info = new JobObjectExtendedLimitInformation
            {
                BasicLimitInformation = new JobObjectBasicLimitInformation
                {
                    LimitFlags = JobObjectLimitKillOnJobClose | JobObjectLimitDieOnUnhandledException | (limitBytes > 0 ? JobObjectLimitProcessMemory : 0),
                },
                ProcessMemoryLimit = (nuint)Math.Max(limitBytes, 0),
            };

            if (!SetInformationJobObject(handle, JobObjectExtendedLimitInformationClass, ref info, (uint)Marshal.SizeOf<JobObjectExtendedLimitInformation>()))
            {
                var error = Marshal.GetLastPInvokeError();
                handle.Dispose();
                throw new System.ComponentModel.Win32Exception(error);
            }

            return new WindowsJobObject(handle, limitBytes);
        }

        public override void Assign(Process process)
        {
            if (!AssignProcessToJobObject(_handle, process.SafeHandle))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
        }

        public override void Dispose() => _handle.Dispose();

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
        private static partial SafeFileHandle CreateJobObjectW(IntPtr attributes, string? name);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool SetInformationJobObject(SafeFileHandle job, int infoClass, ref JobObjectExtendedLimitInformation info, uint length);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);

        [StructLayout(LayoutKind.Sequential)]
        private struct JobObjectBasicLimitInformation
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public nuint MinimumWorkingSetSize;
            public nuint MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public nuint Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IoCounters
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JobObjectExtendedLimitInformation
        {
            public JobObjectBasicLimitInformation BasicLimitInformation;
            public IoCounters IoInfo;
            public nuint ProcessMemoryLimit;
            public nuint JobMemoryLimit;
            public nuint PeakProcessMemoryUsed;
            public nuint PeakJobMemoryUsed;
        }
    }

    private sealed class LinuxCgroup : ProcessMemoryLimit
    {
        private readonly string _path;
        private readonly long _limit;

        private LinuxCgroup(string path, long limit)
        {
            _path = path;
            _limit = limit;
        }

        public override string Description => $"cgroup v2 (memory.max {_limit / (1024 * 1024)} MB)";

        public override long LimitBytes => _limit;

        // The kernel kills the process at memory.max without a report: the periodic check of the working set stopping
        // it first is better, as it reports an out of memory
        public override long GetUsage(Process process) => process.WorkingSet64;

        public override string UsageName => "working set";

        public static LinuxCgroup? TryCreateCgroup(long limitBytes, out string? error, out bool unsupported)
        {
            error = null;
            unsupported = false;
            if (limitBytes <= 0)
            {
                error = "No memory limit";
                return null;
            }

            // "0::/user.slice/..." for cgroup v2
            var line = File.ReadAllLines("/proc/self/cgroup").FirstOrDefault(l => l.StartsWith("0::", StringComparison.Ordinal));
            if (line is null)
            {
                error = "cgroup v2 is not available";
                unsupported = true;
                return null;
            }

            var parent = Path.Combine("/sys/fs/cgroup", line[3..].TrimStart('/'));
            var path = Path.Combine(parent, "mzfz-" + Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(path);
            try
            {
                File.WriteAllText(Path.Combine(path, "memory.max"), limitBytes.ToString(CultureInfo.InvariantCulture));
                File.WriteAllText(Path.Combine(path, "memory.swap.max"), "0");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                TryDelete(path);
                error = ex.Message;
                return null;
            }

            return new LinuxCgroup(path, limitBytes);
        }

        public override void Assign(Process process)
        {
            File.WriteAllText(Path.Combine(_path, "cgroup.procs"), process.Id.ToString(CultureInfo.InvariantCulture));
        }

        public override void Dispose() => TryDelete(_path);

        private static void TryDelete(string path)
        {
            try
            {
                Directory.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
