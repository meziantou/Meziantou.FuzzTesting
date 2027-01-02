#pragma warning disable CA2000 // Dispose objects before losing scope: the locks are used until the end of the program
#pragma warning disable MA0064 // Avoid locking on publicly accessible instance: the locks are arguments
namespace RaceDetector.Targets;

/// <summary>Programs that take several locks. None of them has a data race.</summary>
internal static class Deadlocks
{
    private const int LongTime = 30_000;

#pragma warning disable MA0158 // Use System.Threading.Lock: both types of locks are tested
    private sealed class Monitors
    {
        public readonly object First = new();
        public readonly object Second = new();
        public readonly object Third = new();
    }
#pragma warning restore MA0158

    private sealed class Synchronized(Synchronized? other)
    {
        public Synchronized? Other { get; set; } = other;

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.Synchronized)]
        public void Call() => Other?.End();

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.Synchronized)]
        public void Throw() => throw new InvalidOperationException(Other is null ? "Planted" : "");

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.Synchronized)]
        public static void CallStatic()
        {
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.Synchronized)]
        private void End()
        {
        }
    }

    /// <summary>Two locks of the same type, whatever this type is.</summary>
    private sealed record Pair(Action EnterFirst, Action ExitFirst, Action EnterSecond, Action ExitSecond)
    {
        public void InOrder()
        {
            EnterFirst();
            EnterSecond();
            ExitSecond();
            ExitFirst();
        }

        public void InOtherOrder()
        {
            EnterSecond();
            EnterFirst();
            ExitFirst();
            ExitSecond();
        }
    }

    /// <summary>The threads take the same locks in different orders, at different times: nothing blocks.</summary>
    public static async Task<int> Possible(string? scenario)
    {
        var m = new Monitors();
        switch (scenario)
        {
            case "TwoLocks":
                OneAfterTheOther(
                    () =>
                    {
                        lock (m.First)
                        {
                            lock (m.Second)
                            {
                            }
                        }
                    },
                    () =>
                    {
                        lock (m.Second)
                        {
                            lock (m.First)
                            {
                            }
                        }
                    });
                break;

            case "ThreeLocks":
                OneAfterTheOther(
                    () => Nest(m.First, m.Second),
                    () => Nest(m.Second, m.Third),
                    () => Nest(m.Third, m.First));
                break;

            case "Lock":
            case "Mutex":
            case "Semaphore":
            case "SemaphoreSlim":
            case "WriteLock":
            case "UpgradeableLock":
                var pair = CreatePair(scenario);
                OneAfterTheOther(pair.InOrder, pair.InOtherOrder);
                break;

            case "Synchronized":
                var left = new Synchronized(other: null);
                var right = new Synchronized(left);
                left.Other = right;
                OneAfterTheOther(left.Call, right.Call);
                break;

            case "TwoTypes":
                var gate = new Lock();
                OneAfterTheOther(
                    () =>
                    {
                        lock (m.First)
                        {
                            lock (gate)
                            {
                            }
                        }
                    },
                    () =>
                    {
                        lock (gate)
                        {
                            lock (m.First)
                            {
                            }
                        }
                    });
                break;

            case "MonitorWait":
                MonitorWait(m);
                break;

            case "AcrossCollection":
                OneAfterTheOther(
                    () => Nest(m.First, m.Second),
                    () =>
                    {
                        for (var i = 0; i < 3; i++)
                        {
                            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
                        }

                        Nest(m.Second, m.First);
                    });
                break;

            case "TimeLimitOfTheFirstLock":
                // Only the second request matters
                OneAfterTheOther(
                    () => Nest(m.First, m.Second),
                    () =>
                    {
                        if (Monitor.TryEnter(m.Second, LongTime))
                        {
                            Nest(m.First);
                            Monitor.Exit(m.Second);
                        }
                    });
                break;

            case "Tasks":
                await OnlyOrderedByTheLock(m);
                break;

            default:
                throw new ArgumentException("Unknown scenario", nameof(scenario));
        }

        return 0;
    }

    public static async Task<int> Ordered(string? scenario)
    {
        var m = new Monitors();
        switch (scenario)
        {
            case "SameOrder":
                OneAfterTheOther(() => Nest(m.First, m.Second, m.Third), () => Nest(m.First, m.Third), () => Nest(m.First, m.Second, m.Third));
                break;

            case "SingleThread":
                Nest(m.First, m.Second);
                Nest(m.Second, m.First);
                break;

            case "GuardedByAnotherLock":
                OneAfterTheOther(() => Nest(m.Third, m.First, m.Second), () => Nest(m.Third, m.Second, m.First));
                break;

            case "TryEnter":
                OneAfterTheOther(
                    () => Nest(m.First, m.Second),
                    () =>
                    {
                        lock (m.Second)
                        {
                            if (Monitor.TryEnter(m.First))
                            {
                                Monitor.Exit(m.First);
                            }
                        }
                    });
                break;

            case "TimeLimit":
                OneAfterTheOther(
                    () => Nest(m.First, m.Second),
                    () =>
                    {
                        lock (m.Second)
                        {
                            if (Monitor.TryEnter(m.First, LongTime))
                            {
                                Monitor.Exit(m.First);
                            }
                        }
                    });
                break;

            case "LockTimeLimit":
                LockTimeLimit();
                break;

            case "ReadLocks":
                ReadLocks();
                break;

            case "Reentrant":
                OneAfterTheOther(
                    () => Nest(m.First, m.Second),
                    () =>
                    {
                        lock (m.First)
                        {
                            Nest(m.Second, m.First);
                        }
                    });
                break;

            case "AfterJoin":
                OneThread(() => Nest(m.First, m.Second));
                OneThread(() => Nest(m.Second, m.First));
                break;

            case "AfterAwait":
                await Task.Run(() => Nest(m.First, m.Second));
                await Task.Run(() => Nest(m.Second, m.First));
                break;

            case "AfterPulse":
                AfterPulse(m);
                break;

            case "SignalSemaphore":
                SignalSemaphore(m);
                break;

            case "SemaphoreReleasedByAnotherThread":
                SemaphoreReleasedByAnotherThread(m);
                break;

            case "SynchronizedInTurn":
                SynchronizedInTurn(m);
                break;

            case "AsyncLockOrder":
                await AsyncLockOrder();
                break;

            case "NewLocks":
                NewLocks();
                break;

            case "SlowOwner":
                SlowOwner(m);
                break;

            case "SlowTask":
                SlowTask(m);
                break;

            default:
                throw new ArgumentException("Unknown scenario", nameof(scenario));
        }

        return 0;
    }

    /// <summary>The threads block each other for ever. The main thread ends the program after the report.</summary>
    public static int Actual(string? scenario)
    {
        var m = new Monitors();
        switch (scenario)
        {
            case "TwoLocks":
                Block(Together((m.First, m.Second), (m.Second, m.First)));
                break;

            case "ThreeLocks":
                Block(Together((m.First, m.Second), (m.Second, m.Third), (m.Third, m.First)));
                break;

            case "Lock":
            case "Mutex":
            case "WriteLock":
                var pair = CreatePair(scenario);
                var both = new Barrier(2);
                Block(
                    () =>
                    {
                        pair.EnterFirst();
                        both.SignalAndWait();
                        pair.EnterSecond();
                    },
                    () =>
                    {
                        pair.EnterSecond();
                        both.SignalAndWait();
                        pair.EnterFirst();
                    });
                break;

            case "Task":
                BlockOnTask(m, task => task.Wait());
                break;

            case "TaskResult":
                BlockOnTask(m, task => _ = task.Result);
                break;

            case "AfterException":
                AfterException();
                break;

            case "ForEver":
                // The command must stop the program
                Block(Together((m.First, m.Second), (m.Second, m.First)));
                Thread.Sleep(Timeout.Infinite);
                break;

            case "Join":
                Block(() =>
                {
                    var thread = new Thread(() => Nest(m.First)) { IsBackground = true };
                    lock (m.First)
                    {
                        thread.Start();
                        thread.Join();
                    }
                });
                break;

            default:
                throw new ArgumentException("Unknown scenario", nameof(scenario));
        }

        return 0;
    }

    /// <summary>Takes locks one inside the other.</summary>
    private static void Nest(params ReadOnlySpan<object> locks)
    {
        if (!locks.IsEmpty)
        {
            lock (locks[0])
            {
                Nest(locks[1..]);
            }
        }
    }

    /// <summary>Runs each action in its own thread. Only the time separates them, so nothing orders them.</summary>
    private static void OneAfterTheOther(params Action[] actions)
    {
        var threads = actions.Select((action, index) => new Thread(() =>
        {
            Thread.Sleep(index * 300);
            action();
        })).ToArray();
        foreach (var thread in threads)
        {
            thread.Start();
        }
        foreach (var thread in threads)
        {
            thread.Join();
        }
    }

    private static void OneThread(Action action)
    {
        var thread = new Thread(() => action());
        thread.Start();
        thread.Join();
    }

    private static void Block(params Action[] actions)
    {
        foreach (var action in actions)
        {
            new Thread(() => action()) { IsBackground = true }.Start();
        }

        Thread.Sleep(5000);
    }

    private static void BlockOnTask(Monitors m, Action<Task<int>> wait)
    {
        Block(() =>
        {
            lock (m.First)
            {
                // Otherwise, the thread that waits for the task can run it itself
                using var isStarted = new ManualResetEventSlim();
                var task = Task.Run(() =>
                {
                    isStarted.Set();
                    Nest(m.First);
                    return 1;
                });
                isStarted.Wait();
                wait(task);
            }
        });
    }

    private static Action[] Together(params (object First, object Second)[] locks)
    {
        var all = new Barrier(locks.Length);
        return [.. locks.Select(pair => (Action)(() =>
        {
            lock (pair.First)
            {
                all.SignalAndWait();
                lock (pair.Second)
                {
                }
            }
        }))];
    }

    private static Pair CreatePair(string type)
    {
        switch (type)
        {
            case "Lock":
                Lock first = new(), second = new();
                return new(first.Enter, first.Exit, second.Enter, second.Exit);

            case "Mutex":
                Mutex firstMutex = new(), secondMutex = new();
                return new(() => firstMutex.WaitOne(), firstMutex.ReleaseMutex, () => secondMutex.WaitOne(), secondMutex.ReleaseMutex);

            case "Semaphore":
                Semaphore firstSemaphore = new(1, 1), secondSemaphore = new(1, 1);
                return new(() => firstSemaphore.WaitOne(), () => firstSemaphore.Release(), () => secondSemaphore.WaitOne(), () => secondSemaphore.Release());

            case "SemaphoreSlim":
                SemaphoreSlim firstSlim = new(1), secondSlim = new(1, 1);
                return new(firstSlim.Wait, () => firstSlim.Release(), secondSlim.Wait, () => secondSlim.Release());

            case "WriteLock":
                ReaderWriterLockSlim firstLock = new(), secondLock = new();
                return new(firstLock.EnterWriteLock, firstLock.ExitWriteLock, secondLock.EnterWriteLock, secondLock.ExitWriteLock);

            case "UpgradeableLock":
                ReaderWriterLockSlim firstReader = new(), secondReader = new();
                return new(firstReader.EnterUpgradeableReadLock, firstReader.ExitUpgradeableReadLock, secondReader.EnterUpgradeableReadLock, secondReader.ExitUpgradeableReadLock);

            default:
                throw new ArgumentException("Unknown type", nameof(type));
        }
    }

    /// <summary>The second thread has both locks in the same order as the first one, but requests the first one again after the wait.</summary>
    private static void MonitorWait(Monitors m)
    {
        OneAfterTheOther(
            () => Nest(m.First, m.Second),
            () =>
            {
                lock (m.First)
                {
                    lock (m.Second)
                    {
                        Monitor.Wait(m.First, 10);
                    }
                }
            });
    }

    /// <summary>The two tasks can run together, but the lock that they both use makes one follow the other.</summary>
    private static async Task OnlyOrderedByTheLock(Monitors m)
    {
        var first = Task.Run(() => Nest(m.First, m.Second));
        var second = Task.Run(() =>
        {
            Thread.Sleep(300);
            Nest(m.Second, m.First);
        });
        await Task.WhenAll(first, second);
    }

    private static void LockTimeLimit()
    {
        Lock first = new(), second = new();
        ReaderWriterLockSlim firstLock = new(), secondLock = new();
        OneAfterTheOther(
            () =>
            {
                lock (first)
                {
                    lock (second)
                    {
                    }
                }

                firstLock.EnterWriteLock();
                secondLock.EnterWriteLock();
                secondLock.ExitWriteLock();
                firstLock.ExitWriteLock();
            },
            () =>
            {
                lock (second)
                {
                    if (first.TryEnter(LongTime))
                    {
                        first.Exit();
                    }
                }

                secondLock.EnterWriteLock();
                if (firstLock.TryEnterWriteLock(LongTime))
                {
                    firstLock.ExitWriteLock();
                }

                secondLock.ExitWriteLock();
            });
    }

    private static void ReadLocks()
    {
        ReaderWriterLockSlim first = new(), second = new();
        OneAfterTheOther(() => Read(first, second), () => Read(second, first));

        static void Read(ReaderWriterLockSlim outer, ReaderWriterLockSlim inner)
        {
            outer.EnterReadLock();
            inner.EnterReadLock();
            inner.ExitReadLock();
            outer.ExitReadLock();
        }
    }

    /// <summary>The second thread starts only when the first one is finished.</summary>
    private static void AfterPulse(Monitors m)
    {
        var isFinished = false;
        var first = new Thread(() =>
        {
            Nest(m.First, m.Second);
            lock (m.Third)
            {
                isFinished = true;
                Monitor.PulseAll(m.Third);
            }
        });
        lock (m.Third)
        {
            first.Start();
            while (!isFinished)
            {
                Monitor.Wait(m.Third);
            }
        }

        Nest(m.Second, m.First);
        first.Join();
    }

    /// <summary>A thread takes the semaphore, and another one releases it: it is not a lock.</summary>
    private static void SignalSemaphore(Monitors m)
    {
        var semaphore = new SemaphoreSlim(1);
        semaphore.Wait();
        OneAfterTheOther(
            () => semaphore.Release(),
            () =>
            {
                semaphore.Wait();
                Nest(m.First);
            },
            () => semaphore.Release(),
            () =>
            {
                lock (m.First)
                {
                    semaphore.Wait();
                }
            });
    }

    /// <summary>The semaphore was used as a lock before. This happens when the code continues on another thread after an <c>await</c>.</summary>
    private static void SemaphoreReleasedByAnotherThread(Monitors m)
    {
        var semaphore = new SemaphoreSlim(1);
        OneAfterTheOther(
            () =>
            {
                semaphore.Wait();
                semaphore.Release();
                semaphore.Wait();
                Thread.Sleep(600);
                Nest(m.First);
            },
            () => semaphore.Release(),
            () =>
            {
                Thread.Sleep(300);
                lock (m.First)
                {
                    semaphore.Wait();
                    semaphore.Release();
                }
            });
    }

    /// <summary>The synchronized methods are finished when the other locks are taken.</summary>
    private static void SynchronizedInTurn(Monitors m)
    {
        var shared = new Synchronized(other: null);
        OneAfterTheOther(
            () =>
            {
                shared.Call();
                Synchronized.CallStatic();
                try
                {
                    shared.Throw();
                }
                catch (InvalidOperationException)
                {
                    // Planted
                }

                Nest(m.First);
            },
            () =>
            {
                lock (m.First)
                {
                    shared.Call();
                    Synchronized.CallStatic();
                }
            });
    }

    /// <summary>An exception leaves the synchronized method of the first thread, and the second thread then takes the same lock.</summary>
    private static void AfterException()
    {
        var shared = new Synchronized(other: null);
        var other = new Synchronized(other: null);
        Block(
            () =>
            {
                try
                {
                    shared.Throw();
                }
                catch (InvalidOperationException)
                {
                    Thread.Sleep(600);
                }

                lock (other)
                {
                    Thread.Sleep(600);
                    lock (shared)
                    {
                    }
                }
            },
            () =>
            {
                Thread.Sleep(300);
                lock (shared)
                {
                    Thread.Sleep(600);
                    lock (other)
                    {
                    }
                }
            });
    }

    private static async Task AsyncLockOrder()
    {
        SemaphoreSlim first = new(1), second = new(1);
        var task = Task.Run(() => TakeAsync(first, second));
        await Task.Delay(300);
        await Task.WhenAll(task, Task.Run(() => TakeAsync(second, first)));

        static async Task TakeAsync(SemaphoreSlim outer, SemaphoreSlim inner)
        {
            await outer.WaitAsync();
            await inner.WaitAsync();
            await Task.Yield();
            inner.Release();
            outer.Release();
        }
    }

    /// <summary>Each thread creates its own locks. The memory of the old ones is used again.</summary>
    private static void NewLocks()
    {
        OneAfterTheOther(() => Run(isReversed: false), () => Run(isReversed: true));

        static void Run(bool isReversed)
        {
            for (var i = 0; i < 20_000; i++)
            {
                var m = new Monitors();
                if (isReversed)
                {
                    Nest(m.Second, m.First);
                }
                else
                {
                    Nest(m.First, m.Second);
                }
            }
        }
    }

    /// <summary>A thread waits for a lock longer than the time after which a deadlock is reported.</summary>
    private static void SlowOwner(Monitors m)
    {
        OneAfterTheOther(
            () =>
            {
                lock (m.First)
                {
                    Thread.Sleep(4000);
                }
            },
            () => Nest(m.Second, m.First),
            () => Nest(m.Second));
    }

    /// <summary>The task takes a lock that the thread that waits for it does not have anymore.</summary>
    private static void SlowTask(Monitors m)
    {
        lock (m.Second)
        {
            Nest(m.First);
            Task.Run(() =>
            {
                Nest(m.First);
                Thread.Sleep(4000);
                Nest(m.First);
            }).Wait();
        }
    }
}
