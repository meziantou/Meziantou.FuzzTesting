namespace RaceDetector.Targets;

/// <summary>What the random delays change.</summary>
internal static class Delays
{
    private sealed class Counter
    {
        public int Value;
    }

    private static int s_calls;
    private static volatile int s_last;

    /// <summary>Correct programs.</summary>
    public static int Ordered(string? scenario)
    {
        switch (scenario)
        {
            case "SameCalls":
                SameCalls();
                break;

            case "Collections":
                Collections();
                break;

            case "AtomicOperation":
                for (var i = 0; i < 100; i++)
                {
                    Interlocked.Increment(ref s_calls);
                }

                break;

            case "VolatileField":
                while (s_last++ < 100)
                {
                }

                break;

            case "TaskStart":
                for (var i = 0; i < 100; i++)
                {
                    _ = Task.Run(() => { });
                    _ = Task.Factory.StartNew(() => { }, CancellationToken.None, TaskCreationOptions.None, TaskScheduler.Default);
                    ThreadPool.QueueUserWorkItem(_ => { });
                }

                break;

            default:
                throw new ArgumentException("Unknown scenario", nameof(scenario));
        }

        return 0;
    }

    /// <summary>
    /// The first thread changes the counter before it takes the lock, and the second one after it. The race can only be seen when the
    /// second thread takes the lock first, but the first thread starts earlier.
    /// </summary>
    public static int Racy()
    {
        var gate = new Lock();
        var calls = 0;
        for (var i = 0; i < 30; i++)
        {
            var c = new Counter();
            var first = new Thread(() =>
            {
                c.Value++;
                lock (gate)
                {
                    calls++;
                }
            });
            var second = new Thread(() =>
            {
                lock (gate)
                {
                    calls++;
                }

                c.Value++;
            });
            first.Start();
            second.Start();
            first.Join();
            second.Join();
        }

        return 0;
    }

    /// <summary>Each thread and each work item always makes the same calls: nothing depends on the others.</summary>
    private static void SameCalls()
    {
        var gate = new Lock();
        var calls = 0;
        var total = 0;
        void Use()
        {
            for (var i = 0; i < 20; i++)
            {
                lock (gate)
                {
                    calls++;
                }

                Interlocked.Increment(ref total);
            }
        }

        using var finished = new CountdownEvent(10);
        for (var i = 0; i < 4; i++)
        {
            _ = Task.Run(() =>
            {
                Use();
                finished.Signal();
            });
            ThreadPool.QueueUserWorkItem(_ =>
            {
                Use();
                finished.Signal();
            });
        }

        // The callbacks run after the garbage collector moved the timer
        var callbacks = 0;
        var garbage = new byte[100][];
        for (var i = 0; i < garbage.Length; i++)
        {
            garbage[i] = new byte[1000];
        }

        Timer timer = null!;
        timer = new Timer(
            _ =>
            {
                // The second callback can't start before the end of the first one: on a slow machine, either of them could be the last
                Use();
                if (Interlocked.Increment(ref callbacks) == 1)
                {
                    timer.Change(dueTime: 1, Timeout.Infinite);
                }

                finished.Signal();
            },
            state: null,
            dueTime: 250,
            Timeout.Infinite);
        garbage = null;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);

        var threads = new[] { new Thread(Use), new Thread(Use) };
        foreach (var thread in threads)
        {
            thread.Start();
        }

        foreach (var thread in threads)
        {
            thread.Join();
        }

        finished.Wait();
        timer.Dispose();
    }

    /// <summary>Many threads wait while the garbage collector runs. Prints the time of the longest collections, in microseconds.</summary>
    private static void Collections()
    {
        var mustStop = false;
        var threads = new Thread[4];
        for (var i = 0; i < threads.Length; i++)
        {
            threads[i] = new Thread(() =>
            {
                while (!Volatile.Read(ref mustStop))
                {
                    var thread = new Thread(() =>
                    {
                        var own = new Lock();
                        lock (own)
                        {
                        }

                        lock (own)
                        {
                        }

                        lock (own)
                        {
                        }
                    });
                    thread.Start();
                    thread.Join();
                }
            });
            threads[i].Start();
        }

        var pauses = new double[100];
        for (var i = 0; i < pauses.Length; i++)
        {
            var before = GC.GetTotalPauseDuration();
            GC.Collect(0);
            pauses[i] = (GC.GetTotalPauseDuration() - before).TotalMicroseconds;
            Thread.Sleep(1);
        }

        Volatile.Write(ref mustStop, true);
        foreach (var thread in threads)
        {
            thread.Join();
        }

        Array.Sort(pauses);
        Console.WriteLine(pauses[pauses.Length * 9 / 10].ToString("F0", System.Globalization.CultureInfo.InvariantCulture));
    }
}
