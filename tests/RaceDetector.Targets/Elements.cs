using System.Buffers;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace RaceDetector.Targets;

/// <summary>The elements of arrays, and the accesses that only have an address.</summary>
internal static class Elements
{
    [ThreadStatic]
    private static int[]? t_buffer;

    private struct Pair
    {
        public int Left;
        public string? Right;
    }

    private sealed class Counter
    {
        public int Value;
        public Pair Pair;
        public Pair? Optional;
        public int? Number;
        public DateTime Date;
        public KeyValuePair<string, int> Item;
        public readonly DateTime ReadOnlyDate = new(2020, 1, 2);
    }

    private enum Small : short
    {
        None,
        Some = -5,
    }

    /// <summary>Reads and writes each kind of element, and writes the results.</summary>
    public static int Values()
    {
        Show(Store(new bool[3], true));
        Show(Store(new sbyte[3], (sbyte)-3));
        Show(Store(new byte[3], (byte)200));
        Show(Store(new short[3], (short)-300));
        Show(Store(new char[3], 'é'));
        Show(Store(new int[3], int.MinValue));
        Show(Store(new uint[3], uint.MaxValue));
        Show(Store(new long[3], long.MinValue));
        Show(Store(new nint[3], -7));
        Show(Store(new float[3], 1.5f));
        Show(Store(new double[3], double.Epsilon));
        Show(Store(new string[3], "text"));
        Show(Store(new decimal[3], 1.25m));
        Show(Store(new Guid[3], new Guid(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11)));
        Show(Store(new Pair[3], new Pair { Left = 4, Right = "pair" }).Right);
        Show(Store(new int?[3], 12));
        Show(Direct());
        Show(ByReference());
        Show(Joined(new Counter(), isFirst: true));
        Show(Members(new Counter { Date = new DateTime(2021, 2, 3), Item = new("key", 9) }));
        Show(Joined(new Counter { Optional = new Pair { Left = 8 } }, isFirst: false));

        ShowException(() => Store(new int[3], 1, index: 3));
        ShowException(() => Store(new int[3], 1, index: -1));
        ShowException(() => Store<int>(null!, 1));
        object[] covariant = new string[3];
        covariant[1] = "covariant";
        Show(covariant[1]);
        ShowException(() => covariant[1] = new object());
        return 0;
    }

    private static T Store<T>(T[] array, T value, int index = 1)
    {
        array[index] = value;
        var copy = array[index];
        ref var reference = ref array[2];
        reference = copy;
        array[0] = reference;
        return array[0];
    }

    /// <summary>The same with the types known, where the compiler uses other instructions.</summary>
    private static string Direct()
    {
        bool[] booleans = [false, true];
        sbyte[] signed = [1, -2];
        byte[] bytes = [1, 255];
        short[] shorts = [1, -2];
        ushort[] unsignedShorts = [1, 65535];
        int[] numbers = [1, -2];
        uint[] unsigned = [1, uint.MaxValue];
        long[] longs = [1, -2];
        nint[] pointers = [1, -2];
        float[] floats = [1, -2.5f];
        double[] doubles = [1, -2.5];
        Small[] enums = [Small.None, Small.Some];
        DateTime[] dates = [default, new DateTime(2020, 1, 2)];
        string[] texts = ["a", "b"];
        booleans[0] ^= booleans[1];
        signed[0] += signed[1];
        bytes[0] += bytes[1];
        shorts[0] += shorts[1];
        unsignedShorts[0] += unsignedShorts[1];
        numbers[0] += numbers[1];
        unsigned[0] += unsigned[1];
        longs[0] += longs[1];
        pointers[0] += pointers[1];
        floats[0] += floats[1];
        doubles[0] += doubles[1];
        enums[0] = enums[1];
        dates[0] = dates[1].AddDays(1);
        texts[0] += texts[1];
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{booleans[0]} {signed[0]} {bytes[0]} {shorts[0]} {unsignedShorts[0]} {numbers[0]} {unsigned[0]} {longs[0]} {pointers[0]} {floats[0]} {doubles[0]} {enums[0]} {dates[0]:O} {texts[0]}");
    }

    private static string ByReference()
    {
        var c = new Counter { Pair = new Pair { Left = 3, Right = "x" } };
        ref var pair = ref c.Pair;
        var copy = pair;
        pair = default;
        var local = 5;
        Increment(ref local);
        Increment(ref c.Value);
        Increment(ref c.Pair.Left);
        foreach (ref var item in new[] { 1, 2 }.AsSpan())
        {
            Increment(ref item);
            local += item;
        }

        return string.Create(CultureInfo.InvariantCulture, $"{copy.Left} {copy.Right} {c.Pair.Left} {c.Pair.Right is null} {c.Value} {local}");
    }

    /// <summary>The fields of structures that come from several branches.</summary>
    private static string Joined(Counter c, bool isFirst)
    {
        var other = new Counter { Pair = new Pair { Left = 5 } };
        var local = new Pair { Left = 6 };
        var total = 0;
        for (var i = 0; i < 3; i++)
        {
            total += (i == 1 ? ref c.Pair : ref other.Pair).Left;
        }

        return string.Create(
            CultureInfo.InvariantCulture,
            $"{GetOptional(c)} {GetOptional(c)} {(isFirst ? ref c.Pair : ref other.Pair).Left} {(isFirst ? ref local : ref other.Pair).Left} {(isFirst ? c.Pair : other.Pair).Left} {(isFirst ? (1, 2) : GetNumbers()).Item2} {total}");
    }

    /// <summary>The methods of the structures of .NET, with each kind of argument.</summary>
    private static string Members(Counter c)
    {
        var (key, value) = c.Item;
        Span<char> text = stackalloc char[20];
        var isFormatted = c.Date.TryFormat(text, out var length, "yyyy-MM", CultureInfo.InvariantCulture);
        DateTime[] dates = [default, c.Date];
        var missing = "";
        try
        {
            missing += c.Number!.Value;
        }
        catch (InvalidOperationException)
        {
            missing = "missing";
        }

        c.Number ??= 3;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{key} {value} {isFormatted} {text[..length]} {missing} {c.Number.Value} {c.Number.GetValueOrDefault(5)} {c.Number.Equals(3)} {c.Number.ToString()} {c.Date.Year} {c.Date.AddDays(dates[1].Day).Day} {c.Date.Equals(dates[1])} {c.Date.CompareTo(dates[0])} {dates[1].ToString("MM", CultureInfo.InvariantCulture)} {c.ReadOnlyDate.Year} {GetHashCode(c.Number) == 3.GetHashCode()}");
    }

    private static int GetHashCode<T>(T? value) where T : struct => value.GetHashCode();

    private static int GetOptional(Counter c) => (c.Optional ??= new Pair { Left = 7 }).Left;

    private static (int, int) GetNumbers() => (3, 4);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Increment(ref int value) => value++;

    private static T Get<T>(T[] array) => array[1];

    private static void Set<T>(T[] array, T value) => array[1] = value;

    public static int Ordered(string? scenario)
    {
        var numbers = new int[4];
        var bytes = new byte[8];
        var gate = new Lock();
        var c = new Counter();
        using var local = new ThreadLocal<int[]>(() => new int[1]);
        (Action, Action) actions = scenario switch
        {
            "OtherElement" => (() => numbers[0]++, () => numbers[1]++),
            "NextByte" => (() => bytes[0]++, () => bytes[1]++),
            "Lock" => (() => IncrementWithLock(gate, numbers), () => IncrementWithLock(gate, numbers)),
            "ArrayPool" => (UsePool, UsePool),
            "ArrayPoolAndCollection" => (UsePoolAndCollect, UsePoolAndCollect),
            "ThreadStatic" => (() => (t_buffer ??= new int[1])[0]++, () => (t_buffer ??= new int[1])[0]++),
            "ThreadLocal" => (() => local.Value![0]++, () => local.Value![0]++),
            "Stack" => (UseStack, UseStack),
            "MemberWithLock" => (() => SetNumber(gate, c), () => SetNumber(gate, c)),
            "MemberAfterLockInArgument" => (() => SetNumber(gate, c), () => Use(c.Number.GetValueOrDefault(Enter(gate)))),
            "MemberOfReadOnlyField" => (() => Use(c.ReadOnlyDate.Year), () => Use(c.ReadOnlyDate.Year)),
            "MembersOfTwoReaders" => (() => Use(c.Number.HasValue), () => Use(c.Number.HasValue)),
            _ => throw new ArgumentException("Unknown scenario", nameof(scenario)),
        };
        Unordered.Run(actions.Item1, actions.Item2);
        return 0;
    }

    private static void IncrementWithLock(Lock gate, int[] numbers)
    {
        lock (gate)
        {
            numbers[0]++;
        }
    }

    private static void SetNumber(Lock gate, Counter c)
    {
        lock (gate)
        {
            c.Number = c.Number.GetValueOrDefault() + 1;
        }
    }

    /// <summary>The thread keeps the lock, and no other one needs it after.</summary>
    private static int Enter(Lock gate)
    {
        gate.Enter();
        return 0;
    }

    private static void UsePool()
    {
        var array = ArrayPool<int>.Shared.Rent(1000);
        array[0]++;
        ArrayPool<int>.Shared.Return(array);
    }

    private static void UsePoolAndCollect()
    {
        UsePool();
        GC.Collect();
        UsePool();
        GC.Collect();
    }

    private static void UseStack()
    {
        Span<int> numbers = stackalloc int[4];
        numbers[1]++;
        Increment(ref numbers[1]);
    }

    public static int Racy(string? scenario)
    {
        var c = new Counter();
        var numbers = new int[4];
        var texts = new string[4];
        var pairs = new Pair[4];
        var dates = new DateTime[4];
        int[]? returned = null;
        (Action, Action) actions = scenario switch
        {
            "Element" => (() => numbers[1]++, () => numbers[1]++),
            "Object" => (() => texts[1] = "a", () => texts[1] = "b"),
            "Structure" => (() => pairs[1] = new Pair { Left = 1 }, () => Use(pairs[1])),
            "FieldOfElement" => (() => pairs[1].Left++, () => pairs[1].Left++),
            "Generic" => (() => Set(pairs, default), () => Get(pairs)),
            "Ref" => (() => Increment(ref numbers[1]), () => Increment(ref numbers[1])),
            "RefToField" => (() => IncrementField(c), () => IncrementField(c)),
            "Span" => (() => numbers.AsSpan()[1]++, () => numbers.AsSpan()[1]++),
            "CopiedStructure" => (() => c.Pair = new Pair { Left = 1 }, () => Use(c.Pair)),
            "Initialized" => (() => c.Pair = default, () => c.Pair = default),
            "JoinedReferences" => (() => c.Pair.Left++, () => Use((numbers.Length > 0 ? ref c.Pair : ref pairs[0]).Left)),
            "Member" => (() => c.Number = 1, () => Use(c.Number.HasValue)),
            "MemberWithArgument" => (() => c.Date = new DateTime(5), () => Use(c.Date.CompareTo(DateTime.UnixEpoch))),
            "MemberOfBaseType" => (() => c.Number = 1, () => Use(c.Number.GetHashCode())),
            "MemberOfElement" => (() => dates[1] = new DateTime(5), () => Use(dates[1].Year)),
            "MemberAndAssignment" => (() => Use(GetOptional(c)), () => Use(GetOptional(c))),
            "JoinedValues" => (() => c.Pair = new Pair { Left = 1 }, () => Use((numbers.Length > 0 ? c.Pair : pairs[0]).Left)),
            "UseAfterReturn" => (
                () =>
                {
                    returned = ArrayPool<int>.Shared.Rent(100_000);
                    ArrayPool<int>.Shared.Return(returned);
                    Volatile.Write(ref returned, returned);
                    returned[0]++;
                },
                () => Volatile.Read(ref returned)![0]++),
            _ => throw new ArgumentException("Unknown scenario", nameof(scenario)),
        };
        Unordered.Run(actions.Item1, actions.Item2);
        return 0;
    }

    /// <summary>Without it, the compiler removes a read whose value is not used.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Use<T>(T value) => _ = value;

    private static void IncrementField(Counter c)
    {
        ref var value = ref c.Value;
        value++;
    }

    private static void Show<T>(T value) => Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{typeof(T).Name}: {value}"));

    private static void ShowException(Action action)
    {
        try
        {
            action();
            Console.WriteLine("No exception");
        }
        catch (Exception exception) when (exception is IndexOutOfRangeException or NullReferenceException or ArrayTypeMismatchException)
        {
            Console.WriteLine(exception.GetType().Name);
        }
    }
}
