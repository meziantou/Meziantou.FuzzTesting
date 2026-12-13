using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Meziantou.FuzzTesting;

namespace Samples.Targets;

/// <summary>Targets that crash in every way the engine must detect.</summary>
public static class CrashTargets
{
    private static readonly List<byte[]> Leaked = [];
    private static readonly HashSet<string> Seen = new(StringComparer.Ordinal);

    [FuzzTarget]
    public static void Ok(FuzzInput input) => _ = input.ReadRemainingBytes();

    /// <summary>The value provider writes to the standard output when it is created, i.e. when the target is listed.</summary>
    [FuzzTarget]
    public static void NoisyProvider([FuzzValueProvider(typeof(NoisyInt32Provider))] int value) => _ = value;

    /// <summary>A crash that depends on the state of the process: an input crashes when it runs a second time.</summary>
    [FuzzTarget]
    public static void CrashOnSecondRun(ReadOnlySpan<byte> data)
    {
        if (data.Length > 0 && !Seen.Add(Convert.ToHexString(data)))
            throw new InvalidOperationException("Second run of the same input");
    }

    /// <summary>Fails like a target whose dependency is not in its output folder.</summary>
    [FuzzTarget]
    public static void MissingDependency(ReadOnlySpan<byte> data)
        => throw new FileNotFoundException("Could not load file or assembly 'Missing.Dependency, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null'. The system cannot find the file specified.");

    [FuzzTarget]
    public static void ThrowIfStartsWithX(ReadOnlySpan<byte> data)
    {
        if (data.Length > 0 && data[0] == (byte)'X')
            throw new InvalidOperationException("Input starts with X");
    }

    [FuzzTarget(IgnoredExceptions = [typeof(FormatException)])]
    public static void IgnoredFormatException(string value) => int.Parse(value, System.Globalization.CultureInfo.InvariantCulture);

    [FuzzTarget]
    public static void StackOverflow(int depth) => Recurse(depth);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Recurse(int value) => Recurse(value + 1) + 1;

    [FuzzTarget]
    public static void MutualRecursion(int depth) => Ping(depth);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Ping(int value) => Pong(value + 1) + 1;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Pong(int value) => Ping(value + 1) + 1;

    [FuzzTarget]
    public static void Hang(byte value)
    {
        if (value == 1)
        {
            while (true)
            {
                Thread.SpinWait(100);
            }
        }
    }

    [FuzzTarget]
    public static void FailFast(byte value) => Environment.FailFast("Fuzz failfast " + value);

    [FuzzTarget]
    public static void FailFastIfOne(byte value)
    {
        if (value == 1)
        {
            Environment.FailFast("Fuzz failfast");
        }
    }

    /// <summary>Sleeps for the given number of milliseconds.</summary>
    [FuzzTarget]
    public static void Sleep(byte milliseconds) => Thread.Sleep(milliseconds);

    [FuzzTarget]
    public static unsafe void AccessViolation(byte value) => *(int*)unchecked((nint)0x0000_7F00_DEAD_0000) = value;

    [FuzzTarget]
    public static void UnhandledThreadException(byte value)
    {
        var thread = new Thread(() => throw new InvalidOperationException("Thread exception " + value));
        thread.Start();
        thread.Join();
    }

    [FuzzTarget]
    public static void EnvironmentExit(byte value) => Environment.Exit(42);

    [FuzzTarget]
    public static void TraceAssert(byte value) => Trace.Assert(value == 255, "value must be 255");

    /// <summary>The code under test catches the exception of the failed assertion.</summary>
    [FuzzTarget]
    public static void SwallowedAssert(byte value)
    {
        TryCheck(value);
        if (value == 2)
            throw new InvalidOperationException("After the assertion");
    }

    [FuzzTarget]
    public static async Task SwallowedAssertOnAnotherThread(byte value)
    {
        var thread = new Thread(() => TryCheck(value));
        thread.Start();
        thread.Join();
        await Task.Run(() => TryCheck(value)).ConfigureAwait(false);
    }

    /// <summary>With 1, starts a task whose assertion fails during the next execution.</summary>
    [FuzzTarget]
    public static void AssertAfterTheEnd(byte value)
    {
        if (value == 1)
        {
            NextExecution.Reset();
            s_lateTask = Task.Run(() =>
            {
                NextExecution.Wait();
                TryCheck(1);
            });
        }
        else
        {
            NextExecution.Set();
            s_lateTask?.Wait();
        }
    }

    private static readonly ManualResetEventSlim NextExecution = new();
    private static Task? s_lateTask;

    private static bool TryCheck(byte value)
    {
        try
        {
            Check(value);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static void Check(byte value) => Trace.Assert(value is not (1 or 2), "value must not be 1 or 2");

    [FuzzTarget]
    public static void ManagedOutOfMemory(byte value)
    {
        var list = new List<byte[]>();
        while (true)
        {
            var array = new byte[16 * 1024 * 1024];
            array.AsSpan().Fill(value);
            list.Add(array);
        }
    }

    [FuzzTarget]
    public static unsafe void UnmanagedOutOfMemory(byte value)
    {
        while (true)
        {
            const int Size = 16 * 1024 * 1024;
            var pointer = (byte*)NativeMemory.Alloc(Size);
            new Span<byte>(pointer, Size).Fill(value);
        }
    }

    [FuzzTarget]
    public static void Allocate(int size)
    {
        var array = new byte[Math.Clamp(size, 0, int.MaxValue / 2)];
        array.AsSpan().Fill(1);
    }

    /// <summary>Allocates on a thread of the thread pool, after an await.</summary>
    [FuzzTarget]
    public static async Task AllocateAfterAwait(int size)
    {
        await Task.Yield();
        var array = new byte[Math.Clamp(size, 0, int.MaxValue / 2)];
        array.AsSpan().Fill(1);
    }

    [FuzzTarget]
    public static void Leak(byte value)
    {
        var array = new byte[256 * 1024];
        array.AsSpan().Fill(value);
        Leaked.Add(array);
    }

    [FuzzTarget(MemoryLimitMB = 300, TimeoutMs = 1234, StackSizeKB = 512, MallocLimitMB = 100)]
    public static void WithLimits(byte value) => _ = value;

    [FuzzTarget]
    public static async Task Async(int value)
    {
        await Task.Yield();
        if (value == 0x58585858)
            throw new InvalidOperationException("async crash");
    }

    [FuzzTarget]
    public static void ReadSomething(FuzzInput input)
    {
        _ = input.ReadInt32();
        _ = input.ReadString();
        _ = input.ReadBoolean();
    }
}

internal sealed class NoisyInt32Provider : IFuzzValueProvider<int>
{
    public NoisyInt32Provider() => Console.WriteLine("NoisyInt32Provider created");

    public int Read(FuzzInput input) => input.ReadInt32();
}
