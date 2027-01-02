using System.Collections.Immutable;
using RaceDetector.Library;

namespace RaceDetector.Targets;

/// <summary>Programs that use a library. The tests choose which of the two is checked.</summary>
internal static class Selection
{
    private sealed class Settings
    {
        public int Value = 1;
    }

    private sealed class OtherSettings
    {
        public int Value = 1;
    }

    private sealed class Counter
    {
        public int Value;
    }

    /// <summary>Correct programs, whatever is checked.</summary>
    public static int Ordered(string? scenario)
    {
        var c = new Counter();
        switch (scenario)
        {
            case "LibraryLock":
                Together(() =>
                {
                    for (var i = 0; i < 100; i++)
                    {
                        LibraryLock.Enter();
                        c.Value++;
                        LibraryLock.Exit();
                    }
                });
                break;

            case "LibrarySingleton":
                Together(() => Check(LibrarySingleton<Settings>.Instance.Value));
                break;

            case "LibraryExplicitSingleton":
                Together(() => Check(LibraryExplicitSingleton<OtherSettings>.Instance.Value));
                break;

            case "Framework":
                // Each thread changes its own collections, and reads the shared ones
                var shared = ImmutableDictionary.CreateRange(Enumerable.Range(0, 100).Select(i => KeyValuePair.Create(i, i)));
                Together(() =>
                {
                    var own = shared;
                    for (var i = 0; i < 100; i++)
                    {
                        own = own.SetItem(i, i + shared[i]).Remove(i + 1);
                    }
                });
                break;

            default:
                throw new ArgumentException("Unknown scenario", nameof(scenario));
        }

        return 0;
    }

    public static int Racy(string? scenario)
    {
        switch (scenario)
        {
            case "InLibrary":
                var counter = new LibraryCounter();
                Unordered.Run(() => counter.Increment(), () => counter.Increment());
                break;

            case "InProgram":
                var c = new Counter();
                Unordered.Run(() => c.Value++, () => c.Value++);
                break;

            case "CalledByLibrary":
                var d = new Counter();
                Unordered.Run(() => LibraryCalls.Run(() => d.Value++), () => LibraryCalls.Run(() => d.Value++));
                break;

            case "AroundCounterOfDotNet":
                // Each lock takes its number from a static counter. The first one runs the static constructor
                _ = new ReaderWriterLock();
                var e = new Counter();
                using (var changed = new Unordered())
                {
                    var first = new Thread(() =>
                    {
                        e.Value++;
                        _ = new ReaderWriterLock();
                        changed.Signal();
                    });
                    var second = new Thread(() =>
                    {
                        changed.Wait();
                        _ = new ReaderWriterLock();
                        e.Value++;
                    });
                    first.Start();
                    second.Start();
                    first.Join();
                    second.Join();
                }

                break;

            case "ListGivenToLibrary":
                var list = new List<int>();
                Unordered.Run(() => list.Add(1), () => LibraryCalls.AddTo(list));
                break;

            default:
                throw new ArgumentException("Unknown scenario", nameof(scenario));
        }

        return 0;
    }

    private static void Together(Action action)
    {
        var threads = Enumerable.Range(0, 4).Select(_ => new Thread(() => action())).ToArray();
        foreach (var thread in threads)
        {
            thread.Start();
        }

        foreach (var thread in threads)
        {
            thread.Join();
        }
    }

    private static void Check(int value)
    {
        if (value != 1)
            throw new InvalidOperationException("The object is not initialized");
    }
}
