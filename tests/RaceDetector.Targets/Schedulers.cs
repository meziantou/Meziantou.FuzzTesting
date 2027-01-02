using System.Collections.Concurrent;
using System.Collections.Immutable;

namespace RaceDetector.Targets;

/// <summary>Tasks that a scheduler runs one after the other, and the collections that .NET keeps for a thread.</summary>
internal static class Schedulers
{
    private const int Count = 50;

    private sealed class Counter
    {
        public int Value;
    }

    /// <summary>Runs all its tasks on one thread.</summary>
    private sealed class OneThread : TaskScheduler, IDisposable
    {
        private readonly BlockingCollection<Task> _tasks = [];
        private readonly Thread _thread;
        private readonly bool _canInline;

        public OneThread(bool canInline = false)
        {
            _canInline = canInline;
            _thread = new Thread(() =>
            {
                foreach (var task in _tasks.GetConsumingEnumerable())
                {
                    TryExecuteTask(task);
                }
            });
            _thread.Start();
        }

        public void Dispose()
        {
            _tasks.CompleteAdding();
            _thread.Join();
            _tasks.Dispose();
        }

        protected override void QueueTask(Task task) => _tasks.Add(task);

        protected override bool TryExecuteTaskInline(Task task, bool taskWasPreviouslyQueued) => _canInline && Thread.CurrentThread == _thread && TryExecuteTask(task);

        protected override IEnumerable<Task> GetScheduledTasks() => _tasks;
    }

    /// <summary>Runs what it receives on one thread, like the one of a user interface.</summary>
    private sealed class OneThreadContext : SynchronizationContext, IDisposable
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _callbacks = [];
        private readonly Thread _thread;

        public OneThreadContext()
        {
            _thread = new Thread(() =>
            {
                SetSynchronizationContext(this);
                foreach (var (callback, state) in _callbacks.GetConsumingEnumerable())
                {
                    callback(state);
                }
            });
            _thread.Start();
        }

        public void Dispose()
        {
            _callbacks.CompleteAdding();
            _thread.Join();
            _callbacks.Dispose();
        }

        public override void Post(SendOrPostCallback d, object? state) => _callbacks.Add((d, state));
    }

    public static async Task<int> Ordered(string? scenario)
    {
        var c = new Counter();
        switch (scenario)
        {
            case "OneThread":
                using (var scheduler = new OneThread())
                {
                    await StartAll(scheduler, () => c.Value++);
                }

                break;

            case "Await":
                using (var scheduler = new OneThread())
                {
                    await Task.WhenAll(Enumerable.Range(0, Count).Select(_ => Task.Factory.StartNew(
                        async () =>
                        {
                            c.Value++;
                            await Task.Yield();
                            c.Value++;
                        },
                        CancellationToken.None,
                        TaskCreationOptions.None,
                        scheduler).Unwrap()));
                }

                break;

            // The task runs in the one that waits for it
            case "Inline":
                using (var scheduler = new OneThread(canInline: true))
                {
                    await StartAll(scheduler, () =>
                    {
                        c.Value++;
                        Task.Factory.StartNew(() => c.Value++, CancellationToken.None, TaskCreationOptions.None, scheduler).Wait();
                        c.Value++;
                    });
                }

                break;

            case "Exception":
                using (var scheduler = new OneThread())
                {
                    await StartAll(scheduler, () =>
                    {
                        c.Value++;
                        throw new InvalidOperationException();
                    }).ContinueWith(task => task.Exception, TaskScheduler.Default);
                }

                break;

            case "Exclusive":
                await StartAll(new ConcurrentExclusiveSchedulerPair().ExclusiveScheduler, () => c.Value++);
                break;

            case "ConcurrentThenExclusive":
                var pair = new ConcurrentExclusiveSchedulerPair();
                var values = new int[Count];
                await Task.WhenAll(
                    StartAll(pair.ConcurrentScheduler, () => Volatile.Write(ref values[0], c.Value)),
                    StartAll(pair.ExclusiveScheduler, () => c.Value++));
                break;

            case "SynchronizationContext":
                using (var context = new OneThreadContext())
                {
                    var found = new TaskCompletionSource<TaskScheduler>(TaskCreationOptions.RunContinuationsAsynchronously);
                    context.Post(_ => found.SetResult(TaskScheduler.FromCurrentSynchronizationContext()), state: null);
                    await StartAll(await found.Task, () => c.Value++);
                }

                break;

            // System.Collections.Immutable keeps a Stack for each thread
            case "ImmutableCollection":
                var list = ImmutableList.CreateRange(Enumerable.Range(0, Count));
                await Task.WhenAll(Enumerable.Range(0, Count * 4).Select(index => Task.Run(() =>
                {
                    if (index % 2 == 0)
                    {
                        var copy = new List<int>();
                        copy.AddRange(list);
                        return copy.Count;
                    }

                    var array = new int[Count];
                    list.CopyTo(array, 0);
                    return array[0];
                })));
                break;

            case "ImmutableCollectionInterface":
                ICollection<int>[] collections = [ImmutableList.CreateRange(Enumerable.Range(0, Count))];
                await Task.WhenAll(Enumerable.Range(0, Count * 4).Select(_ => Task.Run(() => collections[0].CopyTo(new int[Count], 0))));
                break;

            default:
                throw new ArgumentException("Unknown scenario", nameof(scenario));
        }

        return 0;
    }

    public static int Racy(string? scenario)
    {
        var c = new Counter();
        using var signal = new Unordered();
        switch (scenario)
        {
            // The starter continues without waiting
            case "Starter":
                using (var scheduler = new OneThread())
                {
                    _ = Task.Factory.StartNew(() => { c.Value++; signal.Signal(); }, CancellationToken.None, TaskCreationOptions.None, scheduler);
                    c.Value++;
                    signal.Wait();
                }

                break;

            case "TwoSchedulers":
                using (var first = new OneThread())
                using (var second = new OneThread())
                {
                    Start(first);
                    signal.Wait(1);
                    Start(second);
                    signal.Wait(2);
                }

                break;

            case "OutsideOfTheScheduler":
                Start(new ConcurrentExclusiveSchedulerPair().ExclusiveScheduler);
                signal.Wait(1);
                Start(TaskScheduler.Default);
                signal.Wait(2);
                break;

            // Each task keeps its thread, so they can't run one after the other
            case "Concurrent":
                var pair = new ConcurrentExclusiveSchedulerPair(TaskScheduler.Default, maxConcurrencyLevel: 2);
                for (var i = 0; i < 2; i++)
                {
                    var index = i;
                    _ = Task.Factory.StartNew(
                        () =>
                        {
                            signal.Wait(index);
                            c.Value++;
                            signal.Signal();
                            signal.Wait(2);
                        },
                        CancellationToken.None,
                        TaskCreationOptions.None,
                        pair.ConcurrentScheduler);
                }

                signal.Wait(2);
                break;

            // A collection of the program, which System.Collections.Immutable reads
            case "ImmutableCollection":
                var list = new List<int> { 1 };
                _ = Task.Run(() => { list.Add(2); signal.Signal(); });
                signal.Wait(1);
                _ = Task.Run(() => { _ = ImmutableList.CreateRange(list); signal.Signal(); });
                signal.Wait(2);
                break;

            default:
                throw new ArgumentException("Unknown scenario", nameof(scenario));
        }

        return 0;

        void Start(TaskScheduler scheduler) => _ = Task.Factory.StartNew(() => { c.Value++; signal.Signal(); }, CancellationToken.None, TaskCreationOptions.None, scheduler);
    }

    private static Task StartAll(TaskScheduler scheduler, Action action) =>
        Task.WhenAll(Enumerable.Range(0, Count).Select(_ => Task.Factory.StartNew(action, CancellationToken.None, TaskCreationOptions.None, scheduler)));
}
