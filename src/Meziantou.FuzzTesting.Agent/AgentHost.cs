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
    public const int DefaultStackSizeKB = 1024;

    private readonly AgentArguments _arguments;
    private ProtocolStream? _protocol;

    public AgentHost(AgentArguments arguments)
    {
        _arguments = arguments;
    }

    public int Run()
    {
        using var pipe = new NamedPipeClientStream(".", _arguments.PipeName, PipeDirection.InOut, PipeOptions.None);
        pipe.Connect(TimeSpan.FromSeconds(30));
        _protocol = new ProtocolStream(pipe);

        FuzzTargetInvoker invoker;
        SharedMemory memory;
        try
        {
            memory = SharedMemory.Open(_arguments.SharedMemoryPath);
            FuzzRuntime.Attach(_arguments.SharedMemoryPath);

            var loadContext = new TargetLoadContext(_arguments.AssemblyPath);
            var assembly = loadContext.LoadFromAssemblyPath(Path.GetFullPath(_arguments.AssemblyPath));
            var target = FuzzTargetDiscovery.Find(assembly, _arguments.TargetName);
            invoker = FuzzTargetInvoker.Create(target);
        }
        catch (Exception ex)
        {
            _protocol.WriteString(MessageType.Error, ex is FuzzTargetException ? ex.Message : ex.ToString());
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
            var ignoredExceptions = attribute.IgnoredExceptions ?? [];

            _protocol.WriteReady(FuzzTargetInfo.Create(invoker.Target));

            // Run the target on a thread with a known stack size: stack overflows happen at a known depth
            var exitCode = 0;
            var thread = new Thread(() => exitCode = RunLoop(invoker, memory, ignoredExceptions, mallocLimitMB > 0 ? mallocLimitMB * 1024 * 1024 : long.MaxValue), maxStackSize: stackSizeKB * 1024)
            {
                Name = "Fuzz target",
            };

            thread.Start();
            thread.Join();
            return exitCode;
        }
    }

    private int RunLoop(FuzzTargetInvoker invoker, SharedMemory memory, Type[] ignoredExceptions, long mallocLimitBytes)
    {
        var protocol = _protocol!;
        var buffer = new byte[memory.InputCapacity];
        var cmpLog = memory.CmpLog;
        while (true)
        {
            var message = protocol.Read();
            if (message is null || message.Value.Type == MessageType.Exit)
                return 0;

            if (message.Value.Type != MessageType.Run)
                continue;

            var flags = message.Value.GetRunFlags();
            var input = memory.Input;
            input.CopyTo(buffer);
            var fuzzInput = new FuzzInput(buffer.AsMemory(0, input.Length), trackReads: (flags & RunFlags.TrackReads) != 0);

            FuzzRuntime.ResetCoverage();
            if ((flags & RunFlags.CmpLog) != 0)
            {
                CmpLogHeader.Reset(cmpLog);
                cmpLog->Enabled = 1;
            }

            var report = new ExecutionReport();
            var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
            var start = Stopwatch.GetTimestamp();
            try
            {
                if ((flags & RunFlags.Symbolic) != 0)
                {
                    SymbolicExecution.Run(invoker, fuzzInput);
                }
                else
                {
                    invoker.InvokeAndWait(fuzzInput);
                }

                report.Outcome = ExecutionOutcome.Success;
            }
            catch (OutOfMemoryException ex)
            {
                report.Outcome = ExecutionOutcome.OutOfMemory;
                SetException(report, ex);
            }
            catch (Exception ex)
            {
                report.Outcome = IsIgnored(ex, ignoredExceptions) ? ExecutionOutcome.IgnoredException : ExecutionOutcome.Exception;
                SetException(report, ex);
            }

            report.ElapsedTicks = Stopwatch.GetElapsedTime(start).Ticks;
            report.AllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
            cmpLog->Enabled = 0;
            memory.SetReadLog((flags & RunFlags.TrackReads) != 0 ? fuzzInput.Reads : []);

            if (report.Outcome is ExecutionOutcome.Success or ExecutionOutcome.IgnoredException && report.AllocatedBytes > mallocLimitBytes)
            {
                report.Outcome = ExecutionOutcome.LargeAllocation;
                report.ExceptionType = null;
                report.ExceptionMessage = $"The execution allocated {report.AllocatedBytes} bytes, more than the limit of {mallocLimitBytes} bytes";
            }

            protocol.WriteReport(MessageType.Done, report);

            if (report.Outcome == ExecutionOutcome.OutOfMemory)
            {
                // The heap may be in a bad state, start from a fresh process
                return 3;
            }
        }
    }

    private static bool IsIgnored(Exception exception, Type[] ignoredExceptions)
    {
        foreach (var type in ignoredExceptions)
        {
            if (type.IsInstanceOfType(exception))
                return true;
        }

        return false;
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
}
