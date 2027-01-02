using System.Collections.Concurrent;

namespace RaceDetector.Targets;

/// <summary>Programs that run several inputs, as the fuzzer does.</summary>
internal static class Inputs
{
    private sealed class Counter
    {
        public int Value;
    }

    public static int Racy(string? scenario)
    {
        switch (scenario)
        {
            case "SameInput":
                // The first input is correct
                for (var input = 10; input < 14; input++)
                {
                    RaceDetectorProbe.StartInput(input);
                    RunTwoThreads(input == 10 ? new Lock() : null);
                }

                break;

            case "WorkLeftRunning":
                WorkLeftRunning();
                break;

            case "LongLivedWorker":
                LongLivedWorker();
                break;

            case "StartedBefore":
                StartedBefore();
                break;

            case "WithoutInput":
                RunTwoThreads(gate: null);
                break;

            default:
                throw new ArgumentException("Unknown scenario", nameof(scenario));
        }

        return 0;
    }

    private static void RunTwoThreads(Lock? gate)
    {
        var c = new Counter();
        void Increment()
        {
            if (gate is null)
            {
                c.Value++;
            }
            else
            {
                lock (gate)
                {
                    c.Value++;
                }
            }
        }

        var threads = new[] { new Thread(Increment), new Thread(Increment) };
        foreach (var thread in threads)
        {
            thread.Start();
        }

        foreach (var thread in threads)
        {
            thread.Join();
        }
    }

    /// <summary>The thread of an input is still running during the third one.</summary>
    private static void WorkLeftRunning()
    {
        var c = new Counter();
        RaceDetectorProbe.StartInput(10);
        var thread = new Thread(() =>
        {
            Thread.Sleep(300);
            c.Value++;
        });
        thread.Start();
        RaceDetectorProbe.StartInput(11);
        RaceDetectorProbe.StartInput(12);
        c.Value++;
        thread.Join();
    }

    /// <summary>Nothing orders the thread after an input, so its work belongs to the one that is running.</summary>
    private static void StartedBefore()
    {
        var c = new Counter();
        var thread = new Thread(() =>
        {
            Thread.Sleep(300);
            c.Value++;
        });
        thread.Start();
        RaceDetectorProbe.StartInput(10);
        c.Value++;
        thread.Join();
    }

    /// <summary>The first input starts a thread that works for all of them.</summary>
    private static void LongLivedWorker()
    {
        using var items = new BlockingCollection<Counter>();
        RaceDetectorProbe.StartInput(10);
        var thread = new Thread(() =>
        {
            foreach (var item in items.GetConsumingEnumerable())
            {
                item.Value++;
            }
        });
        thread.Start();
        items.Add(new Counter());
        RaceDetectorProbe.StartInput(11);
        var c = new Counter();
        items.Add(c);
        Thread.Sleep(200); // The other thread takes it first, so nothing orders this thread after it
        c.Value++;
        items.CompleteAdding();
        thread.Join();
    }
}
