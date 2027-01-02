namespace RaceDetector.Targets;

/// <summary>Numbers and references that are changed with atomic operations.</summary>
internal static class Atomics
{
    private sealed class Data
    {
        public int Value;
        public int Count;
        public long Total;
        public Data? Next;
    }

    public static int Ordered(string? scenario)
    {
        var data = new Data();
        Action[] actions = scenario switch
        {
            // Who reads the number, in one way or another, is after who changed it
            "VolatileRead" => [
                () => { data.Value++; Interlocked.Increment(ref data.Count); },
                () => { _ = Volatile.Read(ref data.Count); data.Value++; }],
            "UsedResult" => [
                () => { data.Value++; Interlocked.Increment(ref data.Count); },
                () => { if (Interlocked.Increment(ref data.Count) == 2) { data.Value++; } }],
            "CompareExchange" => [
                () => { data.Value++; Interlocked.Exchange(ref data.Count, 1); },
                () =>
                {
                    Interlocked.CompareExchange(ref data.Count, 2, 0);
                    if (data.Count == 1)
                    {
                        data.Value++;
                    }
                }],
            "Reference" => [
                () => { data.Value++; Interlocked.Exchange(ref data.Next, new Data()); },
                () => { Interlocked.Exchange(ref data.Next, null); data.Value++; }],
            "SpinLock" => [
                () => IncrementWithSpinLock(data),
                () => IncrementWithSpinLock(data)],

            // The number itself
            "OnlyUpdates" => [
                () => { Interlocked.Increment(ref data.Count); Interlocked.Add(ref data.Total, 5); },
                () => { Interlocked.Decrement(ref data.Count); _ = Interlocked.Exchange(ref data.Total, 5); }],
            "OrdinaryRead" => [
                () => Interlocked.Increment(ref data.Count),
                () => Use(data.Count),
                () => Interlocked.Increment(ref data.Count)],
            "VolatileWrite" => [
                () => Volatile.Write(ref data.Count, 5),
                () => Interlocked.Increment(ref data.Count),
                () => Volatile.Write(ref data.Count, 5)],
            "WriteBeforeUpdate" => [
                () => { data.Count = 5; Interlocked.Increment(ref data.Count); },
                () => Interlocked.Increment(ref data.Count)],
            _ => throw new ArgumentException("Unknown scenario", nameof(scenario)),
        };
        Unordered.Run(actions);
        return 0;
    }

    public static int Racy(string? scenario)
    {
        var data = new Data();
        var array = new int[2];
        Action[] actions = scenario switch
        {
            "Increment" => Twice(() => Interlocked.Increment(ref data.Count), data),
            "Decrement" => Twice(() => Interlocked.Decrement(ref data.Count), data),
            "Add" => Twice(() => Interlocked.Add(ref data.Total, 5), data),
            "Or" => Twice(() => Interlocked.Or(ref data.Count, 5), data),
            "Exchange" => Twice(() => Interlocked.Exchange(ref data.Total, 5), data),

            // One of the two changes of the number can be lost
            "WriteAfterUpdate" => [() => Interlocked.Increment(ref data.Count), () => data.Count = 0],
            "UpdateAfterWrite" => [() => data.Count = 0, () => Interlocked.Increment(ref data.Count)],
            "WriteAfterOwnUpdate" => [
                () => { Interlocked.Increment(ref data.Count); data.Count = 0; },
                () => Interlocked.Increment(ref data.Count)],
            "Element" => [() => Interlocked.Increment(ref array[1]), () => array[1] = 0],
            "CompareExchange" => [() => Interlocked.CompareExchange(ref data.Total, 1, 0), () => data.Total = 5],
            _ => throw new ArgumentException("Unknown scenario", nameof(scenario)),
        };
        Unordered.Run(actions);
        return 0;
    }

    /// <summary>A statistics counter, which two threads share without anything else.</summary>
    private static Action[] Twice(Action count, Data data)
    {
        void Increment()
        {
            count();
            data.Value++;
            count();
        }

        return [Increment, Increment];
    }

    private static void IncrementWithSpinLock(Data data)
    {
        while (Interlocked.Exchange(ref data.Count, 1) == 1)
        {
            Thread.Yield();
        }

        data.Value++;
        Interlocked.Exchange(ref data.Count, 0);
    }

    private static void Use(int value) => _ = value;
}
