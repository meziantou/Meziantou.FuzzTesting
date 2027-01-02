using System.Runtime.CompilerServices;

namespace RaceDetector.Targets;

/// <summary>What .NET orders by itself for a type: its static constructor, and its synchronized methods.</summary>
internal static class Types
{
    private sealed class Counter
    {
        public int Value;
    }

    /// <summary>The compiler lets .NET run this initialization just before the first access to a field.</summary>
    private static class Lazily
    {
        public static readonly Counter ReadOnly = new() { Value = 1 };
        public static Counter Writable = new() { Value = 1 };
        public static int Number = new Random(0).Next();
    }

    /// <summary>An explicit static constructor runs before the first call.</summary>
    private sealed class Precisely
    {
        private static readonly Counter Shared;

#pragma warning disable CA1810 // The explicit static constructor is what this type tests
        static Precisely()
        {
            Shared = new Counter();
            Shared.Value = 1;
        }
#pragma warning restore CA1810

        public int Value { get; } = Shared.Value;

        public static int Get() => Shared.Value;
    }

    private static class Generic<T>
    {
        public static readonly Counter Shared = new() { Value = typeof(T).Name.Length };
    }

    private sealed class Synchronized
    {
        private static int s_total;
        private int _value;

        [MethodImpl(MethodImplOptions.Synchronized)]
        public int Increment() => ++_value;

        [MethodImpl(MethodImplOptions.Synchronized)]
        public static int IncrementTotal() => ++s_total;

        /// <summary>Not the same lock as the other static method.</summary>
        [MethodImpl(MethodImplOptions.Synchronized)]
        public int IncrementTotalWithInstance() => ++s_total;

        [MethodImpl(MethodImplOptions.Synchronized)]
        public void Throw()
        {
            try
            {
                _value++;
                throw new InvalidOperationException();
            }
            finally
            {
                _value++;
            }
        }

        [MethodImpl(MethodImplOptions.Synchronized)]
        public void Catch()
        {
            try
            {
                Throw();
            }
            catch (InvalidOperationException)
            {
                _value++;
            }

            _value++;
        }

        public void IncrementWithLock()
        {
#pragma warning disable CA2002 // The synchronized methods use the same lock
            lock (this)
            {
                _value++;
            }
#pragma warning restore CA2002
        }

        public void IncrementWithoutLock() => _value++;
    }

    /// <summary>A correct program, one case per process as a static constructor only runs once.</summary>
    public static int Ordered(string? scenario)
    {
        var instance = new Synchronized();
        Action use = scenario switch
        {
            "ReadOnlyField" => () => _ = Lazily.ReadOnly.Value,
            "Field" => () => _ = Lazily.Writable.Value,
            "FieldAddress" => () => _ = Volatile.Read(ref Lazily.Number),
            "StaticMethod" => () => _ = Precisely.Get(),
            "Constructor" => () => _ = new Precisely().Value,
            "Generic" => () => _ = Generic<string>.Shared.Value,
            "Instance" => () => instance.Increment(),
            "Static" => () => Synchronized.IncrementTotal(),
            "Exception" => () =>
            {
                try
                {
                    instance.Throw();
                }
                catch (InvalidOperationException)
                {
                }

                instance.Catch();
            },
            "Lock" => () =>
            {
                instance.Increment();
                instance.IncrementWithLock();
            },
            _ => throw new ArgumentException("Unknown scenario", nameof(scenario)),
        };
        RunTwice(use, use);
        return 0;
    }

    /// <summary>The same features, used in a way that doesn't order the accesses.</summary>
    public static int Racy(string? scenario)
    {
        var instance = new Synchronized();
        var (first, second) = scenario switch
        {
            "Field" => (() => Lazily.Writable.Value++, () => Lazily.Writable.Value++),
            "Static" => (() => Synchronized.IncrementTotal(), () => instance.IncrementTotalWithInstance()),
            "OneSide" => (() => instance.Increment(), instance.IncrementWithoutLock),
            "AfterException" => (
                () =>
                {
                    try
                    {
                        instance.Throw();
                    }
                    catch (InvalidOperationException)
                    {
                    }

                    instance.IncrementWithoutLock();
                },
                () => instance.Increment()),
            _ => ((Action)(() => throw new ArgumentException("Unknown scenario", nameof(scenario))), (Action)(() => { })),
        };
        RunTwice(first, second);
        return 0;
    }

    /// <summary>Runs one after the other without ordering them, so the result is always the same.</summary>
    private static void RunTwice(Action first, Action second)
    {
        foreach (var action in new[] { first, second })
        {
            ThreadPool.UnsafeQueueUserWorkItem(_ => action(), state: null);
            Thread.Sleep(150);
        }
    }
}
