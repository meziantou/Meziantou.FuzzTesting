namespace RaceDetector.Targets;

/// <summary>The timers of .NET share locks, which don't order the programs that use them.</summary>
internal static class Timers
{
    private sealed class Counter
    {
        public int Value;
    }

    public static async Task<int> Ordered(string? scenario)
    {
        var c = new Counter();
        using var signal = new Unordered();
        switch (scenario)
        {
            case "Create":
                c.Value++;
                using (new Timer(_ => { c.Value++; signal.Signal(); }, state: null, dueTime: 1, period: Timeout.Infinite))
                {
                    signal.Wait();
                }

                break;

            case "Change":
                using (var timer = new Timer(_ => { c.Value++; signal.Signal(); }))
                {
                    c.Value++;
                    timer.Change(1, Timeout.Infinite);
                    signal.Wait();
                }

                break;

            case "DisposeAsync":
                var finished = new Timer(_ => { c.Value++; signal.Signal(); }, state: null, dueTime: 1, period: Timeout.Infinite);
                signal.Wait();
                await finished.DisposeAsync();
                c.Value++;
                break;

            case "DisposeAsyncDuringCallback":
                var running = new Timer(_ => { signal.Signal(); Thread.Sleep(50); c.Value++; }, state: null, dueTime: 1, period: Timeout.Infinite);
                signal.Wait();
                await running.DisposeAsync();
                c.Value++;
                break;

            case "SeveralCallbacks":
                var periodic = new Timer(
                    _ =>
                    {
                        lock (c)
                        {
                            c.Value++;
                            signal.Signal();
                        }
                    },
                    state: null,
                    dueTime: 1,
                    period: 1);
                signal.Wait(5);
                await periodic.DisposeAsync();
                c.Value++;
                break;

            case "Delay":
                for (var i = 0; i < 5; i++)
                {
                    c.Value++;
                    await Task.Delay(1);
                }

                break;

            case "PeriodicTimer":
                using (var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(1)))
                {
                    for (var i = 0; i < 5; i++)
                    {
                        c.Value++;
                        await timer.WaitForNextTickAsync();
                    }
                }

                break;

            case "CancelAfter":
                using (var source = new CancellationTokenSource())
                {
                    c.Value++;
                    source.Token.Register(() => { c.Value++; signal.Signal(); });
                    source.CancelAfter(1);
                    signal.Wait();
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
        using var signal = new Unordered();
        switch (scenario)
        {
            case "AfterCreation":
                using (new Timer(_ => { c.Value++; signal.Signal(); }, state: null, dueTime: 1, period: Timeout.Infinite))
                {
                    c.Value++;
                    signal.Wait();
                }

                break;

            case "TwoTimers":
                for (var i = 1; i <= 2; i++)
                {
                    using (new Timer(_ => { c.Value++; signal.Signal(); }, state: null, dueTime: 1, period: Timeout.Infinite))
                    {
                        signal.Wait(i);
                    }
                }

                break;

            case "SeveralCallbacks":
                using (new Timer(_ => { c.Value++; signal.Signal(); }, state: null, dueTime: 1, period: 20))
                {
                    signal.Wait(3);
                }

                break;

            // It doesn't wait for the callbacks
            case "Dispose":
                var timer = new Timer(_ => { c.Value++; signal.Signal(); }, state: null, dueTime: 1, period: Timeout.Infinite);
                signal.Wait();
                timer.Dispose();
                c.Value++;
                break;

            default:
                throw new ArgumentException("Unknown scenario", nameof(scenario));
        }

        return 0;
    }
}
