namespace RaceDetector.Library;

/// <summary>A counter that is not protected: its races belong to the library.</summary>
public sealed class LibraryCounter
{
    private int _value;

    public int Increment() => ++_value;
}

/// <summary>A lock that only uses a static field.</summary>
public static class LibraryLock
{
    private static int s_taken;

    public static void Enter()
    {
        while (Interlocked.CompareExchange(ref s_taken, 1, 0) != 0)
        {
            Thread.Yield();
        }
    }

    public static void Exit() => Volatile.Write(ref s_taken, 0);
}

#pragma warning disable CA1000 // A library can do it
/// <summary>Creates an object of the caller, the first time that it is used.</summary>
public static class LibrarySingleton<T>
    where T : new()
{
    private static readonly T s_instance = new();

    public static T Instance => s_instance;
}

/// <summary>The same, with a static constructor that runs at the first call.</summary>
public static class LibraryExplicitSingleton<T>
    where T : new()
{
    private static readonly T s_instance;

#pragma warning disable CA1810 // The static constructor changes when the type is initialized
    static LibraryExplicitSingleton() => s_instance = new();
#pragma warning restore CA1810

    public static T Instance => s_instance;
}
#pragma warning restore CA1000

public static class LibraryCalls
{
    public static void Run(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        action();
    }

    /// <summary>The list belongs to the caller.</summary>
    public static void AddTo(ICollection<int> numbers)
    {
        ArgumentNullException.ThrowIfNull(numbers);
        numbers.Add(1);
    }
}
