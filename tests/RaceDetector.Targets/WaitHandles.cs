using System.Runtime.InteropServices;

namespace RaceDetector.Targets;

/// <summary>The handles of the system, which .NET implements in a different way on each platform.</summary>
internal static class WaitHandles
{
    private sealed class Counter
    {
        public int Value;
    }

    private sealed class CountingHandle(Counter c) : SafeHandle(invalidHandleValue: 0, ownsHandle: true)
    {
        public override bool IsInvalid => false;

        protected override bool ReleaseHandle()
        {
            c.Value++;
            return true;
        }
    }

    public static int Ordered(string? scenario)
    {
        var c = new Counter();
        using var first = new ManualResetEvent(initialState: false);
        using var second = new ManualResetEvent(initialState: false);
        switch (scenario)
        {
            case "ManualResetEvent":
                Start(() => { c.Value++; first.Set(); });
                first.WaitOne();
                c.Value++;
                break;

            case "AutoResetEvent":
                using (var auto = new AutoResetEvent(initialState: false))
                {
                    Start(() => { c.Value++; auto.Set(); });
                    auto.WaitOne(TimeSpan.FromMinutes(1));
                    c.Value++;
                }

                break;

            case "Mutex":
                using (var mutex = new Mutex())
                {
                    Repeat(() => { mutex.WaitOne(); c.Value++; mutex.ReleaseMutex(); });
                }

                break;

            case "Semaphore":
                using (var semaphore = new Semaphore(initialCount: 1, maximumCount: 1))
                {
                    Repeat(() => { semaphore.WaitOne(); c.Value++; semaphore.Release(); });
                }

                break;

            case "WaitAll":
                var other = new Counter();
                Start(() => { c.Value++; first.Set(); });
                Start(() => { other.Value++; second.Set(); });
                WaitHandle.WaitAll([first, second]);
                c.Value++;
                other.Value++;
                break;

            case "WaitAny":
                Start(() => { c.Value++; second.Set(); });
                if (WaitHandle.WaitAny([first, second]) == 1)
                {
                    c.Value++;
                }

                break;

            case "SignalAndWait":
                Start(() => { first.WaitOne(); c.Value++; second.Set(); });
                c.Value++;
                WaitHandle.SignalAndWait(first, second);
                c.Value++;
                break;

            case "Registered":
                var registered = ThreadPool.RegisterWaitForSingleObject(first, (_, _) => { c.Value++; second.Set(); }, state: null, Timeout.Infinite, executeOnlyOnce: true);
                c.Value++;
                first.Set();
                second.WaitOne();
                c.Value++;
                registered.Unregister(waitObject: null);
                break;

            case "TimerDispose":
                using (var signal = new Unordered())
                {
                    using var timer = new Timer(_ => { signal.Signal(); Thread.Sleep(50); c.Value++; }, state: null, dueTime: 1, period: Timeout.Infinite);
                    signal.Wait();
                    timer.Dispose(first);
                    first.WaitOne();
                    c.Value++;
                }

                break;

            case "ManualResetEventSlim":
                using (var slim = new ManualResetEventSlim())
                {
                    Start(() => { c.Value++; slim.Set(); });
                    slim.WaitHandle.WaitOne();
                    c.Value++;
                }

                break;

            case "CancellationToken":
                using (var source = new CancellationTokenSource())
                {
                    Start(() => { c.Value++; source.Cancel(); });
                    source.Token.WaitHandle.WaitOne();
                    c.Value++;
                }

                break;

            case "SafeHandle":
                using (var handle = new CountingHandle(c))
                {
                    Unordered.Run(
                        () =>
                        {
                            var success = false;
                            handle.DangerousAddRef(ref success);
                            c.Value++;
                            handle.DangerousRelease();
                        },
                        handle.Dispose);
                }

                break;

            default:
                throw new ArgumentException("Unknown scenario", nameof(scenario));
        }

        return 0;
    }

    public static int Racy(string? scenario)
    {
        var c = new Counter();
        using var first = new ManualResetEvent(initialState: false);
        using var second = new ManualResetEvent(initialState: false);
        switch (scenario)
        {
            case "OtherEvent":
                Unordered.Run(
                    () => { c.Value++; first.Set(); },
                    () => { second.Set(); second.WaitOne(); c.Value++; });
                break;

            // Both are signaled, but the wait only tells about the first one
            case "WaitAny":
                Unordered.Run(
                    () => first.Set(),
                    () => { c.Value++; second.Set(); },
                    () =>
                    {
                        WaitHandle.WaitAny([first, second]);
                        c.Value++;
                    });
                break;

            case "Timeout":
                using (var semaphore = new Semaphore(initialCount: 0, maximumCount: 2))
                {
                    Unordered.Run(
                        () => { c.Value++; semaphore.Release(); semaphore.WaitOne(); },
                        () => { semaphore.WaitOne(0); c.Value++; });
                }

                break;

            default:
                throw new ArgumentException("Unknown scenario", nameof(scenario));
        }

        return 0;
    }

    private static void Start(Action action) => ThreadPool.UnsafeQueueUserWorkItem(_ => action(), state: null);

    private static void Repeat(Action action)
    {
        var threads = new Thread[4];
        for (var i = 0; i < threads.Length; i++)
        {
            threads[i] = new Thread(() =>
            {
                for (var j = 0; j < 20; j++)
                {
                    action();
                }
            });
            threads[i].Start();
        }

        foreach (var thread in threads)
        {
            thread.Join();
        }
    }
}
