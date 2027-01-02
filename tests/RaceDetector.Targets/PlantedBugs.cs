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

    /// <summary>A program that doesn't end by itself, such as a server.</summary>
    /// <param name="path">The file to create once the race happened.</param>
    public static int LostUpdateThenWait(string path)
    {
        LostUpdate(option: null);
        File.WriteAllText(path, "");
        Thread.Sleep(Timeout.Infinite);
        return 0;
    }

    /// <summary>Two tasks add to the same dictionary.</summary>
    /// <param name="option"><c>--ordered</c> for the correct version.</param>
    public static int SharedDictionary(string? option)
    {
        var gate = new Lock();
        var values = new Dictionary<int, int>();
        void Add(int key)
        {
            if (option == "--ordered")
            {
                lock (gate)
                {
                    values[key] = key;
                }
            }
            else
            {
                values[key] = key;
            }
        }

        Task.WaitAll(Task.Run(() => Add(1)), Task.Run(() => Add(2)));
        Console.WriteLine("Finished");
        return 0;
    }

    /// <summary>The same as <see cref="LostUpdate"/>, but both tasks also count their calls. This must not hide the race.</summary>
    /// <param name="option"><c>--ordered</c> for the correct version.</param>
    public static int HiddenByCounter(string? option)
    {
        var c = new Counter();
        var gate = new Lock();
        var calls = 0;
        void Increment()
        {
            Interlocked.Increment(ref calls);
            if (option == "--ordered")
            {
                lock (gate)
                {
                    c.Value++;
                }
            }
            else
            {
                c.Value++;
            }

            Interlocked.Increment(ref calls);
        }

        Task.WaitAll(Task.Run(Increment), Task.Run(Increment));
        Console.WriteLine($"Calls: {calls}");
        return 0;
    }

    /// <summary>A correct program: the second task waits until it sees the counter change.</summary>
    public static int OrderedByCounter()
    {
        var c = new Counter();
        var calls = 0;
        Task.WaitAll(
            Task.Run(() =>
            {
                c.Value++;
                Interlocked.Increment(ref calls);
            }),
            Task.Run(() =>
            {
                SpinWait.SpinUntil(() => Volatile.Read(ref calls) == 1);
                c.Value++;
            }));
        Console.WriteLine($"Value: {c.Value}");
        return 0;
    }

    /// <summary>Two tasks take two locks in opposite orders. They sometimes block each other, so the program doesn't wait for ever.</summary>
    /// <param name="option"><c>--ordered</c> for the correct version.</param>
    public static int LockOrder(string? option)
    {
        Lock first = new(), second = new();
        var value = 0;
        void Increment(Lock outer, Lock inner)
        {
            lock (outer)
            {
                lock (inner)
                {
                    value++;
                }
            }
        }

        var areFinished = Task.WaitAll(
            [
                Task.Run(() => Increment(first, second)),
                Task.Run(() => Increment(option == "--ordered" ? first : second, option == "--ordered" ? second : first)),
            ],
            TimeSpan.FromSeconds(3));
        Console.WriteLine(areFinished ? "Finished" : "Blocked");
        return 0;
    }

    /// <summary>A key is added between the check and the add. Each operation is correct alone: this is not a data race.</summary>
    public static int CheckThenAct()
    {
        var values = new System.Collections.Concurrent.ConcurrentDictionary<string, int>(StringComparer.Ordinal);
        void Add(int value)
        {
            if (!values.ContainsKey("key"))
            {
                values["key"] = value;
            }
        }

        Task.WaitAll(Task.Run(() => Add(1)), Task.Run(() => Add(2)));
        return 0;
    }

    /// <summary>The balance changes during the <see langword="await"/>, but each access is under the lock.</summary>
    public static async Task<int> AwaitAtomicity()
    {
        var gate = new Lock();
        var balance = 100;
        async Task WithdrawAsync(int amount)
        {
            int current;
            lock (gate)
            {
                current = balance;
            }

            await Task.Yield();
            lock (gate)
            {
                balance = current - amount;
            }
        }

        await Task.WhenAll(Task.Run(() => WithdrawAsync(10)), Task.Run(() => WithdrawAsync(20)));
        return 0;
    }

    private sealed class Connection
    {
        private readonly Lock _gate = new();
        private byte[]? _buffer = new byte[16];

        public bool IsOpen
        {
            get
            {
                lock (_gate)
                {
                    return _buffer is not null;
                }
            }
        }

        public void Close()
        {
            lock (_gate)
            {
                _buffer = null;
            }
        }

        public void Write(byte value)
        {
            lock (_gate)
            {
                _buffer![0] = value;
            }
        }
    }

    /// <summary>The object is closed between the check and the use, each under the lock.</summary>
    public static int UseAfterClose()
    {
        var connection = new Connection();
        Task.WaitAll(
            Task.Run(() =>
            {
                if (connection.IsOpen)
                {
                    try
                    {
                        connection.Write(1);
                    }
                    catch (NullReferenceException)
                    {
                        Console.WriteLine("Closed");
                    }
                }
            }),
            Task.Run(connection.Close));
        return 0;
    }
}
