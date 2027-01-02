using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace RaceDetector.Targets;

/// <summary>Objects that are found through a read-only field, a structure or an immutable collection of a shared object.</summary>
internal static class Contents
{
    private sealed class Child
    {
        public int Value;
    }

    private sealed class ReadOnlyHolder(Child child)
    {
        public readonly Child Child = child;
    }

    private sealed class ReadOnlyGeneric<T>(T value)
    {
        public readonly T Value = value;
    }

    private struct Wrapper(Child? child)
    {
        private Child? _child = child;

        public readonly int Value => _child!.Value;

        public static void Initialize(ref Wrapper location, Child child) => Interlocked.CompareExchange(ref location._child, child, null);
    }

    private readonly struct ReadOnlyWrapper(Child child)
    {
        private readonly Child _child = child;

        public int Value => _child.Value;
    }

    [StructLayout(LayoutKind.Auto)]
    private struct Large
    {
        public byte First;
        public Child? Left;
        public long Number;
        public Wrapper Right;
    }

    private struct Two
    {
        public Child? Left;
        public Child? Right;
    }

    private sealed class Generic<T>
    {
        private T? _value;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void Set(T? value) => _value = value;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void Clear() => _value = default;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public bool IsEmpty() => _value is null;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public T? Get() => _value;
    }

    private sealed class Root
    {
        public ReadOnlyHolder? ReadOnly;
        public ReadOnlyGeneric<Child>? ReadOnlyGeneric;
        public ReadOnlyGeneric<Large>? ReadOnlyLarge;
        public Wrapper Wrapped;
        public ReadOnlyWrapper ReadOnlyWrapped;
        public Two Two;
        public ImmutableArray<Child> Items;
        public ImmutableArray<int> Numbers;
        public ImmutableList<Child>? List;
        public ImmutableDictionary<string, Child>? Dictionary;
    }

    private sealed class Box<T>
    {
        public T? Value;
    }

    /// <summary>Only the reference that is shared can be reported, as a publication.</summary>
    public static int Ordered(string? scenario)
    {
        var root = new Root();
        var wrappers = new Wrapper[2];
        var generic = new Generic<Child>();
        var genericWrapper = new Generic<Wrapper>();
        var large = new Generic<Box<Large>>();
        var nullable = new Generic<Box<Large?>>();
        Action[] actions = scenario switch
        {
            "ReadOnlyField" => [() => root.ReadOnly = new ReadOnlyHolder(Create()), () => Use(root.ReadOnly!.Child.Value)],
            "ReadOnlyGenericField" => [() => root.ReadOnlyGeneric = new(Create()), () => Use(root.ReadOnlyGeneric!.Value.Value)],
            "ReadOnlyStructure" => [
                () => root.ReadOnlyLarge = new(CreateLarge()),
                () =>
                {
                    var copy = root.ReadOnlyLarge!.Value;
                    Use(copy.Left!.Value + copy.Right.Value);
                }],
            "Structure" => [() => root.Wrapped = new Wrapper(Create()), () => Use(root.Wrapped.Value)],
            "StructureCopied" => [
                () => Wrapper.Initialize(ref root.Wrapped, Create()),
                () =>
                {
                    var copy = root.Wrapped;
                    Use(copy.Value);
                }],
            "StructureWithReadOnlyField" => [() => root.ReadOnlyWrapped = new ReadOnlyWrapper(Create()), () => Use(root.ReadOnlyWrapped.Value)],
            "StructureInArray" => [
                () => wrappers[1] = new Wrapper(Create()),
                () =>
                {
                    var copy = wrappers[1];
                    Use(copy.Value);
                }],
            "StructureByReference" => [() => Store(ref root.Wrapped, new Wrapper(Create())), () => Use(Load(ref root.Wrapped).Value)],
            "GenericStructure" => [() => genericWrapper.Set(new Wrapper(Create())), () => Use(genericWrapper.Get().Value)],
            "LargeStructure" => [
                () => large.Set(new Box<Large> { Value = CreateLarge() }),
                () =>
                {
                    var copy = large.Get()!.Value;
                    Use(copy.Left!.Value + copy.Right.Value);
                }],
            "NullableStructure" => [
                () => nullable.Set(new Box<Large?> { Value = CreateLarge() }),
                () =>
                {
                    var copy = nullable.Get()!.Value;
                    var value = copy.GetValueOrDefault();
                    Use(value.Left!.Value + value.Right.Value);
                }],
            "GenericNull" => [() => generic.Set(Create()), generic.Clear, () => Use(generic.IsEmpty() ? 1 : 0)],
            "ImmutableArrayCache" => [
                () => root.Numbers = [1],
                () =>
                {
                    var copy = root.Numbers;
                    Use(copy.IsDefault ? 0 : copy[0]);
                }],
            "ImmutableArrayItem" => [() => root.Items = [Create(), Create()], () => Use(root.Items[1].Value)],
            "ImmutableArrayLoop" => [
                () => ImmutableInterlocked.InterlockedInitialize(ref root.Items, [Create(), Create()]),
                () =>
                {
                    foreach (var item in root.Items)
                    {
                        Use(item.Value);
                    }
                }],
            "ImmutableArrayQuery" => [() => root.Items = [Create(), Create()], () => Use(root.Items.Count(item => item.Value == 1))],
            "ImmutableList" => [
                () => root.List = [Create(), Create(), Create()],
                () =>
                {
                    Use(root.List![2].Value);
                    foreach (var item in root.List)
                    {
                        Use(item.Value);
                    }
                }],
            "ImmutableDictionary" => [
                () => root.Dictionary = ImmutableDictionary<string, Child>.Empty.Add("a", Create()).Add("b", Create()),
                () =>
                {
                    Use(root.Dictionary!["b"].Value);
                    foreach (var (_, item) in root.Dictionary)
                    {
                        Use(item.Value);
                    }
                }],
            _ => throw new ArgumentException("Unknown scenario", nameof(scenario)),
        };
        Unordered.Run(actions);
        return 0;
    }

    /// <summary>What changes after the object is shared is still a race.</summary>
    public static int Racy(string? scenario)
    {
        var root = new Root();
        var other = new Child();
        var wrappers = new Wrapper[2];
        var optional = new Generic<int?>();
        Action[] actions = scenario switch
        {
            "ReadOnlyField" => [
                () =>
                {
                    var child = Create();
                    root.ReadOnly = new ReadOnlyHolder(child);
                    child.Value = 2;
                },
                () => Use(root.ReadOnly!.Child.Value)],
            "Structure" => [
                () =>
                {
                    var child = Create();
                    root.Wrapped = new Wrapper(child);
                    child.Value = 2;
                },
                () =>
                {
                    var copy = root.Wrapped;
                    Use(copy.Value);
                }],
            "ImmutableArray" => [
                () =>
                {
                    var child = Create();
                    root.Items = [child];
                    child.Value = 2;
                },
                () => Use(root.Items[0].Value)],
            "OtherMemory" => [
                () =>
                {
                    other.Value++;
                    wrappers[0] = new Wrapper(Create());
                },
                () =>
                {
                    var copy = wrappers[0];
                    Use(copy.Value);
                    other.Value++;
                }],
            // The reader can see the left reference of a write and the right one of another
            "TwoReferences" => [
                () => root.Two = new Two { Left = Create(), Right = Create() },
                () =>
                {
                    var copy = root.Two;
                    Use(copy.Left!.Value + copy.Right!.Value);
                }],
            // The second write of the structure doesn't give access to what the field had before
            "FieldOfStructure" => [
                () =>
                {
                    var left = Create();
                    root.Two.Left = left;
                    left.Value = 2;
                    root.Two.Right = Create();
                },
                () =>
                {
                    var copy = root.Two;
                    Use(copy.Left!.Value);
                }],
            "EmptyNullable" => [() => optional.Set(1), optional.Clear, () => Use(optional.IsEmpty() ? 1 : 0)],
            _ => throw new ArgumentException("Unknown scenario", nameof(scenario)),
        };
        Unordered.Run(actions);
        return 0;
    }

    /// <summary>The structures keep their values, also the ones that can't be converted to an object.</summary>
    public static int Values()
    {
        Show(Copy(new Wrapper(Create())).Value);
        Show(Copy(CreateLarge()).Number);
        Show(Copy<Large?>(CreateLarge())!.Value.Right.Value);
        Show(Copy<Large?>(value: null).HasValue);
        Show(Copy<int?>(value: null).HasValue);
        Show(Copy<int?>(5)!.Value);
        Show(Copy<string>(value: null) is null);
        Show(Copy<int[]>([1, 2])!.Length);
        Show(Copy((Name: "a", Number: 1)).Name);
        Show(Copy(new KeyValuePair<int, string>(1, "b")).Value);
        Show(Copy(DayOfWeek.Friday));
        Show(Copy(new DateTime(2020, 1, 2, 0, 0, 0, DateTimeKind.Utc)).Year);
        Show(Copy(new Memory<char>(['a', 'b'])).Length);
        Show(Copy(ImmutableArray.Create("a", "b"))[1]);
        var spans = new TwoSpans { First = "first".ToCharArray(), Second = "second" };
        var copyOfSpans = CopyReference(ref spans);
        Show(copyOfSpans.First.Length + copyOfSpans.Second.Length);
        Show(CopySpan(ref spans.First).Length);

        var day = new Generic<DayOfWeek>();
        day.Set(DayOfWeek.Monday);
        Show(day.Get());
        for (var i = 0; i < 1000; i++)
        {
            // The collections move the objects between the accesses
            var copy = Copy(new Large { Left = new Child { Value = i }, Right = new Wrapper(new Child { Value = -i }) });
            if (i % 100 == 0)
            {
                GC.Collect();
            }

            if (copy.Left!.Value + copy.Right.Value != 0)
            {
                Show("a wrong value");
            }
        }

        return 0;
    }

    private ref struct TwoSpans
    {
        public Span<char> First;
        public ReadOnlySpan<char> Second;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Span<char> CopySpan(ref Span<char> span) => span;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static TwoSpans CopyReference(ref TwoSpans spans) => spans;

    /// <summary>Copies a value through a field, an array and a reference.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static T? Copy<T>(T? value)
    {
        var generic = new Generic<T>();
        generic.Set(value);
        var array = new T?[1];
        array[0] = generic.Get();
        ref var reference = ref array[0];
        return new ReadOnlyGeneric<T?>(reference).Value;
    }

    private static void Show<T>(T value) => Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{value}"));

    private static Child Create() => new() { Value = 1 };

    private static Large CreateLarge() => new() { First = 1, Left = Create(), Number = 2, Right = new Wrapper(Create()) };

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Store(ref Wrapper location, Wrapper value) => location = value;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Wrapper Load(ref Wrapper location) => location;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Use(int value) => _ = value;
}
