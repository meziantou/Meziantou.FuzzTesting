namespace RaceDetector.Targets;

/// <summary>Programs that give a lot to remember to the detector.</summary>
internal static class Memory
{
    private sealed class Counter
    {
        public int Value;
    }

    /// <summary>Correct programs, which use something big in the middle of a work shared by two threads.</summary>
    public static int Ordered(string? scenario)
    {
        var c = new Counter();
        var gate = new Lock();
        void Work()
        {
            for (var i = 0; i < 5; i++)
            {
                lock (gate)
                {
                    c.Value++;
                }

                Use(scenario);
                lock (gate)
                {
                    c.Value++;
                }
            }
        }

        var threads = new[] { new Thread(Work), new Thread(Work) };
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

    /// <summary>A race whose first access is made before or after something big, which comes before the second one.</summary>
    public static int Racy(string? scenario)
    {
        var c = new Counter();
        Unordered.Run(
            () =>
            {
                if (scenario == "Recent")
                {
                    Use("Objects");
                }

                c.Value++;
                if (scenario == "Old")
                {
                    Use("Objects");
                }
            },
            () => c.Value++);
        return 0;
    }

    private static void Use(string? scenario)
    {
        switch (scenario)
        {
            case "Objects":
                var objects = new Counter[200_000];
                for (var i = 0; i < objects.Length; i++)
                {
                    objects[i] = new Counter { Value = i };
                }

                GC.KeepAlive(objects);
                break;

            case "Array":
                var numbers = new long[500_000];
                for (var i = 0; i < numbers.Length; i++)
                {
                    numbers[i] = i;
                }

                GC.KeepAlive(numbers);
                break;

            case "Locks":
                var locks = new Counter[20_000];
                for (var i = 0; i < locks.Length; i++)
                {
                    locks[i] = new Counter();
                    lock (locks[i])
                    {
                        locks[i].Value++;
                    }
                }

                GC.KeepAlive(locks);
                break;

            case "Tasks":
                var tasks = new Task[5_000];
                for (var i = 0; i < tasks.Length; i++)
                {
                    var c = new Counter();
                    tasks[i] = Task.Run(() => c.Value++);
                }

                Task.WaitAll(tasks);
                break;

            case "Published":
                // The reader finds the objects without any order with the writer
                var published = new Counter?[20_000];
                Unordered.Run(
                    () =>
                    {
                        for (var i = 0; i < published.Length; i++)
                        {
                            published[i] = new Counter { Value = i };
                        }
                    },
                    () =>
                    {
                        var sum = 0;
                        foreach (var counter in published)
                        {
                            sum += counter!.Value;
                        }
                    });
                break;

            case "Recursion":
                Visit(depth: 14);
                break;

            default:
                throw new ArgumentException("Unknown scenario", nameof(scenario));
        }
    }

    private static int Visit(int depth)
    {
        var c = new Counter { Value = depth };
        return depth == 0 ? c.Value : Visit(depth - 1) + Visit(depth - 1) + c.Value;
    }
}
