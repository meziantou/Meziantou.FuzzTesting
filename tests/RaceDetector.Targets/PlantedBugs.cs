namespace RaceDetector.Targets;

/// <summary>The planted bugs of docs/race-detector-spec.md, each with a correct version.</summary>
internal static class PlantedBugs
{
    private sealed class Counter
    {
        public int Value;
    }

    /// <summary>Two tasks increment a counter without a lock: one of the updates can be lost.</summary>
    /// <param name="option"><c>--monitor</c> or <c>--lock</c>: the type of the lock of the correct version.</param>
    public static int LostUpdate(string? option)
    {
        var c = new Counter();
#pragma warning disable MA0158 // Use System.Threading.Lock: both types of locks are tested
        var monitor = new object();
#pragma warning restore MA0158
        var gate = new Lock();
        Action increment = option switch
        {
            "--monitor" => () =>
            {
                lock (monitor)
                {
                    c.Value++;
                }
            }
            ,
            "--lock" => () =>
            {
                lock (gate)
                {
                    c.Value++;
                }
            }
            ,
            _ => () => c.Value++,
        };

        Task.WaitAll(Task.Run(increment), Task.Run(increment));
        Console.WriteLine($"Value: {c.Value}");
        return 0;
    }
}
