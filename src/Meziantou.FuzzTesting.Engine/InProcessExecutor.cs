using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Meziantou.FuzzTesting.Agent;
using Meziantou.FuzzTesting.Core;
using Meziantou.FuzzTesting.Engine.Fuzzing;
using Meziantou.FuzzTesting.Runtime;

namespace Meziantou.FuzzTesting.Engine;

/// <summary>
/// Runs a fuzz target in the process of the fuzzer, on the calling thread: no round trip to an agent process, like
/// libFuzzer. The target is not isolated: a crash that ends the process (stack overflow,
/// <see cref="Environment.FailFast(string)"/>, access violation) ends the fuzzer, and the memory limit is not enforced.
/// </summary>
/// <remarks>
/// The input of each execution is written to a memory-mapped file of <see cref="AgentProcessOptions.WorkDirectory"/>,
/// with a marker while it runs: when the process dies during an execution, the next executor created in the same
/// directory finds the input in <see cref="RecoveredInput"/>. A timeout or an unhandled exception on another thread
/// can't be recovered from either: <see cref="FatalCrash"/> is called, then the process exits.
/// Only one executor can exist at a time in a process: the coverage hooks of <see cref="FuzzRuntime"/> are global.
/// </remarks>
public sealed unsafe class InProcessExecutor : IFuzzExecutor
{
    /// <summary>Name of the memory-mapped file in the work directory.</summary>
    public const string MemoryFileName = "in-process.shm";

    private const long DeadlineExpired = -1;
    private static int s_instanceCount;

    private readonly AgentProcessOptions _options;
    private readonly string _workDirectory;
    private readonly bool _ownsWorkDirectory;
    private readonly SharedMemory _memory;
    private readonly FuzzTargetInvoker _invoker;
    private readonly CustomMutator? _mutator;
    private readonly byte[] _buffer;
    private readonly long _mallocLimitBytes;
    private readonly long _timeoutTicks;
    private readonly Thread _watchdog;
    private readonly TraceListener[] _previousTraceListeners;
    private long _deadline;
    private bool _coverageDirty = true;
    private int _fatal;
    private volatile bool _disposed;

    private InProcessExecutor(AgentProcessOptions options)
    {
        _options = options;
        var targetPath = Path.GetFullPath(options.TargetAssemblyPath);
        CheckRuntime(targetPath);
        if (Interlocked.Increment(ref s_instanceCount) != 1)
        {
            Interlocked.Decrement(ref s_instanceCount);
            throw new InvalidOperationException("Only one in-process executor can run at a time in a process: the coverage hooks are global.");
        }

        var attached = false;
        try
        {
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

            var path = Path.Combine(_workDirectory, MemoryFileName);
            RecoveredInput = TryRecover(path);
            _memory = SharedMemory.Create(path, options.MaxInputLength, options.CoverageSize);
            _memory.ValueProfile = options.ValueProfile;
            _buffer = new byte[options.MaxInputLength];
            var coverage = _memory.Coverage;
            FuzzRuntime.Attach((byte*)Unsafe.AsPointer(ref MemoryMarshal.GetReference(coverage)), _memory.EdgeMapSize, _memory.CmpLog, _memory.Header->ExtraFeatureSize);
            FuzzRuntime.ValueProfile = options.ValueProfile;
            attached = true;

            var loadContext = new TargetLoadContext(targetPath);
            var assembly = loadContext.LoadFromAssemblyPath(targetPath);
            var target = FuzzTargetDiscovery.Find(assembly, options.TargetName);
            _invoker = FuzzTargetInvoker.Create(target);
            _mutator = CustomMutator.Create(target);
            TargetInfo = FuzzTargetInfo.Create(target, _mutator);
        }
        catch
        {
            if (attached)
            {
                FuzzRuntime.Detach();
            }

            _memory?.Dispose();
            Interlocked.Decrement(ref s_instanceCount);
            throw;
        }

        Timeout = options.Timeout ?? (TargetInfo.TimeoutMs > 0 ? TimeSpan.FromMilliseconds(TargetInfo.TimeoutMs) : AgentProcessOptions.DefaultTimeout);
        _timeoutTicks = (long)(Timeout.TotalSeconds * Stopwatch.Frequency);
        MallocLimitMB = options.MallocLimitMB ?? (TargetInfo.MallocLimitMB > 0 ? TargetInfo.MallocLimitMB : AgentProcessOptions.DefaultMemoryLimitMB);
        _mallocLimitBytes = MallocLimitMB > 0 ? MallocLimitMB * 1024L * 1024L : long.MaxValue;
        StackSizeKB = options.StackSizeKB ?? (TargetInfo.StackSizeKB > 0 ? TargetInfo.StackSizeKB : 1024);
        var warnings = new List<string>();
        if (options.MemoryLimitMB is > 0 || TargetInfo.MemoryLimitMB > 0)
        {
            warnings.Add("The memory limit is not enforced in process: only the malloc limit (per execution) is checked");
        }

        // The runtime options of the target (its runtimeconfig.json) apply to the agent, not to the process of the fuzzer
        if (RuntimeFeature.IsDynamicCodeSupported && TargetRuntimeConfig.DisablesDynamicCode(targetPath))
        {
            warnings.Add("The target disables dynamic code (PublishAot), but the process of the fuzzer supports it: in process, the code under test doesn't take the paths of native AOT. Run it out of process (without --in-process) to apply the runtime options of the target");
        }

        Warnings = warnings;

        foreach (var warning in Warnings)
        {
            options.Log?.Invoke("WARNING: " + warning);
        }

        // Like the agent: an assertion failure is a crash of the input, not the end of the process
        _previousTraceListeners = [.. Trace.Listeners.Cast<TraceListener>()];
        Trace.Listeners.Clear();
        Trace.Listeners.Add(new ThrowingTraceListener());
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;

        _watchdog = new Thread(WatchdogLoop) { IsBackground = true, Name = "Fuzz in-process watchdog" };
        _watchdog.Start();
    }

    /// <summary>
    /// The input of the previous executor of the work directory when its process ended during an execution (stack
    /// overflow, <see cref="Environment.FailFast(string)"/>, native crash, or the process was killed), otherwise <see langword="null"/>.
    /// </summary>
    public byte[]? RecoveredInput { get; }

    /// <summary>
    /// Called when an execution can't be recovered from: a timeout (the target can't be stopped) or an unhandled
    /// exception on another thread. The process exits after the call: save the input there. Called on another thread
    /// than the one running the executions.
    /// </summary>
    public Action<ReadOnlyMemory<byte>, CrashInfo>? FatalCrash { get; set; }

    public FuzzTargetInfo TargetInfo { get; }

    public SharedMemory Memory => _memory;

    public IReadOnlyList<string> Warnings { get; } = [];

    public TimeSpan Timeout { get; }

    public int MemoryLimitMB => 0;

    public string MemoryLimitDescription => "none in process";

    public int MallocLimitMB { get; }

    /// <summary>The stack size of the thread to run the executions on (the calling thread: the fuzzer creates it).</summary>
    public int StackSizeKB { get; }

    public int ProcessStartCount => 0;

    public int RecycleCount => 0;

    public int ProcessId => Environment.ProcessId;

    public long ExecutionCount { get; private set; }

    /// <summary>Loads the target in the current process.</summary>
    /// <exception cref="FuzzTargetException">The target is not found, is invalid, or can't run in this process.</exception>
    public static InProcessExecutor Start(AgentProcessOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new InProcessExecutor(options);
    }

    public ExecutionResult Run(ReadOnlySpan<byte> input, RunFlags flags = RunFlags.None)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (input.Length > _options.MaxInputLength)
            input = input[.._options.MaxInputLength];

        _memory.SetInput(input);
        input.CopyTo(_buffer);
        return Execute(_buffer.AsMemory(0, input.Length), flags);
    }

    public ExecutionResult RunMutated(ReadOnlySpan<byte> input, int maxSize, int seed, ReadOnlySpan<byte> other = default, bool crossOver = false, RunFlags flags = RunFlags.None)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (input.Length > _options.MaxInputLength)
            input = input[.._options.MaxInputLength];

        input.CopyTo(_buffer);
        int size;
        try
        {
            if (_mutator is null)
                throw new InvalidOperationException("The fuzz target has no custom mutator.");

            size = _mutator.Mutate(_buffer, input.Length, Math.Clamp(maxSize, 0, _options.MaxInputLength), crossOver ? other : default, crossOver, seed);
        }
        catch (Exception ex)
        {
            return new ExecutionResult { Status = ExecutionStatus.MutatorError, MutatorError = ex.ToString() };
        }

        _memory.SetInput(_buffer.AsSpan(0, size));
        return Execute(_buffer.AsMemory(0, size), flags & ~(RunFlags.Mutate | RunFlags.CrossOver));
    }

    public List<int> TakeCoverageFeatures(CoverageFeedback feedback)
    {
        ArgumentNullException.ThrowIfNull(feedback);
        var features = feedback.GetFeaturesAndClear(_memory.Coverage);
        _coverageDirty = false;
        return features;
    }

    /// <summary>Does nothing: the fuzzer triages every execution itself.</summary>
    public void PublishFeatures(ReadOnlySpan<int> features, int length)
    {
    }

    private ExecutionResult Execute(ReadOnlyMemory<byte> data, RunFlags flags)
    {
        if (flags.HasFlag(RunFlags.Symbolic))
            throw new NotSupportedException("Symbolic executions are not supported in process.");

        if (_coverageDirty)
        {
            _memory.Coverage.Clear();
        }

        _coverageDirty = true;
        ExecutionCount++;
        var control = _memory.Control;
        var cmpLog = _memory.CmpLog;
        var fuzzInput = new FuzzInput(data, trackReads: flags.HasFlag(RunFlags.TrackReads));
        Coverage.ResetPreviousBlock();
        if (flags.HasFlag(RunFlags.CmpLog))
        {
            CmpLogHeader.Reset(cmpLog);
            cmpLog->Enabled = 1;
        }

        // Marks the input as running in the file: if the process dies, the next executor recovers it
        control->RequestSequence++;
        Exception? exception = null;
        var allocatedBefore = GC.GetTotalAllocatedBytes(precise: false);
        var assertions = AssertionScope.Start();
        var start = Stopwatch.GetTimestamp();
        Volatile.Write(ref _deadline, start + _timeoutTicks);
        try
        {
            _invoker.InvokeAndWait(fuzzInput);
        }
        catch (Exception ex)
        {
            exception = ex;
        }

        var elapsed = Stopwatch.GetElapsedTime(start);
        if (Interlocked.Exchange(ref _deadline, 0) == DeadlineExpired)
        {
            // The watchdog reported the timeout and is ending the process
            Thread.Sleep(System.Threading.Timeout.Infinite);
        }

        if (exception is not OutOfMemoryException)
        {
            exception = assertions.GetReportedException(_invoker.Target, exception);
        }

        var allocatedBytes = GC.GetTotalAllocatedBytes(precise: false) - allocatedBefore;
        control->ResponseSequence = control->RequestSequence;
        cmpLog->Enabled = 0;
        _memory.SetReadLog(flags.HasFlag(RunFlags.TrackReads) ? fuzzInput.Reads : []);

        if (exception is null || _invoker.Target.IsIgnoredException(exception))
        {
            if (allocatedBytes > _mallocLimitBytes)
            {
                var crash = CrashAnalyzer.FromException(CrashKind.LargeAllocation, exceptionType: null, $"The execution allocated {allocatedBytes} bytes, more than the limit of {_mallocLimitBytes} bytes", stackTrace: null);
                return new ExecutionResult { Status = ExecutionStatus.Crash, Duration = elapsed, AllocatedBytes = allocatedBytes, Crash = crash };
            }

            return new ExecutionResult { Status = ExecutionStatus.Success, Duration = elapsed, AllocatedBytes = allocatedBytes, IgnoredException = exception is not null };
        }

        var kind = exception is OutOfMemoryException ? CrashKind.OutOfMemory : CrashKind.Exception;
        return new ExecutionResult
        {
            Status = ExecutionStatus.Crash,
            Duration = elapsed,
            AllocatedBytes = allocatedBytes,
            Crash = CrashAnalyzer.FromException(kind, exception.GetType().FullName, exception.Message, exception.ToString()),
        };
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _watchdog.Join(TimeSpan.FromSeconds(1));
        AppDomain.CurrentDomain.UnhandledException -= OnUnhandledException;
        Trace.Listeners.Clear();
        Trace.Listeners.AddRange(_previousTraceListeners);
        AssertionScope.End();
        FuzzRuntime.Detach();
        _memory.Dispose();

        // The session ended normally: nothing to recover
        TryDelete(_memory.Path);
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

        Interlocked.Decrement(ref s_instanceCount);
    }

    /// <summary>The target runs on the runtime of the fuzzer: it must not need a newer one, nor another shared framework.</summary>
    private static void CheckRuntime(string targetPath)
    {
        if (!File.Exists(targetPath))
            throw new FileNotFoundException("The target assembly does not exist", targetPath);

        var (version, frameworks) = TargetRuntimeConfig.ReadFrameworks(targetPath);
        var major = int.Parse(version.AsSpan(0, version.IndexOf('.', StringComparison.Ordinal)), System.Globalization.CultureInfo.InvariantCulture);
        if (major > Environment.Version.Major)
            throw new FuzzTargetException($"The target needs .NET {major}, but the fuzzer runs on .NET {Environment.Version.Major}: run it out of process (without --in-process), or run the fuzzer on .NET {major}.");

        if (frameworks.Count > 1)
            throw new FuzzTargetException($"The target uses another shared framework ({string.Join(", ", frameworks.Skip(1))}), which can't be loaded in the process of the fuzzer: run it out of process (without --in-process).");
    }

    /// <summary>Returns the input of the previous executor if its process died during an execution.</summary>
    private static byte[]? TryRecover(string path)
    {
        if (!File.Exists(path))
            return null;

        try
        {
            using var previous = SharedMemory.Open(path);
            var control = previous.Control;
            return control->RequestSequence != control->ResponseSequence ? previous.Input.ToArray() : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            // Not a file of this version, or truncated
            return null;
        }
    }

    private void WatchdogLoop()
    {
        while (!_disposed)
        {
            Thread.Sleep(5);
            var deadline = Volatile.Read(ref _deadline);
            if (deadline > 0 && Stopwatch.GetTimestamp() > deadline && Interlocked.CompareExchange(ref _deadline, DeadlineExpired, deadline) == deadline)
            {
                // The target can't be stopped: report the input, then end the process
                ReportFatalCrash(CrashAnalyzer.Timeout(Timeout, output: null));
                Environment.Exit(1);
            }
        }
    }

    private void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        // The process ends after this handler
        var exception = e.ExceptionObject as Exception;
        var kind = exception is OutOfMemoryException ? CrashKind.OutOfMemory : CrashKind.UnhandledException;
        ReportFatalCrash(CrashAnalyzer.FromException(kind, exception?.GetType().FullName ?? e.ExceptionObject?.GetType().FullName, exception?.Message ?? e.ExceptionObject?.ToString(), exception?.ToString()));
    }

    private void ReportFatalCrash(CrashInfo crash)
    {
        if (Interlocked.Exchange(ref _fatal, 1) != 0)
            return;

        var input = _memory.Input.ToArray();
        try
        {
            FatalCrash?.Invoke(input, crash);

            // Saved: the next executor doesn't need to recover it
            var control = _memory.Control;
            control->ResponseSequence = control->RequestSequence;
        }
        catch (Exception ex)
        {
            // The input stays marked as running: the next executor recovers it
            Console.Error.WriteLine("Cannot save the crash: " + ex);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
