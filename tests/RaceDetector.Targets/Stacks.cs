using System.Runtime.CompilerServices;

namespace RaceDetector.Targets;

/// <summary>
/// Races whose stacks are known. The names of the methods say what the stack must be: <c>Level1</c> calls <c>Level2</c>, and so on.
/// </summary>
internal static class Stacks
{
    private sealed class Counter
    {
        public int Value;
    }

    public static int Run(string? scenario)
    {
        var c = new Counter();
        Action<Counter> action = scenario switch
        {
            "Calls" => Level1,
            "Recursion" => c => Recurse(c, 3),
            "Caught" => Caught,
            "CaughtByDotNet" => CaughtByDotNet,
            "Filter" => Filter,
            "Async" => c => ResumeAsync(c).GetAwaiter().GetResult(),
            "AsyncCalls" => c => AsyncLevel1(c).GetAwaiter().GetResult(),
            "Iterator" => c => Console.WriteLine(Iterate(c).Count()),
            _ => throw new ArgumentException("Unknown scenario", nameof(scenario)),
        };

        var threads = new[] { new Thread(() => action(c)), new Thread(() => action(c)) };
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

    /// <summary>Prints the stack of an exception: the lines must be the same with and without the detector.</summary>
    public static int ExceptionLines()
    {
        var c = new Counter();
        try
        {
            for (var i = 0; i < 3; i++)
            {
                c.Value += i;
                ThrowIfLarge(c);
            }
        }
        catch (InvalidOperationException exception)
        {
            Console.WriteLine(exception.StackTrace);
        }

        return 0;
    }

    private static void ThrowIfLarge(Counter c)
    {
        var previous = c.Value;
        c.Value = previous + 1;
        if (c.Value > 3)
        {
            c.Value = 0;
            throw new InvalidOperationException();
        }

        c.Value = previous;
        c.Value++;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Level1(Counter c) => Level2(c);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Level2(Counter c) => Level3(c);

    private static void Level3(Counter c) => c.Value++;

    private static void Recurse(Counter c, int depth)
    {
        if (depth == 1)
        {
            c.Value++;
        }
        else
        {
            Recurse(c, depth - 1);
        }
    }

    /// <summary>The frames that the exception leaves must not stay in the stack.</summary>
    private static void Caught(Counter c)
    {
        try
        {
            ThrowDeeply(5);
        }
        catch (InvalidOperationException)
        {
        }

        Level3(c);
    }

    private static void ThrowDeeply(int depth)
    {
        if (depth == 0)
        {
            throw new InvalidOperationException();
        }

        ThrowDeeply(depth - 1);
    }

    /// <summary>The exception is caught by .NET, which then calls another method at the same depth or lower.</summary>
    private static void CaughtByDotNet(Counter c)
    {
        using var source = new CancellationTokenSource();
        // The last callback runs first
        using var second = source.Token.Register(() => Level3(c));
        using var first = source.Token.Register(() => ThrowDeeply(0));
        try
        {
            source.Cancel(throwOnFirstException: false);
        }
        catch (AggregateException)
        {
        }
    }

    /// <summary>The filter runs while the frames that threw still exist.</summary>
    private static void Filter(Counter c)
    {
        try
        {
            ThrowDeeply(3);
        }
        catch (InvalidOperationException) when (IsExpected())
        {
            Level3(c);
        }
    }

    private static bool IsExpected() => true;

    private static async Task ResumeAsync(Counter c)
    {
        await Task.Yield();
        Level3(c);
    }

    private static async Task AsyncLevel1(Counter c)
    {
        await AsyncLevel2(c);
        Level3(c);
    }

    private static async Task AsyncLevel2(Counter c)
    {
        await Task.Yield(); // Not Task.Delay: the timers of .NET share a lock, which can order the two threads
    }

    private static IEnumerable<int> Iterate(Counter c)
    {
        yield return 1;
        Level3(c);
        yield return 2;
    }
}
