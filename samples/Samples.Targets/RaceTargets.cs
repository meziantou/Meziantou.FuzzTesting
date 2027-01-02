using System.Diagnostics.CodeAnalysis;
using Meziantou.FuzzTesting;

namespace Samples.Targets;

/// <summary>Targets whose bugs are only found by the race detector: their result is usually right.</summary>
public static class RaceTargets
{
    private sealed class Counter
    {
        public int Value;
    }

    private static Counter s_shared = new();

    /// <summary>The lock is skipped when the input starts with FAST.</summary>
    [FuzzTarget]
    [FuzzSeed("SLOW")]
    public static void InputGated(ReadOnlySpan<byte> data) => Increment(new Counter(), data.StartsWith("FAST"u8) ? null : new Lock());

    /// <summary>The same program, without the bug.</summary>
    [FuzzTarget]
    public static void AlwaysLocked(ReadOnlySpan<byte> data) => Increment(new Counter(), new Lock());

    /// <summary>The input "start" leaves a thread running, which races with the input "use".</summary>
    [FuzzTarget]
    public static void WorkLeftRunning(ReadOnlySpan<byte> data)
    {
        if (data.SequenceEqual("start"u8))
        {
            s_shared = new Counter();
            var counter = s_shared;
            new Thread(() =>
            {
                Thread.Sleep(300);
                counter.Value++;
            }).Start();
        }
        else if (data.SequenceEqual("use"u8))
        {
            s_shared.Value++;
            Thread.Sleep(600); // The thread of the other input must still exist
        }
    }

    /// <summary>An object shared without synchronization, which is usually harmless.</summary>
    [FuzzTarget]
    public static void Publication(ReadOnlySpan<byte> data)
    {
        s_published = null;
        var reader = new Thread(() =>
        {
            Counter? counter;
            while ((counter = s_published) is null)
            {
                Thread.Sleep(1);
            }

            _ = counter.Value;
        });
        reader.Start();
        s_published = new Counter { Value = data.Length };
        reader.Join();
    }

    private static Counter? s_published;

    private sealed class Box<T>
    {
        public T? Value;
    }

    /// <summary>A correct target that uses a generic field many times, and allocates almost nothing.</summary>
    [FuzzTarget(MallocLimitMB = 8)]
    public static void GenericField(ReadOnlySpan<byte> data)
    {
        var box = new Box<int>();
        for (var i = 0; i < 1_000_000; i++)
        {
            Replace(box, i);
        }

        static void Replace<T>(Box<T> box, T value)
        {
            if (box.Value is not null)
            {
                box.Value = value;
            }
        }
    }

    private sealed class Account
    {
        public readonly Lock Gate = new();
        public int Balance;
    }

    /// <summary>Two transfers take the locks of the accounts in different orders when the input starts with SWAP.</summary>
    [FuzzTarget]
    [FuzzSeed("SAME")]
    public static void LockOrder(ReadOnlySpan<byte> data)
    {
        Account first = new(), second = new();
        var isReversed = data.StartsWith("SWAP"u8);
        var thread = new Thread(() => Transfer(first, second));
        thread.Start();
        if (isReversed)
        {
            Thread.Sleep(100); // The threads rarely block each other, but they can
            Transfer(second, first);
        }
        else
        {
            Transfer(first, second);
        }

        thread.Join();
    }

    private static void Transfer(Account from, Account to)
    {
        lock (from.Gate)
        {
            lock (to.Gate)
            {
                from.Balance--;
                to.Balance++;
            }
        }
    }

    /// <summary>A race, then the process dies.</summary>
    [FuzzTarget]
    public static void RaceThenCrash(ReadOnlySpan<byte> data)
    {
        Increment(new Counter(), gate: null);
        if (data.SequenceEqual("failfast"u8))
        {
            Environment.FailFast("Planted crash");
        }

        if (data.SequenceEqual("overflow"u8))
        {
            Recurse(0);
        }

        if (data.SequenceEqual("hang"u8))
        {
            Thread.Sleep(Timeout.Infinite);
        }

        if (data.SequenceEqual("exit"u8))
        {
            Environment.Exit(3);
        }
    }

    [SuppressMessage("Major Bug", "S2190:Loops and recursions should not be infinite", Justification = "Planted bug")]
    private static int Recurse(int depth) => Recurse(depth + 1) + depth;

    private static void Increment(Counter counter, Lock? gate)
    {
        void Run()
        {
            if (gate is null)
            {
                counter.Value++;
                return;
            }

            lock (gate)
            {
                counter.Value++;
            }
        }

        var first = Task.Run(Run);
        var second = Task.Run(Run);
        Task.WaitAll(first, second);
    }
}
