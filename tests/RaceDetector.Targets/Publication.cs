using System.Runtime.CompilerServices;

namespace RaceDetector.Targets;

/// <summary>Objects shared through an ordinary reference: their content is visible, but nothing else is.</summary>
internal static class Publication
{
    private sealed class Node
    {
        public int Value;
        public Node? Next;
        public volatile Node? Volatile;
    }

    private sealed class Holder<T>
    {
        public T? Value;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public T? Get() => Value;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void Set(T value) => Value = value;
    }

    private static Node? s_shared;

    /// <summary>A correct use of the content. The reference itself is shared without any order.</summary>
    public static int Ordered(string? scenario)
    {
        var root = new Node();
        var nodes = new Node?[2];
        var holder = new Holder<Node>();
        var arrays = new Holder<int[]>();
        var text = new Holder<string>();
        Action[] actions = scenario switch
        {
            "Field" => [() => root.Next = Create(), () => Use(root.Next!.Value)],
            "StaticField" => [() => s_shared = Create(), () => Use(s_shared!.Value)],
            "Element" => [() => nodes[1] = Create(), () => Use(nodes[1]!.Value)],
            "Generic" => [() => holder.Set(Create()), () => Use(holder.Get()!.Value)],
            "Reference" => [() => Store(ref root.Next, Create()), () => Use(Load(ref root.Next)!.Value)],
            "Nested" => [() => root.Next = new Node { Next = Create() }, () => Use(root.Next!.Next!.Value)],
            "ChangedBeforePublication" => [
                () =>
                {
                    var node = new Node { Next = new Node() };
                    node.Next.Value = 1; // After the reference in `node`, but before the publication
                    root.Next = node;
                },
                () => Use(root.Next!.Next!.Value)],
            "Array" => [() => arrays.Value = [1, 2], () => Use(arrays.Value![1])],
            "CompareExchange" => [() => Interlocked.CompareExchange(ref root.Next, Create(), null), () => Use(root.Next!.Value)],
            "VolatileRead" => [() => root.Next = Create(), () => Use(Volatile.Read(ref root.Next)!.Value)],
            "VolatileField" => [() => root.Volatile = Create(), () => Use(root.Volatile!.Value)],
            "GivenToOther" => [
                () => root.Next = Create(),
                () =>
                {
                    var node = root.Next!;
                    Unordered.Run(() => Use(node.Value));
                }],
            "Collection" => [
                () => root.Next = Create(),
                () =>
                {
                    var node = root.Next!;
                    GC.Collect();
                    Use(node.Value);
                    GC.Collect();
                    Use(node.Value);
                }],
            "EmptyString" => [
                () => text.Value = "",
                () =>
                {
                    Use(text.Value!.Length);
                    GC.Collect(); // The detector checks the size of the objects
                }],
            "ChangedByReader" => [() => root.Next = Create(), () => root.Next!.Value++],
            "MethodAsDelegate" => [UseMethodAsDelegate, UseMethodAsDelegate],
            _ => throw new ArgumentException("Unknown scenario", nameof(scenario)),
        };
        Unordered.Run(actions);
        return 0;
    }

    /// <summary>The compiler keeps the delegate in a static field that it writes without any order.</summary>
    private static void UseMethodAsDelegate() => Use(new[] { 1, 2 }.Count(IsEven));

    private static bool IsEven(int value) => value % 2 == 0;

    public static int Racy(string? scenario)
    {
        var root = new Node();
        var other = new Node();
        var numbers = new Holder<int>();
        var longs = new Holder<long>();
        Action[] actions = scenario switch
        {
            "ChangedAfter" => [
                () =>
                {
                    var node = Create();
                    root.Next = node;
                    node.Value = 2;
                },
                () => Use(root.Next!.Value)],
            "OtherMemory" => [
                () =>
                {
                    other.Value++;
                    root.Next = Create();
                },
                () =>
                {
                    Use(root.Next!.Value);
                    other.Value++;
                }],
            "TwoReaders" => [() => root.Next = Create(), () => root.Next!.Value++, () => root.Next!.Value++],
            "GenericNumber" => [() => numbers.Set(1), () => Use(numbers.Get())],
            "GenericLong" => [() => longs.Set(1), () => Use((int)longs.Get())],
            _ => throw new ArgumentException("Unknown scenario", nameof(scenario)),
        };
        Unordered.Run(actions);
        return 0;
    }

    private static Node Create() => new() { Value = 1 };

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Store(ref Node? location, Node value) => location = value;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Node? Load(ref Node? location) => location;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Use(int value) => _ = value;
}
