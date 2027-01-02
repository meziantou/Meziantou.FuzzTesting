using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Threading.Channels;
using System.Threading.Tasks.Sources;

namespace RaceDetector.Targets;

/// <summary>The types of .NET that order threads, and are built on the locks and the atomic operations.</summary>
internal static class Synchronization
{
    private sealed class Data
    {
        public int Value;
        public Data? Cached;
    }

    private sealed class Completion
    {
        public ManualResetValueTaskSourceCore<int> Core;
    }

    public static async Task<int> Ordered(string? scenario)
    {
        var data = new Data();
        switch (scenario)
        {
            case "SemaphoreSlim":
                using (var semaphore = new SemaphoreSlim(1))
                {
                    await RunTogether(() => { semaphore.Wait(); data.Value++; semaphore.Release(); });
                }

                break;

            case "SemaphoreSlimAsync":
                using (var semaphore = new SemaphoreSlim(1))
                {
                    await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(async () =>
                    {
                        for (var i = 0; i < 20; i++)
                        {
                            await semaphore.WaitAsync();
                            data.Value++;
                            semaphore.Release();
                        }
                    })));
                }

                break;

            case "Monitor":
                var isReady = false;
                var waiter = Task.Run(() =>
                {
                    lock (data)
                    {
                        while (!isReady)
                        {
                            Monitor.Wait(data);
                        }
                    }

                    data.Value++;
                });
                data.Value++;
                lock (data)
                {
                    isReady = true;
                    Monitor.PulseAll(data);
                }

                await waiter;
                break;

            case "Barrier":
                var parts = new int[2];
                using (var barrier = new Barrier(2))
                {
                    void Exchange(int index)
                    {
                        for (var i = 0; i < 20; i++)
                        {
                            parts[index]++;
                            barrier.SignalAndWait();
                            _ = parts[1 - index];
                            barrier.SignalAndWait();
                        }
                    }

                    await Task.WhenAll(StartThread(() => Exchange(0)), StartThread(() => Exchange(1)));
                }

                break;

            case "BarrierAction":
                using (var barrier = new Barrier(2, _ => data.Value++))
                {
                    await RunTogether(() => { barrier.SignalAndWait(); _ = data.Value; barrier.SignalAndWait(); }, threads: 2);
                }

                break;

            case "CountdownEvent":
                using (var countdown = new CountdownEvent(2))
                {
                    var other = new Data();
                    Start(() => { data.Value++; countdown.Signal(); });
                    Start(() => { other.Value++; countdown.Signal(); });
                    countdown.Wait();
                    data.Value++;
                    other.Value++;
                }

                break;

            case "ReaderWriterLockSlim":
                using (var gate = new ReaderWriterLockSlim())
                {
                    await RunTogether(() =>
                    {
                        gate.EnterWriteLock();
                        data.Value++;
                        gate.ExitWriteLock();
                        gate.EnterReadLock();
                        _ = data.Value;
                        gate.ExitReadLock();
                        gate.EnterUpgradeableReadLock();
                        _ = data.Value;
                        gate.EnterWriteLock();
                        data.Value++;
                        gate.ExitWriteLock();
                        gate.ExitUpgradeableReadLock();
                    });
                }

                break;

            case "ReaderWriterLock":
                var old = new ReaderWriterLock();
                await RunTogether(() =>
                {
                    old.AcquireWriterLock(Timeout.Infinite);
                    data.Value++;
                    old.ReleaseWriterLock();
                    old.AcquireReaderLock(Timeout.Infinite);
                    _ = data.Value;
                    var cookie = old.UpgradeToWriterLock(Timeout.Infinite);
                    data.Value++;
                    old.DowngradeFromWriterLock(ref cookie);
                    _ = data.Value;
                    old.ReleaseReaderLock();
                });
                break;

            case "WriterAfterReader":
                using (var gate = new ReaderWriterLockSlim())
                {
                    Unordered.Run(
                        () => { gate.EnterReadLock(); _ = data.Value; gate.ExitReadLock(); },
                        () => { gate.EnterWriteLock(); data.Value++; gate.ExitWriteLock(); });
                }

                break;

            case "WriterAfterUpgradeableReader":
                using (var gate = new ReaderWriterLockSlim())
                {
                    Unordered.Run(
                        () => { gate.EnterUpgradeableReadLock(); _ = data.Value; gate.ExitUpgradeableReadLock(); },
                        () => { gate.EnterWriteLock(); data.Value++; gate.ExitWriteLock(); });
                }

                break;

            case "OnlyUpgradeableReaders":
                using (var gate = new ReaderWriterLockSlim())
                {
                    void Increment()
                    {
                        gate.EnterUpgradeableReadLock();
                        data.Value++;
                        gate.ExitUpgradeableReadLock();
                    }

                    Unordered.Run(Increment, Increment);
                }

                break;

            case "OldWriterAfterReader":
                var oldRead = new ReaderWriterLock();
                Unordered.Run(
                    () => { oldRead.AcquireReaderLock(Timeout.Infinite); _ = data.Value; oldRead.ReleaseReaderLock(); },
                    () => { oldRead.AcquireWriterLock(Timeout.Infinite); data.Value++; oldRead.ReleaseWriterLock(); });
                break;

            case "OldWriterReleasedAsReader":
                var oldWrite = new ReaderWriterLock();
                Unordered.Run(
                    () => { oldWrite.AcquireWriterLock(Timeout.Infinite); data.Value++; oldWrite.ReleaseReaderLock(); },
                    () => { oldWrite.AcquireReaderLock(Timeout.Infinite); _ = data.Value; oldWrite.ReleaseReaderLock(); });
                break;

            case "OldLockRestored":
                var oldRestored = new ReaderWriterLock();
                using (var turns = new Unordered())
                {
                    // The second thread writes while the first one doesn't have the lock
                    await Task.WhenAll(
                        StartThread(() =>
                        {
                            oldRestored.AcquireWriterLock(Timeout.Infinite);
                            data.Value++;
                            var released = oldRestored.ReleaseLock();
                            turns.Signal();
                            turns.Wait(2);
                            oldRestored.RestoreLock(ref released);
                            data.Value++;
                            oldRestored.ReleaseLock();
                        }),
                        StartThread(() =>
                        {
                            turns.Wait();
                            oldRestored.AcquireWriterLock(Timeout.Infinite);
                            data.Value++;
                            oldRestored.ReleaseWriterLock();
                            turns.Signal();
                        }));
                }

                break;

            case "SpinLock":
                var spin = new SpinLock(enableThreadOwnerTracking: false);
                await RunTogether(() =>
                {
                    var taken = false;
                    spin.Enter(ref taken);
                    data.Value++;
                    spin.Exit();
                });
                break;

            case "UnboundedChannel":
                await Produce(Channel.CreateUnbounded<Data>());
                break;

            case "BoundedChannel":
                await Produce(Channel.CreateBounded<Data>(1));
                break;

            case "SingleReaderChannel":
                await Produce(Channel.CreateUnbounded<Data>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true }));
                break;

            case "ConcurrentQueue":
                var queue = new ConcurrentQueue<Data>();
                Share(queue.Enqueue, () => queue.TryDequeue(out var item) ? item : null);
                break;

            case "ConcurrentStack":
                var stack = new ConcurrentStack<Data>();
                Share(stack.Push, () => stack.TryPop(out var item) ? item : null);
                break;

            case "ConcurrentBag":
                var bag = new ConcurrentBag<Data>();
                Share(bag.Add, () => bag.TryTake(out var item) ? item : null);
                break;

            case "ConcurrentDictionary":
                var dictionary = new ConcurrentDictionary<int, Data>();
                Share(item => dictionary[1] = item, () => dictionary.TryGetValue(1, out var item) ? item : null);
                break;

            case "ConcurrentDictionaryOtherData":
                var flags = new ConcurrentDictionary<int, int>();
                Unordered.Run(() => { data.Value++; flags[1] = 1; }, () => { if (flags.ContainsKey(1)) { data.Value++; } });
                break;

            case "BlockingCollection":
                using (var collection = new BlockingCollection<Data>(1))
                {
                    var consumer = Task.Run(() =>
                    {
                        foreach (var item in collection.GetConsumingEnumerable())
                        {
                            item.Value++;
                        }
                    });
                    for (var i = 0; i < 20; i++)
                    {
                        collection.Add(new Data { Value = 1 });
                    }

                    collection.CompleteAdding();
                    await consumer;
                }

                break;

            case "Lazy":
                var lazy = new Lazy<Data>(() => { data.Value++; return data; });
                Unordered.Run(() => _ = lazy.Value, () => _ = lazy.Value.Value);
                break;

            case "LazyPublicationOnly":
                var published = new Lazy<Data>(() => new Data { Value = 1 }, LazyThreadSafetyMode.PublicationOnly);
                Unordered.Run(() => _ = published.Value, () => _ = published.Value.Value);
                break;

            case "LazyInitializer":
                Unordered.Run(
                    () => LazyInitializer.EnsureInitialized(ref data.Cached, () => new Data { Value = 1 }),
                    () => _ = LazyInitializer.EnsureInitialized(ref data.Cached, () => new Data { Value = 1 }).Value);
                break;

            case "CancellationToken":
                using (var source = new CancellationTokenSource())
                {
                    Unordered.Run(
                        () => { data.Value++; source.Token.Register(() => data.Value++); },
                        source.Cancel);
                }

                break;

            case "CancellationRequested":
                using (var source = new CancellationTokenSource())
                {
                    Unordered.Run(
                        () => { data.Value++; source.Cancel(); },
                        () => { if (source.IsCancellationRequested) { data.Value++; } });
                }

                break;

            case "TaskCompletionSource":
                var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                Start(() => { data.Value++; completion.SetResult(); });
                await completion.Task;
                data.Value++;
                break;

            case "WhenAny":
                var first = Task.Run(() => data.Value++);
                await await Task.WhenAny(first, new TaskCompletionSource<int>().Task);
                data.Value++;
                break;

            case "ParallelForEachAsync":
                await Parallel.ForEachAsync(Enumerable.Range(0, 20), (_, _) =>
                {
                    lock (data)
                    {
                        data.Value++;
                    }

                    return default;
                });
                data.Value++;
                break;

            case "AsyncEnumerable":
                await foreach (var item in Enumerate())
                {
                    item.Value++;
                }

                break;

            case "ValueTaskSource":
                // The result is already there when the continuation is added
                var valueSource = new Completion();
                using (var continued = new Unordered())
                {
                    Unordered.Run(
                        () => { data.Value++; valueSource.Core.SetResult(1); },
                        () => valueSource.Core.OnCompleted(
                            _ => { data.Value++; continued.Signal(); },
                            state: null,
                            valueSource.Core.Version,
                            ValueTaskSourceOnCompletedFlags.None));
                    continued.Wait();
                }

                break;

            case "Pipe":
                var pipe = new Pipe();
                var reader = Task.Run(async () =>
                {
                    var result = await pipe.Reader.ReadAsync();
                    data.Value++;
                    pipe.Reader.AdvanceTo(result.Buffer.End);
                });
                data.Value++;
                await pipe.Writer.WriteAsync(new byte[] { 1 });
                await reader;
                break;

            default:
                throw new ArgumentException("Unknown scenario", nameof(scenario));
        }

        return 0;
    }

    public static int Racy(string? scenario)
    {
        var data = new Data();
        using var gate = new ReaderWriterLockSlim();
        var old = new ReaderWriterLock();
        using var source = new CancellationTokenSource();
        var lazy = new Lazy<Data>(() => data);
        var counts = new ConcurrentDictionary<int, int> { [1] = 1, [2] = 2 };
        if (scenario == "WriteUnderUpgradeableLock")
        {
            // It doesn't exclude the readers
            Unordered.Run(
                () => { gate.EnterReadLock(); _ = data.Value; gate.ExitReadLock(); },
                () => { gate.EnterUpgradeableReadLock(); data.Value++; gate.ExitUpgradeableReadLock(); });
            return 0;
        }

        if (scenario == "ReadAfterUpgradeableLock")
        {
            Unordered.Run(
                () => { gate.EnterUpgradeableReadLock(); data.Value++; gate.ExitUpgradeableReadLock(); },
                () => { gate.EnterReadLock(); _ = data.Value; gate.ExitReadLock(); });
            return 0;
        }

        Action increment = scenario switch
        {
            "WriteUnderReadLock" => () => { gate.EnterReadLock(); data.Value++; gate.ExitReadLock(); },
            "WriteUnderOldReadLock" => () => { old.AcquireReaderLock(Timeout.Infinite); data.Value++; old.ReleaseReaderLock(); },
            "AfterWriteLock" => () => { data.Value++; gate.EnterWriteLock(); gate.ExitWriteLock(); data.Value++; },
            "Lazy" => () => lazy.Value.Value++,
            "CancellationToken" => () => { source.Token.ThrowIfCancellationRequested(); data.Value++; source.Token.ThrowIfCancellationRequested(); },
            "ConcurrentDictionary" => () => { _ = counts[1]; data.Value++; _ = counts[2]; },
            "OwnReaderWriterLockSlim" => () => { UseReaderWriterLock(); data.Value++; UseReaderWriterLock(); },
            "OwnChannel" => () => { UseChannel(); data.Value++; UseChannel(); },
            "OwnSemaphoreSlim" => () => { UseSemaphore(); data.Value++; UseSemaphore(); },
            "OwnBlockingCollection" => () => { UseCollection(); data.Value++; UseCollection(); },
            "OwnTasks" => () => { UseTasks(); data.Value++; UseTasks(); },
            _ => throw new ArgumentException("Unknown scenario", nameof(scenario)),
        };
        Unordered.Run(increment, increment);
        return 0;
    }

    private static void UseChannel()
    {
        var channel = Channel.CreateUnbounded<int>();
        channel.Writer.TryWrite(1);
        channel.Reader.TryRead(out _);
    }

    private static void UseReaderWriterLock()
    {
        using var gate = new ReaderWriterLockSlim();
        gate.EnterReadLock();
        gate.ExitReadLock();
        gate.EnterWriteLock();
        gate.ExitWriteLock();
    }

    private static void UseTasks()
    {
        // How the threads of the pool share the work is different each time
        for (var i = 0; i < 20; i++)
        {
            Parallel.For(0, 4, _ => { });
        }
    }

    private static void UseSemaphore()
    {
        using var semaphore = new SemaphoreSlim(1);
        semaphore.Wait();
        semaphore.Release();
    }

    private static void UseCollection()
    {
        using var collection = new BlockingCollection<int> { 1 };
        collection.Take();
    }

    /// <summary>One thread gives an object to another one, and does nothing else with it.</summary>
    private static void Share(Action<Data> add, Func<Data?> take)
        => Unordered.Run(() => add(new Data { Value = 1 }), () => take()!.Value++);

    private static async Task Produce(Channel<Data> channel)
    {
        var consumer = Task.Run(async () =>
        {
            await foreach (var item in channel.Reader.ReadAllAsync())
            {
                item.Value++;
            }
        });
        for (var i = 0; i < 20; i++)
        {
            await channel.Writer.WriteAsync(new Data { Value = 1 });
        }

        channel.Writer.Complete();
        await consumer;
    }

    private static async IAsyncEnumerable<Data> Enumerate()
    {
        var data = new Data();
        for (var i = 0; i < 50; i++)
        {
            await Task.Yield();
            data.Value++;
            yield return data;
        }
    }

    private static Task RunTogether(Action action, int threads = 4)
        => Task.WhenAll(Enumerable.Range(0, threads).Select(_ => StartThread(() =>
        {
            for (var i = 0; i < 20; i++)
            {
                action();
            }
        })));

    private static Task StartThread(Action action) => Task.Factory.StartNew(action, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private static void Start(Action action) => ThreadPool.UnsafeQueueUserWorkItem(_ => action(), state: null);
}
