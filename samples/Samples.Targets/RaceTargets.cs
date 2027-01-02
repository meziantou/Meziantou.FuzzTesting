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
