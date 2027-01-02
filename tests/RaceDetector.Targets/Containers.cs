#pragma warning disable CA1859 // The interfaces are tested too
#pragma warning disable RS0030 // The old collections are tested too
using System.Collections;
using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Text;

namespace RaceDetector.Targets;

/// <summary>The ordinary collections of .NET, which are not made for several threads.</summary>
internal static class Containers
{
    /// <summary>A collection, with something that changes it and something that reads it.</summary>
    private sealed record Container(Action Write, Action Read);

    private static readonly string[] Names =
    [
        "List", "Dictionary", "HashSet", "Queue", "Stack", "SortedDictionary",
        "SortedSet", "SortedList", "LinkedList", "PriorityQueue", "OrderedDictionary", "Collection",
        "ArrayList", "BitArray", "StringBuilder", "Interpolation", "ForEach", "Keys",
        "Linq", "LinqOfSpan", "Interface", "CreatedByDotNet", "Inherited", "AlternateLookup",
        "Span",
    ];

    private static Container Create(string? name)
    {
        switch (name)
        {
            case "List":
                var list = new List<int> { 1 };
                return new(() => list.Add(2), () => _ = list[0]);

            case "Dictionary":
                var dictionary = new Dictionary<string, int> { ["a"] = 1 };
                return new(() => dictionary["b"] = 2, () => dictionary.TryGetValue("a", out _));

            case "HashSet":
                var set = new HashSet<int> { 1 };
                return new(() => set.Add(2), () => set.Contains(1));

            case "Queue":
                var queue = new Queue<int>([1, 2, 3]);
                return new(() => queue.Dequeue(), () => queue.Peek());

            case "Stack":
                var stack = new Stack<int>([1, 2, 3]);
                return new(() => stack.Pop(), () => stack.Peek());

            case "SortedDictionary":
                var sorted = new SortedDictionary<int, int> { [1] = 1 };
                return new(() => sorted[2] = 2, () => sorted.ContainsKey(1));

            case "SortedSet":
                var sortedSet = new SortedSet<int> { 1 };
                return new(() => sortedSet.Add(2), () => sortedSet.Contains(1));

            case "SortedList":
                var sortedList = new SortedList<int, int> { [1] = 1 };
                return new(() => sortedList[2] = 2, () => sortedList.ContainsKey(1));

            case "LinkedList":
                var linked = new LinkedList<int>([1]);
                return new(() => linked.AddLast(2), () => linked.Contains(1));

            case "PriorityQueue":
                var priorities = new PriorityQueue<int, int>([(1, 1)]);
                return new(() => priorities.Enqueue(2, 2), () => priorities.Peek());

            case "OrderedDictionary":
                var ordered = new OrderedDictionary<int, int> { [1] = 1 };
                return new(() => ordered[2] = 2, () => ordered.ContainsKey(1));

            case "Collection":
                var collection = new Collection<int> { 1 };
                return new(() => collection.Add(2), () => _ = collection.Count);

            case "ArrayList":
                var arrayList = new ArrayList { 1 };
                return new(() => arrayList.Add(2), () => _ = arrayList[0]);

            case "BitArray":
                var bits = new BitArray(8);
                return new(() => bits[1] = true, () => _ = bits[0]);

            case "StringBuilder":
                var builder = new StringBuilder("a");
                return new(() => builder.Append('b'), () => _ = builder.ToString());

            // The same collections, used in another way
            case "Interpolation":
                var text = new StringBuilder("a");
                return new(() => text.Append($"{text.MaxCapacity}"), () => _ = text.Length);

            case "ForEach":
                var items = new List<int> { 1 };
                return new(() => items.Add(2), () =>
                {
                    foreach (var item in items)
                    {
                        _ = item;
                    }
                });

            case "Keys":
                var map = new Dictionary<int, int> { [1] = 1 };
                var keys = map.Keys;
                return new(() => map[2] = 2, () =>
                {
                    foreach (var key in keys)
                    {
                        _ = key;
                    }
                });

            case "Linq":
                var numbers = new List<int> { 1 };
                return new(() => numbers.Add(2), () => _ = numbers.Where(number => number > 0).Sum());

            case "LinqOfSpan":
                var values = new List<int> { 1 };
                return new(() => values.Add(2), () => _ = values.Sum());

            case "Interface":
                IList<int> view = new List<int> { 1 };
                return new(() => view.Add(2), () => _ = view.Count);

            case "CreatedByDotNet":
                var created = Enumerable.Range(0, 3).ToList();
                return new(() => created.Add(2), () => _ = created.Count);

            case "Inherited":
                var inherited = new Inherited { "a" };
                return new(() => inherited.Add("b"), () => inherited.Contains("a"));

            case "AlternateLookup":
                var lookup = new Dictionary<string, int> { ["a"] = 1 }.GetAlternateLookup<ReadOnlySpan<char>>();
                return new(() => lookup.Dictionary["b"] = 2, () => lookup.ContainsKey("a"));

            case "Span":
                var content = new List<int> { 1 };
                return new(() => content.Add(2), () => _ = CollectionsMarshal.AsSpan(content).Length);

            default:
                throw new ArgumentException("Unknown collection", nameof(name));
        }
    }

    private sealed class Inherited : List<string>;

    /// <summary>Runs something with a collection, or with each of them in the same process.</summary>
    private static int ForEach(string? name, Action<Container> action)
    {
        foreach (var current in name is null ? Names : [name])
        {
            action(Create(current));
        }

        return 0;
    }

    public static int TwoWrites(string? name) => ForEach(name, container => Unordered.Run(container.Write, container.Write));

    public static int ReadAfterWrite(string? name) => ForEach(name, container => Unordered.Run(container.Write, container.Read));

    public static int WriteAfterRead(string? name) => ForEach(name, container => Unordered.Run(container.Read, container.Write));

    /// <summary>A correct program: everyone only reads.</summary>
    public static int OnlyReads(string? name) => ForEach(name, container => Unordered.Run(container.Read, container.Read));

    /// <summary>A correct program: a lock around each use.</summary>
    public static int Locked(string? name) => ForEach(name, container =>
    {
        void Use()
        {
            lock (container)
            {
                container.Write();
                container.Read();
            }
        }

        Unordered.Run(Use, Use);
    });

    private sealed class Holder
    {
        public List<int>? Items;
        public volatile List<int>? Current;
    }

    public static int OrderedUse(string? scenario)
    {
        var holder = new Holder();
        switch (scenario)
        {
            // The content is visible to who finds the reference
            case "Published":
                Unordered.Run(() => holder.Items = [1, 2], () => _ = holder.Items!.Count);
                break;

            case "CopyOnWrite":
                holder.Current = [1];
                Unordered.Run(() => holder.Current = [.. holder.Current!, 2], () => _ = holder.Current!.Count, () => holder.Current = [.. holder.Current!, 3]);
                break;

            case "OwnCollections":
                Unordered.Run(UseOwnCollections, UseOwnCollections);
                break;

            case "Synchronized":
                var synchronized = ArrayList.Synchronized([]);
                Unordered.Run(() => synchronized.Add(1), () => synchronized.Add(2), () => _ = synchronized.Count);
                break;

            case "AfterCollection":
                for (var i = 0; i < 10; i++)
                {
                    Unordered.Run(UseOwnCollections);
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
                }

                break;

            case "InsideDotNet":
                // .NET keeps a StringBuilder for each thread, which all its work items use
                Unordered.Run(DescribeException, DescribeException);
                break;

            case "ThreadStatic":
                Unordered.Run(() => (s_items ??= []).Add(1), () => (s_items ??= []).Add(1));
                break;

            default:
                throw new ArgumentException("Unknown scenario", nameof(scenario));
        }

        return 0;
    }

    [ThreadStatic]
    private static List<int>? s_items;

    private static void DescribeException()
    {
        try
        {
            throw new InvalidOperationException("Expected");
        }
        catch (InvalidOperationException exception)
        {
            _ = exception.ToString();
        }
    }

    private static void UseOwnCollections()
    {
        for (var i = 0; i < 1000; i++)
        {
            var list = new List<int> { 1, 2 };
            list.Sort();
            _ = new Dictionary<int, int> { [1] = list.Count }.Values.Sum();
            _ = new StringBuilder().Append(i).ToString();
        }
    }

    /// <summary>A race between two accesses separated by a collection that moves the list.</summary>
    public static int RaceAcrossCollection()
    {
        for (var i = 0; i < 100; i++)
        {
            _ = new byte[1000];
        }

        var list = new List<int>();
        for (var i = 0; i < 2; i++)
        {
            Unordered.Run(() => list.Add(1));
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        }

        return 0;
    }
}
