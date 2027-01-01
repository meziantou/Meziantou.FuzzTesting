namespace RaceDetector.Targets;

/// <summary>What happens when the garbage collector moves the objects.</summary>
internal static class Collections
{
    private sealed class Counter
    {
        public int Value;
    }

    /// <summary>A race between two accesses separated by a collection that moves the object.</summary>
    public static int RaceAcrossCollection()
    {
        for (var i = 0; i < 100; i++)
        {
            _ = new byte[1000];
        }

        var c = new Counter();
        for (var i = 0; i < 2; i++)
        {
            ThreadPool.UnsafeQueueUserWorkItem(_ => c.Value++, state: null);
            Thread.Sleep(100); // The main thread doesn't wait for the work item in a way that orders them
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        }

        return 0;
    }

    /// <summary>A correct program: each thread uses its own objects, which take the addresses of the dead objects of the others.</summary>
    public static int ReusedAddresses()
    {
        var threads = new Thread[4];
        for (var i = 0; i < threads.Length; i++)
        {
            threads[i] = new Thread(() =>
            {
                var kept = new Counter[100];
                for (var j = 0; j < 20_000; j++)
                {
                    var c = new Counter();
                    c.Value++;
                    kept[j % kept.Length] = c;
                    if (kept[j * 7 % kept.Length] is { } other)
                    {
                        other.Value++;
                    }

                    if (j % 1000 == 0)
                    {
                        GC.Collect(j % 3000 == 0 ? 2 : 0, GCCollectionMode.Forced, blocking: true, compacting: j % 2000 == 0);
                    }
                }
            });
        }

        foreach (var thread in threads)
        {
            thread.Start();
        }

        foreach (var thread in threads)
        {
            thread.Join();
        }

        return 0;
    }

    /// <summary>Measures the collections when the detector remembers many objects.</summary>
    public static int CollectionTime()
    {
        var objects = new Counter[1_000_000];
        for (var i = 0; i < objects.Length; i++)
        {
            objects[i] = new Counter { Value = i };
        }

        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        const int Count = 5;
        for (var i = 0; i < Count; i++)
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        }

        var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(start);
        Console.WriteLine($"ms/collection={elapsed.TotalMilliseconds / Count:F0}");
        GC.KeepAlive(objects);
        return 0;
    }
}
