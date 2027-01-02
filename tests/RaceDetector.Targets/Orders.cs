using System.Buffers;

namespace RaceDetector.Targets;

/// <summary>What orders two threads, and what must not.</summary>
internal static class Orders
{
    private sealed class Counter
    {
        public int Value;
        public volatile bool IsReady;
    }

    /// <summary>
    /// Two work items that only share the services of .NET. They never run at the same time, so only an order made by these services can
    /// hide the race.
    /// </summary>
    public static int SharedServices(string? service)
    {
        var c = new Counter();
        using var file = File.OpenHandle(typeof(Orders).Assembly.Location);
        Action use = service switch
        {
            "Nothing" => () => { },
            "ArrayPool" => () => ArrayPool<byte>.Shared.Return(ArrayPool<byte>.Shared.Rent(1000)),
            "TaskId" => () => _ = Task.CompletedTask.ContinueWith(_ => { }, TaskScheduler.Default).Id,
            "Timer" => () => new Timer(_ => { }, state: null, dueTime: 1, period: Timeout.Infinite).Dispose(),
            "Delay" => () => Task.Delay(1).Wait(),
            "LocalVariable" => () =>
            {
                var value = 0;
                Interlocked.Increment(ref value);
            },
            "SafeHandle" => () => _ = RandomAccess.GetLength(file),
            "WaitHandle" => () =>
            {
                using var handle = new ManualResetEvent(initialState: false);
                handle.Set();
                handle.WaitOne();
            },
            "Exception" => () => _ = new InvalidOperationException().Message,
            "Pool" => () => ThreadPool.QueueUserWorkItem(_ => { }),
            _ => throw new ArgumentException("Unknown service", nameof(service)),
        };

        Unordered.Run(Increment, Increment);
        return 0;

        void Increment()
        {
            use();
            c.Value++;
            use();
        }
    }

    /// <summary>A correct program: each access is ordered by something different.</summary>
    public static int Ordered()
    {
        for (var i = 0; i < 50; i++)
        {
            ThreadStartAndJoin();
            VolatileFlag();
            VolatileFieldOfCopy();
            InterlockedCounter();
            Continuations();
            ParallelWithLock();
            Async().GetAwaiter().GetResult();
        }

        return 0;
    }

    private static void ThreadStartAndJoin()
    {
        var c = new Counter { Value = 1 };
        var thread = new Thread(() => c.Value++);
        thread.Start();
        thread.Join();
        c.Value++;
    }

    private static void VolatileFlag()
    {
        var c = new Counter();
        var task = Task.Run(() =>
        {
            c.Value++;
            c.IsReady = true;
        });
        SpinWait.SpinUntil(() => c.IsReady);
        c.Value++;
        task.Wait();
    }

    private struct Flag
    {
        public volatile Counter? Counter;
    }

    /// <summary>The field is not read in the array, but in a copy of the structure.</summary>
    private static void VolatileFieldOfCopy()
    {
        var flags = new Flag[] { new() { Counter = new Counter { Value = 1 } } };
        foreach (var flag in flags)
        {
            flag.Counter!.Value++;
        }
    }

    /// <summary>The last one to decrement the counter reads the data of the others.</summary>
    private static void InterlockedCounter()
    {
        var left = new Counter();
        var right = new Counter();
        var remaining = 2;
        void Finish()
        {
            if (Interlocked.Decrement(ref remaining) == 0)
            {
                left.Value += right.Value;
            }
        }

        Parallel.Invoke(
            () =>
            {
                left.Value++;
                Finish();
            },
            () =>
            {
                right.Value++;
                Finish();
            });
    }

    private static void Continuations()
    {
        var c = new Counter();
        Task.Run(() => c.Value++)
            .ContinueWith(_ => c.Value++, TaskScheduler.Default)
            .ContinueWith(_ => c.Value++, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default)
            .Wait();
        c.Value++;
    }

    private static void ParallelWithLock()
    {
        var c = new Counter();
        var gate = new Lock();
        Parallel.For(0, 20, _ =>
        {
            lock (gate)
            {
                c.Value++;
            }
        });
        c.Value++;
    }

    private static async Task Async()
    {
        var c = new Counter();
        using var semaphore = new SemaphoreSlim(1);
        async Task Increment()
        {
            await Task.Yield();
            await semaphore.WaitAsync();
            c.Value++;
            semaphore.Release();
        }

        await Task.WhenAll(Increment(), Increment(), Increment());
        c.Value++;
        await Task.Delay(1);
        c.Value++;
    }
}
