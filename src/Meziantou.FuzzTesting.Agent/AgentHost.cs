using System.Diagnostics;
using System.IO.Pipes;
using Meziantou.FuzzTesting.Core;
using Meziantou.FuzzTesting.Runtime;

namespace Meziantou.FuzzTesting.Agent;

/// <summary>
/// Runs in the child process: loads the target, then runs the inputs sent by the engine until the engine asks to exit
/// or closes the pipe.
/// </summary>
internal sealed unsafe class AgentHost
{
    // The executions of the batches, to sample the edge hits (see CoverageTriage.EdgeHitSampleInterval)
    private long _executionCount;

    public const int DefaultStackSizeKB = 1024;

    private readonly AgentArguments _arguments;
    private ProtocolStream? _protocol;

    public AgentHost(AgentArguments arguments)
    {
        _arguments = arguments;
    }

    /// <summary>
    /// Waits until the engine read the messages. On Windows, the connection of the engine fails when the agent exits before
    /// the engine accepted it, and the message in the buffer of the pipe is lost.
    /// </summary>
    private static void WaitForRead(NamedPipeClientStream pipe)
    {
        if (!OperatingSystem.IsWindows())
            return;

        try
        {
            pipe.WaitForPipeDrain();
        }
        catch (IOException)
        {
            // The engine closed the pipe
        }
    }

    public int Run()
    {
        using var pipe = new NamedPipeClientStream(".", _arguments.PipeName, PipeDirection.InOut, PipeOptions.None);
        pipe.Connect(TimeSpan.FromSeconds(30));
        _protocol = new ProtocolStream(pipe);

        FuzzTargetInvoker invoker;
        CustomMutator? mutator;
        SharedMemory? memory = null;
        try
        {
            // .NET continues without a detector that it can't load: the inputs must not run without it
            if (_arguments.RaceDetectorVersion != 0 && RaceDetectorProbe.Version() != _arguments.RaceDetectorVersion)
                throw new FuzzTargetException($"The race detector is not active (version {RaceDetectorProbe.Version()}, expected: {_arguments.RaceDetectorVersion}).");

            memory = SharedMemory.Open(_arguments.SharedMemoryPath);
            FuzzRuntime.Attach(_arguments.SharedMemoryPath);

            var loadContext = new TargetLoadContext(_arguments.AssemblyPath);
            var assembly = loadContext.LoadFromAssemblyPath(Path.GetFullPath(_arguments.AssemblyPath));
            var target = FuzzTargetDiscovery.Find(assembly, _arguments.TargetName);
            invoker = FuzzTargetInvoker.Create(target);
            mutator = CustomMutator.Create(target);
        }
        catch (Exception ex)
        {
            _protocol.WriteString(MessageType.Error, ex is FuzzTargetException ? ex.Message : ex.ToString());
            WaitForRead(pipe);
            memory?.Dispose();
            return 2;
        }

        using (memory)
        {
            AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
            Trace.Listeners.Clear();
            Trace.Listeners.Add(new ThrowingTraceListener());

            var attribute = invoker.Target.Attribute;
            var stackSizeKB = _arguments.StackSizeKB > 0 ? _arguments.StackSizeKB : attribute.StackSizeKB > 0 ? attribute.StackSizeKB : DefaultStackSizeKB;
            var mallocLimitMB = _arguments.MallocLimitMB != 0 ? _arguments.MallocLimitMB : attribute.MallocLimitMB;

            FuzzTargetInfo info;
            try
            {
                // Runs the code that computes the seeds and the dictionary
                info = FuzzTargetInfo.Create(invoker.Target, mutator);
            }
            catch (Exception ex)
            {
                _protocol.WriteString(MessageType.Error, ex is FuzzTargetException ? ex.Message : ex.ToString());
                WaitForRead(pipe);
                return 2;
            }

            if (_arguments.AddressSpaceLimitMB > 0)
            {
                info.AgentMemoryLimitError = AddressSpaceLimit.TryApply(_arguments.AddressSpaceLimitMB * 1024 * 1024, reservedBytes: (long)stackSizeKB * 1024);
                info.AgentMemoryLimit = info.AgentMemoryLimitError is null;
            }

            _protocol.WriteReady(info);

            // Run the target on a thread with a known stack size: stack overflows happen at a known depth
            var exitCode = 0;
            var thread = TargetThread.Create(() => exitCode = RunLoop(invoker, mutator, memory, mallocLimitMB > 0 ? mallocLimitMB * 1024 * 1024 : long.MaxValue), stackSizeKB);

            thread.Start();
            thread.Join();
            return exitCode;
        }
    }

    private int RunLoop(FuzzTargetInvoker invoker, CustomMutator? mutator, SharedMemory memory, long mallocLimitBytes)
    {
        var protocol = _protocol!;
        var control = memory.Control;
        var buffer = new byte[Math.Max(memory.InputCapacity, memory.BatchCapacity)];
        // The engine resets the sequences before starting the agent. Not read here: the engine may already have sent
        // the first request after receiving Ready.
        var handled = 0L;
        var spin = new AdaptiveSpin(Volatile.Read(ref control->AgentSpinMicroseconds));
        while (true)
        {
            spin.Start();
            if (!WaitForRequest(protocol, control, handled + 1, spin.CurrentMicroseconds))
                return 0;

            spin.Complete();

            handled++;
            var flags = (RunFlags)control->RequestFlags;
            ExecutionOutcome outcome;
            if (flags.HasFlag(RunFlags.Batch))
            {
                outcome = RunBatch(invoker, memory, buffer, flags, mallocLimitBytes);
            }
            else
            {
                var input = memory.Input;
                input.CopyTo(buffer);
                var size = input.Length;
                if (flags.HasFlag(RunFlags.Mutate))
                {
                    if (!TryMutate(mutator, memory, buffer, ref size, flags))
                        continue;
                }

                outcome = RunOne(invoker, memory, buffer.AsMemory(0, size), flags, mallocLimitBytes);
            }

            Respond(protocol, control);
            if (outcome == ExecutionOutcome.OutOfMemory)
            {
                // The heap may be in a bad state, start from a fresh process
                return 3;
            }
        }
    }

    /// <summary>
    /// Runs the inputs of the batch until one fails or may be interesting (see <see cref="CoverageTriage"/>): the result
    /// of that input (or of the last one) is the response. The coverage map of the inputs that found nothing is cleared.
    /// </summary>
    private ExecutionOutcome RunBatch(FuzzTargetInvoker invoker, SharedMemory memory, byte[] buffer, RunFlags flags, long mallocLimitBytes)
    {
        var control = memory.Control;
        var count = memory.BatchCount;
        var position = memory.Batch + sizeof(int);
        var virgin = memory.Virgin;
        var owners = memory.OwnerLengths;
        var maxOwners = memory.MaxOwnerLengths;
        var edgeHits = memory.EdgeHits;
        var inputFlags = flags & ~RunFlags.Batch;
        control->BatchInteresting = 0;
        for (var i = 0; i < count; i++)
        {
            var length = *(int*)position;
            new ReadOnlySpan<byte>(position + sizeof(int), length).CopyTo(buffer);
            position += sizeof(int) + length;
            Volatile.Write(ref control->BatchIndex, i);

            var outcome = RunOne(invoker, memory, buffer.AsMemory(0, length), inputFlags, mallocLimitBytes);
            if (control->ResponseOnPipe != 0)
                return outcome;

            // Only the first input records its comparisons: the engine reads them after the batch
            inputFlags &= ~RunFlags.CmpLog;
            if (CoverageTriage.IsInterestingOrClear(GetTriagedMap(memory), virgin, owners, maxOwners, length, ++_executionCount % CoverageTriage.EdgeHitSampleInterval == 0 ? edgeHits : default))
            {
                control->BatchInteresting = 1;
                return outcome;
            }

            if (i == count - 1)
                return outcome;
        }

        // Empty batch
        control->Outcome = (int)ExecutionOutcome.Success;
        control->ElapsedTicks = 0;
        control->AllocatedBytes = 0;
        return ExecutionOutcome.Success;
    }

    /// <summary>
    /// Runs one input, and writes its result: in the control block for a success (or an ignored exception), otherwise
    /// as a <see cref="MessageType.Done"/> message on the pipe (<see cref="ExecutionControl.ResponseOnPipe"/> is 1).
    /// </summary>
    private ExecutionOutcome RunOne(FuzzTargetInvoker invoker, SharedMemory memory, ReadOnlyMemory<byte> data, RunFlags flags, long mallocLimitBytes)
    {
        var control = memory.Control;
        var cmpLog = memory.CmpLog;
        var fuzzInput = new FuzzInput(data, trackReads: flags.HasFlag(RunFlags.TrackReads));

        // The engine cleared the coverage map before the request: clearing it here would move every line of the
        // map to the cache of this core, and the engine would read them all back
        Coverage.ResetPreviousBlock();
        if (flags.HasFlag(RunFlags.CmpLog))
        {
            CmpLogHeader.Reset(cmpLog);
            cmpLog->Enabled = 1;
        }

        var outcome = ExecutionOutcome.Success;
        Exception? exception = null;
        RaceDetectorProbe.StartInput(control->InputNumber);
        // All the threads: the continuations of an async target, Task.Run and Parallel.For allocate on other threads
        var allocatedBefore = GC.GetTotalAllocatedBytes(precise: false);
        var assertions = AssertionScope.Start();
        var start = Stopwatch.GetTimestamp();
        try
        {
            if (flags.HasFlag(RunFlags.Symbolic))
            {
                SymbolicExecution.Run(invoker, fuzzInput, data);
            }
            else
            {
                invoker.InvokeAndWait(fuzzInput);
            }
        }
        catch (OutOfMemoryException ex)
        {
            // Reporting the crash needs memory (stack trace, JIT): the agent restarts after an out of memory anyway
            AddressSpaceLimit.Lift();
            outcome = ExecutionOutcome.OutOfMemory;
            exception = ex;
        }
        catch (Exception ex)
        {
            exception = ex;
        }

        var elapsedTicks = Stopwatch.GetElapsedTime(start).Ticks;
        if (outcome != ExecutionOutcome.OutOfMemory)
        {
            exception = assertions.GetReportedException(invoker.Target, exception);
            if (exception is not null)
            {
                outcome = invoker.Target.IsIgnoredException(exception) ? ExecutionOutcome.IgnoredException : ExecutionOutcome.Exception;
            }
        }

        var allocatedBytes = GC.GetTotalAllocatedBytes(precise: false) - allocatedBefore;
        cmpLog->Enabled = 0;
        memory.SetReadLog(flags.HasFlag(RunFlags.TrackReads) ? fuzzInput.Reads : []);

        var largeAllocation = outcome is ExecutionOutcome.Success or ExecutionOutcome.IgnoredException && allocatedBytes > mallocLimitBytes;
        if (largeAllocation || outcome is not (ExecutionOutcome.Success or ExecutionOutcome.IgnoredException))
        {
            // The result has a message: send it on the pipe, before the response sequence changes
            var report = new ExecutionReport { Outcome = outcome, ElapsedTicks = elapsedTicks, AllocatedBytes = allocatedBytes };
            if (largeAllocation)
            {
                report.Outcome = ExecutionOutcome.LargeAllocation;
                report.ExceptionMessage = $"The execution allocated {allocatedBytes} bytes, more than the limit of {mallocLimitBytes} bytes";
            }
            else if (exception is not null)
            {
                SetException(report, exception);
            }

            _protocol!.WriteReport(MessageType.Done, report);
            control->ResponseOnPipe = 1;
        }
        else
        {
            // The ignored exception is not reported: the engine doesn't use it
            control->Outcome = (int)outcome;
            control->ElapsedTicks = elapsedTicks;
            control->AllocatedBytes = allocatedBytes;
            control->ResponseOnPipe = 0;
        }

        return outcome;
    }

    /// <summary>
    /// Applies the custom mutator to the input, and writes the result to the shared memory before the target runs, so
    /// the engine has the input if the target kills the process. Returns <see langword="false"/> when the mutator
    /// failed: the error is sent to the engine, and the target doesn't run.
    /// </summary>
    private bool TryMutate(CustomMutator? mutator, SharedMemory memory, byte[] buffer, ref int size, RunFlags flags)
    {
        var control = memory.Control;
        try
        {
            if (mutator is null)
                throw new InvalidOperationException("The fuzz target has no custom mutator.");

            size = mutator.Mutate(buffer, size, control->MutationMaxSize, memory.SecondaryInput, flags.HasFlag(RunFlags.CrossOver), control->MutationSeed);
        }
        catch (Exception ex)
        {
            var report = new ExecutionReport { Outcome = ExecutionOutcome.MutatorError };
            SetException(report, ex);
            _protocol!.WriteReport(MessageType.Done, report);
            control->ResponseOnPipe = 1;
            Respond(_protocol, control);
            return false;
        }

        memory.SetInput(buffer.AsSpan(0, size));
        Volatile.Write(ref control->MutationApplied, 1);
        return true;
    }

    /// <summary>Increments the response sequence, and wakes the engine if it is blocked on the pipe.</summary>
    private static void Respond(ProtocolStream protocol, ExecutionControl* control)
    {
        Interlocked.Increment(ref control->ResponseSequence);
        if (Volatile.Read(ref control->EngineWaiting) == 1 && Interlocked.CompareExchange(ref control->EngineWaiting, 0, 1) == 1)
        {
            protocol.Write(MessageType.Wake);
        }
    }

    /// <summary>
    /// Waits for the engine to increment the request sequence to <paramref name="expected"/>: spins, then blocks on
    /// the pipe. Returns <see langword="false"/> when the engine asks to exit or closes the pipe.
    /// </summary>
    private static bool WaitForRequest(ProtocolStream protocol, ExecutionControl* control, long expected, int spinMicroseconds)
    {
        while (true)
        {
            if (ExecutionControl.SpinUntil(ref control->RequestSequence, expected, spinMicroseconds))
                return true;

            Interlocked.Exchange(ref control->AgentWaiting, 1);
            if (Volatile.Read(ref control->RequestSequence) >= expected)
            {
                // The engine may have seen the flag and sent a wake: it is read and ignored by a later wait
                Interlocked.Exchange(ref control->AgentWaiting, 0);
                return true;
            }

            var message = protocol.Read();
            if (message is null || message.Value.Type == MessageType.Exit)
                return false;

            // Wake (or a stale wake): check the sequence again, without spinning
            spinMicroseconds = 0;
        }
    }

    private static void SetException(ExecutionReport report, Exception exception)
    {
        report.ExceptionType = exception.GetType().FullName;
        report.ExceptionMessage = exception.Message;
        report.StackTrace = exception.ToString();
    }

    private void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        var report = new ExecutionReport { Outcome = ExecutionOutcome.UnhandledException };
        if (e.ExceptionObject is Exception exception)
        {
            SetException(report, exception);
        }
        else
        {
            report.ExceptionType = e.ExceptionObject?.GetType().FullName ?? "unknown";
            report.ExceptionMessage = e.ExceptionObject?.ToString();
        }

        try
        {
            _protocol?.WriteReport(MessageType.Crash, report);
        }
        catch (IOException)
        {
        }
    }

    // The extra features (state transitions, value profile) are a region after the edges, usually not written: only the
    // edges are checked and cleared then
    private static Span<byte> GetTriagedMap(SharedMemory memory)
    {
        var map = memory.Coverage;
        return FuzzRuntime.TakeExtraFeaturesWritten() ? map : map[..memory.EdgeMapSize];
    }
}
