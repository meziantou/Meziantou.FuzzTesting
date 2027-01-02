using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Text;
using Meziantou.FuzzTesting.Core;
using Meziantou.FuzzTesting.Engine.Fuzzing;

namespace Meziantou.FuzzTesting.Engine;

/// <summary>
/// Runs a fuzz target in a child process. The input and the coverage are exchanged through shared memory and
/// the commands through a named pipe. When the process dies (crash, timeout, memory limit), the next call to
/// <see cref="Run"/> starts a new one.
/// </summary>
public sealed class AgentProcess : IFuzzExecutor
{
    // The start of the output holds the error (e.g. "Stack overflow."), the end the outermost frames: keep both
    private const int MaxOutputHeadLength = 256 * 1024;
    private const int MaxOutputTailLength = 256 * 1024;
    private static readonly TimeSpan SlowMemoryPollInterval = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan FastMemoryPollInterval = TimeSpan.FromMilliseconds(2);

    // The runtime prints "Stack overflow." then the stack and exits. With small thread stacks it sometimes hangs after
    // the first line: the agent is killed when it doesn't exit within this delay.
    private static readonly TimeSpan StackOverflowExitDelay = TimeSpan.FromSeconds(3);

    // The line the runtime prints on stderr on a stack overflow. Only this exact line is trusted: the target may write
    // anything to stderr.
    private const string StackOverflowLine = "Stack overflow.";
    private const int MemoryCheckInterval = 500;
    private const int PipeBufferSize = 64 * 1024;
    private const long DeadlineExpired = -1;

    private readonly AgentProcessOptions _options;
    private readonly string _workDirectory;
    private readonly bool _ownsWorkDirectory;
    private readonly SharedMemory _memory;
    private readonly string _agentPath;
    private readonly string _runtimeConfigPath;
    private readonly StringBuilder _output = new();
    private readonly StringBuilder _outputTail = new();
    private readonly Lock _outputLock = new();

    // Process isn't thread-safe: while the watchdog refreshes it, the process looks like it is still running, and
    // Process.ExitCode throws. The watchdog holds the lock while it uses the process, and the engine while it attaches,
    // detaches or reads it. Once detached (_process is null), the process belongs to the engine. Never wait for the exit
    // of the process with the lock: the watchdog could not kill it
    private readonly Lock _processInfoLock = new();
    private readonly Thread _watchdog;
    private readonly List<string> _warnings = [];

    // The warnings about the machine (e.g. no hard memory limit on this OS) are the same for every agent: they are
    // logged once per process, not once per worker or per concolic agent
    private static readonly HashSet<string> s_loggedMachineWarnings = new(StringComparer.Ordinal);

    // The shared memory of the agents is in memory (tmpfs) on Linux, so it doesn't write the coverage map to the disk
    private const string LinuxSharedMemoryDirectory = "/dev/shm";

    // The files of the engines that were killed are deleted once per process, by the first agent
    private static int s_unusedSharedMemoryFilesDeleted;

    private Process? _process;
    private NamedPipeServerStream? _pipe;
    private ProtocolStream? _protocol;
    private ProcessMemoryLimit? _memoryLimit;
    private bool _memoryLimitUnavailable;

    // Why the machine has no hard limit (e.g. macOS), shown in MemoryLimitDescription: this is expected, so it is not
    // a warning
    private string? _memoryLimitUnsupportedReason;
    private LaunchSettings? _launchSettings;

    // The timestamp when the current execution or startup times out, 0 when none is running, or DeadlineExpired once
    // the watchdog claimed it to kill the agent (so the thread waiting for the agent knows the kill is coming)
    private long _deadline;
    private long _stackOverflowTimestamp;
    private volatile bool _stackOverflowDetected;
    private volatile KillReason _killReason;
    private volatile bool _disposed;
    private bool _coverageDirty = true;
    private long _executionsSinceStart;
    private long _nextMemoryCheck = MemoryCheckInterval;
    private volatile bool _batchRunning;
    private int _watchdogBatchIndex;
    private long _omittedOutputLines;
    private TimeSpan _memoryPollInterval = SlowMemoryPollInterval;
    private readonly AdaptiveSpin _spin;

    private AgentProcess(AgentProcessOptions options)
    {
        _options = options;
        _agentPath = options.AgentPath ?? AgentLocator.GetDefaultAgentPath();
        if (options.WorkDirectory is null)
        {
            _workDirectory = Directory.CreateTempSubdirectory("mzfz-").FullName;
            _ownsWorkDirectory = true;
        }
        else
        {
            _workDirectory = options.WorkDirectory;
            Directory.CreateDirectory(_workDirectory);
        }

        _memory = CreateSharedMemory(options);
        _memory.ValueProfile = options.ValueProfile;
        _runtimeConfigPath = TargetRuntimeConfig.GetOrCreate(options.TargetAssemblyPath, _workDirectory);
        _spin = new AdaptiveSpin(options.SpinWaitMicroseconds ?? AgentProcessOptions.GetDefaultSpinWaitMicroseconds(agentCount: 1));
        unsafe
        {
            _memory.Control->AgentSpinMicroseconds = _spin.MaxMicroseconds;
        }

        _watchdog = new Thread(WatchdogLoop) { IsBackground = true, Name = "Fuzz agent watchdog" };
        _watchdog.Start();
    }

    private SharedMemory CreateSharedMemory(AgentProcessOptions options)
    {
        var name = SharedMemory.AgentFilePrefix + Guid.NewGuid().ToString("N") + SharedMemory.AgentFileExtension;
        if (OperatingSystem.IsLinux() && Directory.Exists(LinuxSharedMemoryDirectory))
        {
            if (Interlocked.Exchange(ref s_unusedSharedMemoryFilesDeleted, 1) == 0)
            {
                var deleted = SharedMemory.DeleteUnusedFiles(LinuxSharedMemoryDirectory);
                if (deleted > 0)
                {
                    options.Log?.Invoke(string.Create(CultureInfo.InvariantCulture, $"INFO: Deleted {deleted} shared memory file(s) of fuzzers that were killed from {LinuxSharedMemoryDirectory}"));
                }
            }

            try
            {
                return Create(Path.Combine(LinuxSharedMemoryDirectory, name));
            }
            catch (IOException)
            {
                // The space is reserved when the file is created (see SharedMemory.Create). Each agent takes about 15 MB
                // with the default maximum length (1 MB), and a worker has two agents once concolic execution starts. The
                // message is the same for every agent, so it is logged once
                AddWarning($"{LinuxSharedMemoryDirectory} has no room for the shared memory of the agents: it is in the work directory instead, written back to the disk by the system. Give {LinuxSharedMemoryDirectory} about 32 MB per worker (Docker: --shm-size).", oncePerProcess: true);
            }
        }

        return Create(Path.Combine(_workDirectory, name));

        SharedMemory Create(string path) => SharedMemory.Create(path, options.MaxInputLength, options.CoverageSize, blockTraceSize: options.BlockTraceSize, symbolicNodeCapacity: options.SymbolicNodeCapacity, symbolicBranchCapacity: options.SymbolicBranchCapacity, batchCapacity: options.BatchCapacity);
    }

    private enum KillReason
    {
        None,
        Timeout,
        Memory,
        StackOverflow,
        Requested,
    }

    /// <summary>Information about the target, available once the agent started.</summary>
    public FuzzTargetInfo TargetInfo { get; private set; } = new();

    /// <summary>The shared memory (coverage map, cmp log, read log of the last execution).</summary>
    public SharedMemory Memory => _memory;

    /// <summary>
    /// Returns the features of the coverage map of the last execution (see <see cref="CoverageFeedback.GetFeatures"/>)
    /// and clears the map in the same pass, so the next <see cref="Run"/> doesn't clear the whole map again. The list is
    /// reused by the next call of the feedback.
    /// </summary>
    public List<int> TakeCoverageFeatures(CoverageFeedback feedback)
    {
        ArgumentNullException.ThrowIfNull(feedback);
        var features = feedback.GetFeaturesAndClear(_memory.Coverage);
        _coverageDirty = false;
        return features;
    }

    public TimeSpan Timeout { get; private set; }

    public int MemoryLimitMB => _launchSettings?.MemoryLimitMB ?? 0;

    public int MallocLimitMB => _launchSettings?.MallocLimitMB ?? 0;

    public int StackSizeKB => _launchSettings?.StackSizeKB ?? 0;

    /// <summary>Number of agent processes started.</summary>
    public int ProcessStartCount { get; private set; }

    /// <summary>Number of times the agent was restarted because its memory kept growing.</summary>
    public int RecycleCount { get; private set; }

    public long ExecutionCount { get; private set; }

    public bool IsRunning => _process is not null;

    /// <summary>Process id of the current agent, or 0.</summary>
    public int ProcessId => _process?.Id ?? 0;

    public IReadOnlyList<string> Warnings => _warnings;

    /// <summary>How the memory limit is enforced (e.g. Job Object, cgroup, polling).</summary>
    public string MemoryLimitDescription { get; private set; } = "";

    /// <summary>The number that identifies the next inputs in the reports of the race detector.</summary>
    internal unsafe long InputNumber
    {
        get => _memory.Control->InputNumber;
        set => _memory.Control->InputNumber = value;
    }

    /// <summary>
    /// The limit of the process, which is the one of the target and what the race detector needs for itself: its memory
    /// isn't counted against the target. 0: no limit.
    /// </summary>
    private int ProcessMemoryLimitMB => GetProcessMemoryLimitMB(MemoryLimitMB);

    private int GetProcessMemoryLimitMB(int memoryLimitMB) => memoryLimitMB <= 0 ? 0 : memoryLimitMB + (_options.RaceDetector?.ReservedMemoryMB ?? 0);

    /// <summary>Starts the agent and loads the target.</summary>
    /// <exception cref="FuzzTargetException">The target is not found or is invalid.</exception>
    public static AgentProcess Start(AgentProcessOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var agent = new AgentProcess(options);
        try
        {
            agent.EnsureStarted();
            return agent;
        }
        catch
        {
            agent.Dispose();
            throw;
        }
    }

    /// <summary>Runs one input.</summary>
    public ExecutionResult Run(ReadOnlySpan<byte> input, RunFlags flags = RunFlags.None)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (input.Length > _options.MaxInputLength)
            input = input[.._options.MaxInputLength];

        EnsureStarted();
        _memory.SetInput(input);
        return RunRequest(flags);
    }

    /// <summary>
    /// Runs the inputs added to the batch region of <see cref="Memory"/> (<see cref="SharedMemory.ClearBatch"/>,
    /// <see cref="SharedMemory.TryAddBatchInput"/>) in one round trip. The agent stops at the first input that fails or
    /// may hit new features (see <see cref="SharedMemory.PublishFeatures"/>): the inputs before it ran without finding
    /// anything. The coverage of the input it stopped at is in the map when it is interesting. <see cref="RunFlags.CmpLog"/>
    /// applies to the first input only. The timeout applies to each input.
    /// </summary>
    public unsafe BatchResult RunBatch(RunFlags flags = RunFlags.None)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var count = _memory.BatchCount;
        if (count == 0)
            throw new InvalidOperationException("The batch is empty");

        if ((flags & (RunFlags.Mutate | RunFlags.Symbolic | RunFlags.TrackReads)) != RunFlags.None)
            throw new ArgumentException("A batch can only record the comparisons", nameof(flags));

        EnsureStarted();
        var control = _memory.Control;
        control->BatchIndex = 0;
        control->BatchInteresting = 0;
        Volatile.Write(ref _watchdogBatchIndex, 0);
        _batchRunning = true;
        ExecutionResult result;
        try
        {
            result = RunRequest(flags | RunFlags.Batch);
        }
        finally
        {
            _batchRunning = false;
        }

        // The agent writes the index before running each input: it is known even when the process died
        var index = Math.Clamp(Volatile.Read(ref control->BatchIndex), 0, count - 1);
        var interesting = result.Status == ExecutionStatus.Success && control->BatchInteresting != 0;
        if (result.Status == ExecutionStatus.Success && !interesting)
        {
            // The agent cleared the map after each input
            _coverageDirty = false;
        }

        ExecutionCount += index;
        _executionsSinceStart += index;
        return new BatchResult(index, interesting, result);
    }

    /// <inheritdoc/>
    public void PublishFeatures(ReadOnlySpan<int> features, int length) => _memory.PublishFeatures(features, length);

    private unsafe ExecutionResult RunRequest(RunFlags flags)
    {
        // Cleared here rather than by the agent: the lines of the map stay in the cache of the engine, and only the
        // lines the target writes move between the processes. Not needed when the features of the previous execution
        // were read with TakeCoverageFeatures, which clears the map in the same pass.
        if (_coverageDirty)
        {
            _memory.Coverage.Clear();
        }

        _coverageDirty = true;
        ClearOutput();
        ExecutionCount++;
        _executionsSinceStart++;

        var start = Stopwatch.GetTimestamp();
        Volatile.Write(ref _deadline, start + (long)(Timeout.TotalSeconds * Stopwatch.Frequency));
        Message? message;
        var inlineResult = false;
        bool timedOut;
        try
        {
            inlineResult = Execute(flags, out message);
        }
        catch (IOException)
        {
            message = null;
        }
        finally
        {
            timedOut = Interlocked.Exchange(ref _deadline, 0) == DeadlineExpired;
        }

        var elapsed = Stopwatch.GetElapsedTime(start);
        if (timedOut)
        {
            // The watchdog is killing the agent, even if the execution completed at the same time: it went past the
            // timeout, and the agent can't be used for the next input
            _killReason = KillReason.Timeout;
            message = null;
            inlineResult = false;
        }

        if (inlineResult)
        {
            var control = _memory.Control;
            var duration = TimeSpan.FromTicks(control->ElapsedTicks);
            var allocated = control->AllocatedBytes;
            var ignored = (ExecutionOutcome)control->Outcome == ExecutionOutcome.IgnoredException;
            if (_executionsSinceStart >= _nextMemoryCheck)
            {
                RecycleIfMemoryGrew();
            }

            return new ExecutionResult { Status = ExecutionStatus.Success, Duration = duration, AllocatedBytes = allocated, IgnoredException = ignored };
        }

        if (message is null)
            return new ExecutionResult { Status = ExecutionStatus.Crash, Duration = elapsed, Crash = HandleProcessDeath(crashReport: null) };

        if (message.Value.Type == MessageType.Crash)
            return new ExecutionResult { Status = ExecutionStatus.Crash, Duration = elapsed, Crash = HandleProcessDeath(message.Value.GetReport()) };

        var report = message.Value.GetReport();
        var result = report.Outcome switch
        {
            ExecutionOutcome.Success => new ExecutionResult { Status = ExecutionStatus.Success, Duration = report.Elapsed, AllocatedBytes = report.AllocatedBytes },
            ExecutionOutcome.IgnoredException => new ExecutionResult { Status = ExecutionStatus.Success, Duration = report.Elapsed, AllocatedBytes = report.AllocatedBytes, IgnoredException = true },
            ExecutionOutcome.MutatorError => new ExecutionResult { Status = ExecutionStatus.MutatorError, MutatorError = report.StackTrace ?? report.ExceptionMessage },
            ExecutionOutcome.LargeAllocation => Crash(report, CrashAnalyzer.FromException(CrashKind.LargeAllocation, null, report.ExceptionMessage, null, GetOutput())),
            ExecutionOutcome.OutOfMemory => Crash(report, CrashAnalyzer.FromException(CrashKind.OutOfMemory, report.ExceptionType, report.ExceptionMessage, report.StackTrace, GetOutput())),
            _ => Crash(report, CrashAnalyzer.FromException(CrashKind.Exception, report.ExceptionType, report.ExceptionMessage, report.StackTrace, GetOutput())),
        };

        if (report.Outcome == ExecutionOutcome.OutOfMemory)
        {
            // The agent exits after an out of memory: start a new one for the next execution
            StopProcess(graceful: true);
        }
        else if (_executionsSinceStart >= _nextMemoryCheck)
        {
            RecycleIfMemoryGrew();
        }

        return result;

        static ExecutionResult Crash(ExecutionReport report, CrashInfo crash) => new() { Status = ExecutionStatus.Crash, Duration = report.Elapsed, AllocatedBytes = report.AllocatedBytes, Crash = crash };
    }

    /// <summary>
    /// Hands the input over to the agent and waits for the result (see <see cref="ExecutionControl"/>). Returns
    /// <see langword="true"/> when the result is a success stored in the control block; otherwise
    /// <paramref name="message"/> is the <see cref="MessageType.Done"/> or <see cref="MessageType.Crash"/> message, or
    /// <see langword="null"/> when the agent died.
    /// </summary>
    private unsafe bool Execute(RunFlags flags, out Message? message)
    {
        var control = _memory.Control;
        var protocol = _protocol!;
        control->RequestFlags = (int)flags;
        // One response per request: the sequences are reset when an agent starts
        var expected = Interlocked.Increment(ref control->RequestSequence);
        if (Volatile.Read(ref control->AgentWaiting) == 1 && Interlocked.CompareExchange(ref control->AgentWaiting, 0, 1) == 1)
        {
            protocol.Write(MessageType.Wake);
        }

        _spin.Start();
        var spinMicroseconds = _spin.CurrentMicroseconds;
        while (true)
        {
            if (ExecutionControl.SpinUntil(ref control->ResponseSequence, expected, spinMicroseconds))
            {
                _spin.Complete();
                return ReadResponse(control, protocol, out message);
            }

            Interlocked.Exchange(ref control->EngineWaiting, 1);
            if (Volatile.Read(ref control->ResponseSequence) >= expected)
            {
                // The agent may have seen the flag and sent a wake: it is skipped by a later read
                Interlocked.Exchange(ref control->EngineWaiting, 0);
                _spin.Complete();
                return ReadResponse(control, protocol, out message);
            }

            message = protocol.Read();
            if (message is null)
                return false;

            switch (message.Value.Type)
            {
                case MessageType.Crash:
                    Interlocked.Exchange(ref control->EngineWaiting, 0);
                    return false;

                case MessageType.Done:
                    // Sent before the sequence changes
                    Interlocked.Exchange(ref control->EngineWaiting, 0);
                    _spin.Complete();
                    return false;
            }

            // Wake (or a stale wake): check the sequence again, without spinning
            spinMicroseconds = 0;
        }
    }

    /// <summary>Resets the control block before an agent starts: the previous one may have died during an execution.</summary>
    private unsafe void ResetControl()
    {
        var control = _memory.Control;
        control->RequestSequence = 0;
        control->ResponseSequence = 0;
        control->AgentWaiting = 0;
        control->EngineWaiting = 0;
        control->ResponseOnPipe = 0;
        Thread.MemoryBarrier();
    }

    private static unsafe bool ReadResponse(ExecutionControl* control, ProtocolStream protocol, out Message? message)
    {
        if (control->ResponseOnPipe == 0)
        {
            message = null;
            return true;
        }

        // The message was written before the sequence changed. Skip the stale wakes.
        do
        {
            message = protocol.Read();
        }
        while (message is { Type: MessageType.Wake });

        return false;
    }

    /// <summary>
    /// Mutates the input with the custom mutator of the target (see <see cref="FuzzTargetInfo.CustomMutator"/>), then
    /// runs the result, in a single round trip. With <paramref name="crossOver"/>, the mutator combines the input with
    /// <paramref name="other"/>. The mutated input is in <see cref="SharedMemory.Input"/> of <see cref="Memory"/> after the
    /// call (unless the status is <see cref="ExecutionStatus.MutatorError"/>).
    /// </summary>
    public unsafe ExecutionResult RunMutated(ReadOnlySpan<byte> input, int maxSize, int seed, ReadOnlySpan<byte> other = default, bool crossOver = false, RunFlags flags = RunFlags.None)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var control = _memory.Control;
        control->MutationSeed = seed;
        control->MutationMaxSize = Math.Clamp(maxSize, 0, _options.MaxInputLength);
        control->MutationApplied = 0;
        flags |= RunFlags.Mutate;
        if (crossOver)
        {
            _memory.SetSecondaryInput(other.Length > _options.MaxInputLength ? other[.._options.MaxInputLength] : other);
            flags |= RunFlags.CrossOver;
        }

        var result = Run(input, flags);
        if (result.IsCrash && Volatile.Read(ref control->MutationApplied) == 0)
        {
            // The agent died (or timed out) in the mutator, not in the target
            var crash = result.Crash!;
            return new ExecutionResult { Status = ExecutionStatus.MutatorError, Duration = result.Duration, MutatorError = $"The custom mutator crashed the process ({crash.Kind.ToFileName()}): {(crash.ExceptionType + " " + crash.Message).Trim()}" };
        }

        return result;
    }

    /// <summary>Stops the current agent process. The next execution starts a new one.</summary>
    public void Restart() => StopProcess(graceful: true);

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        StopProcess(graceful: true);
        _watchdog.Join(TimeSpan.FromSeconds(1));
        _memory.Dispose();
        _memoryLimit?.Dispose();
        TryDeleteFile(_memory.Path);
        if (_ownsWorkDirectory)
        {
            try
            {
                Directory.Delete(_workDirectory, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private void EnsureStarted()
    {
        if (_process is not null)
            return;

        var settings = ComputeLaunchSettings(info: _launchSettings is null ? null : TargetInfo);
        StartProcess(settings);

        // The target may define its own limits: apply them (they are only known once the target is loaded)
        var expected = ComputeLaunchSettings(TargetInfo);
        if (expected != settings)
        {
            StopProcess(graceful: true);
            StartProcess(expected);
        }
    }

    /// <summary>The race detector makes the target slower: this is not a timeout of the target.</summary>
    private int SlowdownFactor => _options.RaceDetector is null ? 1 : Races.RaceDetectorSession.TimeoutFactor;

    private LaunchSettings ComputeLaunchSettings(FuzzTargetInfo? info)
    {
        var memoryLimit = _options.MemoryLimitMB ?? (info?.MemoryLimitMB > 0 ? info.MemoryLimitMB : AgentProcessOptions.DefaultMemoryLimitMB);
        // The code added by the race detector allocates objects to look at generic values: they can't be told from those of the target
        var mallocLimit = _options.RaceDetector is not null ? -1 : _options.MallocLimitMB ?? (info?.MallocLimitMB > 0 ? info.MallocLimitMB : memoryLimit);
        var stackSize = _options.StackSizeKB ?? (info?.StackSizeKB > 0 ? info.StackSizeKB : 1024);
        return new LaunchSettings(memoryLimit, mallocLimit, stackSize);
    }

    private void StartProcess(LaunchSettings settings)
    {
        _launchSettings = settings;
        _killReason = KillReason.None;
        Volatile.Write(ref _stackOverflowTimestamp, 0);
        _stackOverflowDetected = false;
        _executionsSinceStart = 0;
        _nextMemoryCheck = MemoryCheckInterval;
        ClearOutput();

        ResetControl();
        _coverageDirty = true;
        var pipeName = "mzfz-" + Guid.NewGuid().ToString("N")[..20];
        _pipe = CreatePipe(pipeName);

        var startInfo = new ProcessStartInfo(DotNetHost.Path)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            RedirectStandardInput = true,
            WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(_options.TargetAssemblyPath)),
        };

        startInfo.ArgumentList.Add("exec");
        startInfo.ArgumentList.Add("--runtimeconfig");
        startInfo.ArgumentList.Add(_runtimeConfigPath);
        startInfo.ArgumentList.Add(_agentPath);
        startInfo.ArgumentList.Add("--assembly");
        startInfo.ArgumentList.Add(Path.GetFullPath(_options.TargetAssemblyPath));
        if (!string.IsNullOrEmpty(_options.TargetName))
        {
            startInfo.ArgumentList.Add("--target");
            startInfo.ArgumentList.Add(_options.TargetName);
        }

        startInfo.ArgumentList.Add("--shared-memory");
        startInfo.ArgumentList.Add(_memory.Path);
        startInfo.ArgumentList.Add("--pipe");
        startInfo.ArgumentList.Add(pipeName);
        startInfo.ArgumentList.Add("--stack-size-kb");
        startInfo.ArgumentList.Add(settings.StackSizeKB.ToString(CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add("--malloc-limit-mb");
        startInfo.ArgumentList.Add(settings.MallocLimitMB > 0 ? settings.MallocLimitMB.ToString(CultureInfo.InvariantCulture) : "-1");
        if (OperatingSystem.IsMacOS() && settings.MemoryLimitMB > 0)
        {
            // No Job Object or cgroup on macOS: the agent limits the growth of its address space itself
            startInfo.ArgumentList.Add("--address-space-limit-mb");
            startInfo.ArgumentList.Add(GetProcessMemoryLimitMB(settings.MemoryLimitMB).ToString(CultureInfo.InvariantCulture));
        }

        startInfo.Environment["DOTNET_DbgEnableMiniDump"] = "0";
        startInfo.Environment["DOTNET_EnableCrashReport"] = "0";
        startInfo.Environment["DOTNET_gcServer"] = "0";
        if (settings.MemoryLimitMB > 0)
        {
            // Managed allocations fail with an OutOfMemoryException before the hard limit is reached
            var heapLimit = (long)settings.MemoryLimitMB * 1024 * 1024 * 3 / 4;
            startInfo.Environment["DOTNET_GCHeapHardLimit"] = heapLimit.ToString("X", CultureInfo.InvariantCulture);
        }

        foreach (var (key, value) in _options.EnvironmentVariables)
        {
            startInfo.Environment[key] = value;
        }

        if (_options.RaceDetector is { } detector)
        {
            startInfo.ArgumentList.Add("--race-detector");
            startInfo.ArgumentList.Add(Races.RaceDetectorLibrary.Version.ToString(CultureInfo.InvariantCulture));
            detector.AddVariables(startInfo.Environment);
        }

        var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        process.ErrorDataReceived += (_, e) => AppendOutput(e.Data);
        process.OutputDataReceived += (_, e) => { };
        process.Start();
        process.BeginErrorReadLine();
        process.BeginOutputReadLine();
        ProcessStartCount++;
        lock (_processInfoLock)
        {
            _process = process;
            ApplyMemoryLimit(process, settings);
        }

        Volatile.Write(ref _deadline, Stopwatch.GetTimestamp() + (long)(_options.StartupTimeout.TotalSeconds * SlowdownFactor * Stopwatch.Frequency));
        Message? message = null;
        try
        {
            if (WaitForConnection(_pipe, pipeName, process))
            {
                _protocol = new ProtocolStream(_pipe);
                message = _protocol.Read();
            }
        }
        catch (IOException)
        {
        }
        finally
        {
            if (Interlocked.Exchange(ref _deadline, 0) == DeadlineExpired)
            {
                // The watchdog is killing the agent, even if it became ready at the same time
                _killReason = KillReason.Timeout;
                message = null;
            }
        }

        if (message is { Type: MessageType.Ready })
        {
            TargetInfo = message.Value.GetTargetInfo();
            Timeout = _options.Timeout ?? (TargetInfo.TimeoutMs > 0 ? TimeSpan.FromMilliseconds(TargetInfo.TimeoutMs) : AgentProcessOptions.DefaultTimeout);
            Timeout *= SlowdownFactor;
            OnAgentMemoryLimit(TargetInfo);
            return;
        }

        var timedOut = _killReason == KillReason.Timeout;
        StopProcess(graceful: false);
        if (message is { Type: MessageType.Error })
            throw new FuzzTargetException(message.Value.GetString());

        throw new InvalidOperationException((timedOut ? "The agent did not start in time." : "The agent exited before loading the target.") + Environment.NewLine + GetOutput());
    }

    internal static NamedPipeServerStream CreatePipe(string pipeName)
    {
        // Synchronous pipe: the reads and writes of each execution are blocking calls. With an asynchronous pipe, a
        // synchronous read waits for a completion dispatched by the thread pool, and stalls for seconds (reported as a
        // timeout) when the thread pool is busy, e.g. with parallel workers or tests.
        // The buffers matter on Windows: without them, a write blocks until the other side reads. A wake can be sent to a
        // side that doesn't read it (see ExecutionControl): the agent would be blocked on the wake, and the engine on the
        // exit message, forever.
        // Not on Unix, where the pipe is a socket that always has kernel buffers: there, WaitForConnection applies the
        // sizes to the accepted socket, and macOS rejects it (EINVAL) once the agent has closed its end. An agent that
        // writes its error (the target is not found) and exits before the connection is accepted would be reported as
        // exiting without a message.
        var bufferSize = OperatingSystem.IsWindows() ? PipeBufferSize : 0;
        return new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.None, bufferSize, bufferSize);
    }

    /// <summary>
    /// Waits for the agent to connect to the pipe, on a dedicated thread (not the thread pool, which may be busy).
    /// Returns <see langword="false"/> if the agent exited first (or was killed by the startup timeout).
    /// </summary>
    private bool WaitForConnection(NamedPipeServerStream pipe, string pipeName, Process process)
    {
        // Not disposed: the thread may still set it after a timeout below
#pragma warning disable CA2000 // Dispose objects before losing scope
        var done = new ManualResetEventSlim();
#pragma warning restore CA2000
        var connected = false;
        var thread = new Thread(() =>
        {
            try
            {
                pipe.WaitForConnection();
                connected = true;
            }
            catch (Exception)
            {
                // Not connected. Any exception: an unhandled one would kill the process, and the exception depends on
                // the platform when the pipe is disposed during the wait (e.g. SocketException on Unix)
            }
            finally
            {
                done.Set();
            }
        })
        {
            IsBackground = true,
            Name = "Fuzz agent connection",
        };
        thread.Start();

        while (!done.Wait(50))
        {
            bool hasExited;
            lock (_processInfoLock)
            {
                hasExited = process.HasExited;
            }

            if (hasExited)
            {
                // Release the waiting thread with a connection of our own: the pipe is not used, the agent is dead
                try
                {
                    using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut);
                    client.Connect(1000);
                }
                catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
                {
                }

                // The agent may have connected, written its message (the target is not found) and exited before this
                // loop saw the connection: the message is still in the pipe. Its connection is accepted before ours
                // (queued first), so the wait returns quickly; the bound is generous for a loaded machine, where the
                // thread may not have run yet.
                return done.Wait(TimeSpan.FromSeconds(10)) && connected;
            }
        }

        // The agent may connect and die right after: the next read of the pipe reports it
        return connected;
    }

    private void ApplyMemoryLimit(Process process, LaunchSettings settings)
    {
        if (settings.MemoryLimitMB <= 0)
        {
            MemoryLimitDescription = "none";
            return;
        }

        var limitBytes = (long)GetProcessMemoryLimitMB(settings.MemoryLimitMB) * 1024 * 1024;
        if (_memoryLimit is not null && _memoryLimit.LimitBytes != limitBytes)
        {
            // The target defines its own limit (only known once a first agent loaded it). The previous agent has
            // exited, so the limit it was assigned to can be replaced.
            _memoryLimit.Dispose();
            _memoryLimit = null;
        }

        if (_memoryLimit is null && !_memoryLimitUnavailable)
        {
            _memoryLimit = ProcessMemoryLimit.TryCreate(limitBytes, out var error, out var unsupported);
            if (_memoryLimit is null)
            {
                _memoryLimitUnavailable = true;
                if (unsupported)
                {
                    _memoryLimitUnsupportedReason = error;
                }
                else
                {
                    AddWarning($"Hard memory limit not available ({error}): the memory of the agent is checked periodically instead", oncePerProcess: true);
                }
            }
        }

        try
        {
            _memoryLimit?.Assign(process);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            AddWarning($"Cannot apply the memory limit to the agent ({ex.Message}): the memory of the agent is checked periodically instead");
            _memoryLimit?.Dispose();
            _memoryLimit = null;
            _memoryLimitUnavailable = true;
        }

        // Without a hard limit, native allocations are only stopped by the polling: check often
        _memoryPollInterval = _memoryLimit is null ? FastMemoryPollInterval : SlowMemoryPollInterval;
        var hardLimit = _memoryLimit is not null ? _memoryLimit.Description + ", "
            : _memoryLimitUnsupportedReason is not null ? "no hard limit: " + _memoryLimitUnsupportedReason + ", "
            : "";
        MemoryLimitDescription = hardLimit + "GC heap hard limit, " + (_memoryLimit?.UsageName ?? "working set") + " polling every " + _memoryPollInterval.TotalMilliseconds.ToString(CultureInfo.InvariantCulture) + "ms";
    }

    /// <summary>The limit the agent sets itself when the operating system has no limit for another process (macOS).</summary>
    private void OnAgentMemoryLimit(FuzzTargetInfo info)
    {
        if (_memoryLimit is not null)
            return;

        if (info.AgentMemoryLimitError is { } error)
        {
            AddWarning($"Cannot limit the address space of the agent ({error}): the memory of the agent is checked periodically instead", oncePerProcess: true);
        }
        else if (info.AgentMemoryLimit)
        {
            MemoryLimitDescription = "address space limit of the agent (RLIMIT_AS), GC heap hard limit, working set polling every " + _memoryPollInterval.TotalMilliseconds.ToString(CultureInfo.InvariantCulture) + "ms";
        }
    }

    private CrashInfo HandleProcessDeath(ExecutionReport? crashReport)
    {
        var process = _process;
        var exitCode = (int?)null;
        if (process is not null)
        {
            if (!process.WaitForExit(TimeSpan.FromSeconds(10)))
            {
                lock (_processInfoLock)
                {
                    KillProcess(process);
                }
            }

            process.WaitForExit(); // Flush the redirected output
            lock (_processInfoLock)
            {
                exitCode = process.ExitCode;
            }
        }

        var reason = _killReason;
        var output = GetOutput();
        StopProcess(graceful: false);

        // Before the timeout: the agent may hang after a stack overflow, until the timeout or the watchdog kills it
        if (reason == KillReason.StackOverflow || _stackOverflowDetected)
            return CrashAnalyzer.FromStackOverflow(exitCode, output);

        if (reason == KillReason.Timeout)
            return CrashAnalyzer.Timeout(Timeout, output);

        if (reason == KillReason.Memory)
            return CrashAnalyzer.OutOfMemory($"The agent used more than the memory limit ({MemoryLimitMB} MB)", output);

        if (output.Contains(StackOverflowLine, StringComparison.Ordinal))
            return CrashAnalyzer.FromStackOverflow(exitCode, output);

        if (crashReport is not null)
        {
            var kind = crashReport.ExceptionType == typeof(OutOfMemoryException).FullName ? CrashKind.OutOfMemory : CrashKind.UnhandledException;
            return CrashAnalyzer.FromException(kind, crashReport.ExceptionType, crashReport.ExceptionMessage, crashReport.StackTrace, output);
        }

        return CrashAnalyzer.FromProcessExit(exitCode, output);
    }

    private void StopProcess(bool graceful)
    {
        // Detach the process: the watchdog doesn't use it anymore
        Process? process;
        lock (_processInfoLock)
        {
            process = _process;
            _process = null;
        }

        if (process is not null)
        {
            if (graceful && !process.HasExited)
            {
                try
                {
                    _protocol?.Write(MessageType.Exit);
                }
                catch (IOException)
                {
                }

                if (!process.WaitForExit(TimeSpan.FromSeconds(2)))
                {
                    KillProcess(process);
                }
            }
            else
            {
                KillProcess(process);
            }

            process.WaitForExit(TimeSpan.FromSeconds(5));
            process.Dispose();
        }

        _protocol = null;
        _pipe?.Dispose();
        _pipe = null;
    }

    private void RecycleIfMemoryGrew()
    {
        _nextMemoryCheck = _executionsSinceStart + MemoryCheckInterval;
        var process = _process;
        if (process is null || MemoryLimitMB <= 0)
            return;

        try
        {
            long workingSet;
            lock (_processInfoLock)
            {
                process.Refresh();
                workingSet = process.WorkingSet64;
            }

            if (workingSet > ProcessMemoryLimitMB * 1024L * 1024L * _options.RecycleMemoryThreshold)
            {
                RecycleCount++;
                AddWarning($"The agent uses {workingSet / (1024 * 1024)} MB after {_executionsSinceStart} executions (memory leak?), restarting it");
                StopProcess(graceful: true);
            }
        }
        catch (Exception ex) when (IsProcessGoneException(ex))
        {
        }
    }

    /// <summary>
    /// The process exited while its information was read: <see cref="InvalidOperationException"/>, or on macOS a
    /// <see cref="NullReferenceException"/> from <see cref="Process.WorkingSet64"/> (the information of the process can't
    /// be read anymore).
    /// </summary>
    internal static bool IsProcessGoneException(Exception ex) => ex is InvalidOperationException or NullReferenceException;

    private void WatchdogLoop()
    {
        var lastMemoryCheck = Stopwatch.GetTimestamp();
        var sleepMilliseconds = 5;
        while (!_disposed)
        {
            Thread.Sleep(sleepMilliseconds);
            lock (_processInfoLock)
            {
                if (_process is { } process)
                {
                    sleepMilliseconds = MemoryLimitMB > 0 && _memoryPollInterval < TimeSpan.FromMilliseconds(5) ? 1 : 5;
                    CheckProcess(process, ref lastMemoryCheck);
                }
            }
        }
    }

    /// <summary>Kills the agent if it exceeds a limit. Called by the watchdog, with <see cref="_processInfoLock"/>.</summary>
    private void CheckProcess(Process process, ref long lastMemoryCheck)
    {
        var deadline = Volatile.Read(ref _deadline);
        var now = Stopwatch.GetTimestamp();
        if (_batchRunning && deadline > 0)
        {
            // The timeout applies to each input of a batch: the deadline moves when the agent starts the next one
            var index = ReadBatchIndex();
            if (index != Volatile.Read(ref _watchdogBatchIndex))
            {
                Volatile.Write(ref _watchdogBatchIndex, index);
                var extended = now + (long)(Timeout.TotalSeconds * Stopwatch.Frequency);
                if (Interlocked.CompareExchange(ref _deadline, extended, deadline) == deadline)
                {
                    deadline = extended;
                }
            }
        }

        // Claim the deadline: the execution may complete and clear it between the read and the kill
        if (deadline > 0 && now > deadline && Interlocked.CompareExchange(ref _deadline, DeadlineExpired, deadline) == deadline)
        {
            _killReason = KillReason.Timeout;
            KillProcess(process);
            return;
        }

        var stackOverflow = Volatile.Read(ref _stackOverflowTimestamp);
        if (stackOverflow != 0 && Stopwatch.GetElapsedTime(stackOverflow, now) > StackOverflowExitDelay)
        {
            Volatile.Write(ref _stackOverflowTimestamp, 0);
            _killReason = KillReason.StackOverflow;
            KillProcess(process);
            return;
        }

        if (MemoryLimitMB > 0 && Stopwatch.GetElapsedTime(lastMemoryCheck, now) >= _memoryPollInterval)
        {
            lastMemoryCheck = now;
            try
            {
                process.Refresh();
                var usage = _memoryLimit?.GetUsage(process) ?? process.WorkingSet64;
                if (!process.HasExited && usage > ProcessMemoryLimitMB * 1024L * 1024L)
                {
                    _killReason = KillReason.Memory;
                    KillProcess(process);
                }
            }
            catch (Exception ex) when (IsProcessGoneException(ex))
            {
            }
        }
    }

    private unsafe int ReadBatchIndex() => Volatile.Read(ref _memory.Control->BatchIndex);

    private static void KillProcess(Process process)
    {
        // Called by the watchdog thread: an exception would kill the engine
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
        catch (AggregateException)
        {
            // A process of the tree exited while the tree was killed (seen on Linux): make sure the agent is killed
            try
            {
                process.Kill();
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
            }
        }
    }

    private void AppendOutput(string? line)
    {
        if (line is null)
            return;

        if (!_stackOverflowDetected && line.AsSpan().Trim().SequenceEqual(StackOverflowLine))
        {
            _stackOverflowDetected = true;
            Volatile.Write(ref _stackOverflowTimestamp, Stopwatch.GetTimestamp());
        }

        lock (_outputLock)
        {
            if (_output.Length < MaxOutputHeadLength)
            {
                _output.AppendLine(line);
                return;
            }

            _outputTail.AppendLine(line);
            if (_outputTail.Length > MaxOutputTailLength * 2)
            {
                // Remove whole lines from the start of the tail
                var cut = _outputTail.Length - MaxOutputTailLength;
                var end = 0;
                for (var i = 0; i < _outputTail.Length; i++)
                {
                    if (_outputTail[i] == '\n')
                    {
                        _omittedOutputLines++;
                        end = i + 1;
                        if (end >= cut)
                            break;
                    }
                }

                _outputTail.Remove(0, end);
            }
        }
    }

    private void ClearOutput()
    {
        lock (_outputLock)
        {
            _output.Clear();
            _outputTail.Clear();
            _omittedOutputLines = 0;
        }
    }

    private string GetOutput()
    {
        lock (_outputLock)
        {
            if (_outputTail.Length == 0)
                return _output.ToString();

            var omitted = _omittedOutputLines > 0 ? "... " + _omittedOutputLines.ToString(CultureInfo.InvariantCulture) + " lines omitted ..." + Environment.NewLine : "";
            return _output.ToString() + omitted + _outputTail.ToString();
        }
    }

    /// <summary>
    /// Adds a warning to <see cref="Warnings"/> and logs it, with the <c>WARNING:</c> prefix: the warnings are logged
    /// here only, when they occur (the callers don't print <see cref="Warnings"/> again).
    /// </summary>
    private void AddWarning(string message, bool oncePerProcess = false)
    {
        _warnings.Add(message);
        if (_options.Log is null)
            return;

        if (oncePerProcess)
        {
            lock (s_loggedMachineWarnings)
            {
                if (!s_loggedMachineWarnings.Add(message))
                    return;
            }
        }

        _options.Log("WARNING: " + message);
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private sealed record LaunchSettings(int MemoryLimitMB, int MallocLimitMB, int StackSizeKB);
}
