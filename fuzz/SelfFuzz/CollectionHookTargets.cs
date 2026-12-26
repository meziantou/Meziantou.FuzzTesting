using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Collections.Specialized;
using Meziantou.FuzzTesting;
using Meziantou.FuzzTesting.Runtime;

namespace SelfFuzz;

#pragma warning disable CA1829, CA1859, CA1841, CA1864, MA0002, MA0006, MA0020, MA0160, RS0030 // The hooked overloads

public static class CollectionHookTargets
{
    private const int MaxItems = 8;

    [Flags]
    private enum Flags : byte
    {
        None = 0,
        One = 1,
        Two = 2,
        Eight = 8,
        High = 128,
    }

    private enum Signed : long
    {
        Minimum = long.MinValue,
        MinusOne = -1,
        Maximum = long.MaxValue,
    }

    /// <summary>The hooks of the collections do what the methods do, with null keys too, and don't change the collection.</summary>
    [FuzzTarget(MaxLength = 128)]
    [FuzzSeedSource(nameof(RandomInputs.Small), MemberType = typeof(RandomInputs))]
    public static void Lookups(FuzzInput input)
    {
        var type = input.ReadByte() % 6;
        var isNull = input.ReadByte() == 0;
        switch (type)
        {
            case 0:
                Lookups(Read(input, i => (int)i.ReadSByte()), input.ReadSByte());
                break;
            case 1:
                Lookups(Read(input, i => i.ReadUInt64()), input.ReadUInt64());
                break;
            case 2:
                Lookups(Read(input, i => i.ReadChar()), input.ReadChar());
                break;
            case 3:
                Lookups(Read(input, i => new Guid(i.ReadByte(), 0, 0, new byte[8])), new Guid(input.ReadByte(), 0, 0, new byte[8]));
                break;
            default:
                var items = Read(input, ReadString);
                var key = isNull ? null! : ReadString(input);
                Lookups(items, key);
                StringLookups(items, key);
                break;
        }
    }

    /// <summary>The hooks of the enum methods do what the methods do, with null and invalid values too.</summary>
    [FuzzTarget(MaxLength = 64)]
    [FuzzSeedSource(nameof(RandomInputs.Small), MemberType = typeof(RandomInputs))]
    [FuzzSeed("\u0001\u0001\0One, eight")]
    public static void Enums(FuzzInput input)
    {
        var isNull = input.ReadByte() == 0;
        var ignoreCase = input.ReadBoolean();
        var kind = input.ReadByte();
        var number = input.ReadInt64();
        var text = input.ReadRemainingString(LosslessUtf8Encoding.Instance);
        var value = isNull ? null! : text;
        GenericEnum<Flags>(value, ignoreCase);
        GenericEnum<Signed>(value, ignoreCase);
        GenericEnum<DayOfWeek>(value, ignoreCase);
        GenericEnum<int>(value, ignoreCase); // Not an enum

        HookAssert.Same("Enum.IsDefined", () => Enum.IsDefined((Flags)number), site => CmpLog.EnumIsDefinedGeneric((Flags)number, site));
        HookAssert.Same("Enum.IsDefined", () => Enum.IsDefined((Signed)number), site => CmpLog.EnumIsDefinedGeneric((Signed)number, site));
        object boxed = (kind % 6) switch
        {
            0 => value,
            1 => (byte)number,
            2 => (int)number,
            3 => number,
            4 => (Flags)number,
            _ => (Signed)number,
        };
        foreach (var type in (Type[])[typeof(Flags), typeof(Signed), typeof(DayOfWeek), typeof(int), null!])
        {
            HookAssert.Same("Enum.IsDefined", () => Enum.IsDefined(type, boxed), site => CmpLog.EnumIsDefined(type, boxed, site));
            HookAssert.Same("Enum.Parse", () => Enum.Parse(type, value), site => CmpLog.EnumParse(type, value, site));
            HookAssert.Same("Enum.Parse", () => Enum.Parse(type, value, ignoreCase), site => CmpLog.EnumParseIgnoreCase(type, value, ignoreCase, site));
            HookAssert.Same("Enum.TryParse", () => (Enum.TryParse(type, value, out var r), r), site => (CmpLog.EnumTryParse(type, value, out var r, site), r));
            HookAssert.Same("Enum.TryParse", () => (Enum.TryParse(type, value, ignoreCase, out var r), r), site => (CmpLog.EnumTryParseIgnoreCase(type, value, ignoreCase, out var r, site), r));
        }
    }

    private static void GenericEnum<TEnum>(string value, bool ignoreCase)
        where TEnum : struct
    {
        HookAssert.Same("Enum.Parse", () => Enum.Parse<TEnum>(value), site => CmpLog.EnumParseGeneric<TEnum>(value, site));
        HookAssert.Same("Enum.Parse", () => Enum.Parse<TEnum>(value, ignoreCase), site => CmpLog.EnumParseGenericIgnoreCase<TEnum>(value, ignoreCase, site));
        HookAssert.Same("Enum.Parse", () => Enum.Parse<TEnum>(value.AsSpan()), site => CmpLog.EnumParseChars<TEnum>(value, site));
        HookAssert.Same("Enum.Parse", () => Enum.Parse<TEnum>(value.AsSpan(), ignoreCase), site => CmpLog.EnumParseCharsIgnoreCase<TEnum>(value, ignoreCase, site));
        HookAssert.Same("Enum.TryParse", () => (Enum.TryParse<TEnum>(value, out var r), r), site => (CmpLog.EnumTryParseGeneric<TEnum>(value, out var r, site), r));
        HookAssert.Same("Enum.TryParse", () => (Enum.TryParse<TEnum>(value, ignoreCase, out var r), r), site => (CmpLog.EnumTryParseGenericIgnoreCase<TEnum>(value, ignoreCase, out var r, site), r));
        HookAssert.Same("Enum.TryParse", () => (Enum.TryParse<TEnum>(value.AsSpan(), out var r), r), site => (CmpLog.EnumTryParseChars<TEnum>(value, out var r, site), r));
        HookAssert.Same("Enum.TryParse", () => (Enum.TryParse<TEnum>(value.AsSpan(), ignoreCase, out var r), r), site => (CmpLog.EnumTryParseCharsIgnoreCase<TEnum>(value, ignoreCase, out var r, site), r));
    }

    private static void Lookups<T>(List<T> items, T key)
        where T : notnull
    {
        // Not the culture: it ignores some characters, so different keys would be equal in the sorted collections only
        var comparer = typeof(T) == typeof(string) ? (IComparer<T>)StringComparer.Ordinal : Comparer<T>.Default;

        // The value of a key is its index + 1: 0 is a missing key
        var dictionary = new Dictionary<T, int>();
        foreach (var item in items)
        {
            dictionary.TryAdd(item, dictionary.Count + 1);
        }

        IDictionary<T, int> interfaceDictionary = dictionary;
        IReadOnlyDictionary<T, int> readOnlyDictionary = dictionary;
        HookAssert.Same("Dictionary.TryGetValue", () => (dictionary.TryGetValue(key, out var r), r), site => (CmpLog.DictionaryTryGetValue(dictionary, key, out var r, site), r));
        HookAssert.Same("Dictionary.ContainsKey", () => dictionary.ContainsKey(key), site => CmpLog.DictionaryContainsKey(dictionary, key, site));
        HookAssert.Same("Dictionary[]", () => dictionary[key], site => CmpLog.DictionaryGetItem(dictionary, key, site));
        HookAssert.Same("IDictionary.TryGetValue", () => (interfaceDictionary.TryGetValue(key, out var r), r), site => (CmpLog.IDictionaryTryGetValue(interfaceDictionary, key, out var r, site), r));
        HookAssert.Same("IDictionary.ContainsKey", () => interfaceDictionary.ContainsKey(key), site => CmpLog.IDictionaryContainsKey(interfaceDictionary, key, site));
        HookAssert.Same("IDictionary[]", () => interfaceDictionary[key], site => CmpLog.IDictionaryGetItem(interfaceDictionary, key, site));
        HookAssert.Same("IReadOnlyDictionary.TryGetValue", () => (readOnlyDictionary.TryGetValue(key, out var r), r), site => (CmpLog.IReadOnlyDictionaryTryGetValue(readOnlyDictionary, key, out var r, site), r));
        HookAssert.Same("IReadOnlyDictionary.ContainsKey", () => readOnlyDictionary.ContainsKey(key), site => CmpLog.IReadOnlyDictionaryContainsKey(readOnlyDictionary, key, site));
        HookAssert.Same("IReadOnlyDictionary[]", () => readOnlyDictionary[key], site => CmpLog.IReadOnlyDictionaryGetItem(readOnlyDictionary, key, site));
        HookAssert.Same("GetValueOrDefault", () => readOnlyDictionary.GetValueOrDefault(key), site => CmpLog.GetValueOrDefault(readOnlyDictionary, key, site));
        HookAssert.Same("GetValueOrDefault", () => readOnlyDictionary.GetValueOrDefault(key, -1), site => CmpLog.GetValueOrDefault(readOnlyDictionary, key, -1, site));

        var concurrent = new ConcurrentDictionary<T, int>(dictionary);
        HookAssert.Same("ConcurrentDictionary.TryGetValue", () => (concurrent.TryGetValue(key, out var r), r), site => (CmpLog.ConcurrentDictionaryTryGetValue(concurrent, key, out var r, site), r));
        HookAssert.Same("ConcurrentDictionary.ContainsKey", () => concurrent.ContainsKey(key), site => CmpLog.ConcurrentDictionaryContainsKey(concurrent, key, site));
        HookAssert.Same("ConcurrentDictionary[]", () => concurrent[key], site => CmpLog.ConcurrentDictionaryGetItem(concurrent, key, site));

        var frozen = dictionary.ToFrozenDictionary();
        HookAssert.Same("FrozenDictionary.TryGetValue", () => (frozen.TryGetValue(key, out var r), r), site => (CmpLog.FrozenDictionaryTryGetValue(frozen, key, out var r, site), r));
        HookAssert.Same("FrozenDictionary.ContainsKey", () => frozen.ContainsKey(key), site => CmpLog.FrozenDictionaryContainsKey(frozen, key, site));

        var immutable = dictionary.ToImmutableDictionary();
        HookAssert.Same("ImmutableDictionary.TryGetValue", () => (immutable.TryGetValue(key, out var r), r), site => (CmpLog.ImmutableDictionaryTryGetValue(immutable, key, out var r, site), r));
        HookAssert.Same("ImmutableDictionary.ContainsKey", () => immutable.ContainsKey(key), site => CmpLog.ImmutableDictionaryContainsKey(immutable, key, site));
        HookAssert.Same("ImmutableDictionary[]", () => immutable[key], site => CmpLog.ImmutableDictionaryGetItem(immutable, key, site));

        var immutableSorted = dictionary.ToImmutableSortedDictionary(comparer);
        HookAssert.Same("ImmutableSortedDictionary.TryGetValue", () => (immutableSorted.TryGetValue(key, out var r), r), site => (CmpLog.ImmutableSortedDictionaryTryGetValue(immutableSorted, key, out var r, site), r));
        HookAssert.Same("ImmutableSortedDictionary.ContainsKey", () => immutableSorted.ContainsKey(key), site => CmpLog.ImmutableSortedDictionaryContainsKey(immutableSorted, key, site));
        HookAssert.Same("ImmutableSortedDictionary[]", () => immutableSorted[key], site => CmpLog.ImmutableSortedDictionaryGetItem(immutableSorted, key, site));

        var sorted = new SortedDictionary<T, int>(dictionary, comparer);
        HookAssert.Same("SortedDictionary.TryGetValue", () => (sorted.TryGetValue(key, out var r), r), site => (CmpLog.SortedDictionaryTryGetValue(sorted, key, out var r, site), r));
        HookAssert.Same("SortedDictionary.ContainsKey", () => sorted.ContainsKey(key), site => CmpLog.SortedDictionaryContainsKey(sorted, key, site));
        HookAssert.Same("SortedDictionary[]", () => sorted[key], site => CmpLog.SortedDictionaryGetItem(sorted, key, site));

        var sortedList = new SortedList<T, int>(dictionary, comparer);
        HookAssert.Same("SortedList.TryGetValue", () => (sortedList.TryGetValue(key, out var r), r), site => (CmpLog.SortedListTryGetValue(sortedList, key, out var r, site), r));
        HookAssert.Same("SortedList.ContainsKey", () => sortedList.ContainsKey(key), site => CmpLog.SortedListContainsKey(sortedList, key, site));
        HookAssert.Same("SortedList[]", () => sortedList[key], site => CmpLog.SortedListGetItem(sortedList, key, site));

        var ordered = new OrderedDictionary<T, int>(dictionary);
        HookAssert.Same("OrderedDictionary.TryGetValue", () => (ordered.TryGetValue(key, out var r), r), site => (CmpLog.OrderedDictionaryTryGetValue(ordered, key, out var r, site), r));
        HookAssert.Same("OrderedDictionary.ContainsKey", () => ordered.ContainsKey(key), site => CmpLog.OrderedDictionaryContainsKey(ordered, key, site));
        HookAssert.Same("OrderedDictionary[]", () => ordered[key], site => CmpLog.OrderedDictionaryGetItem(ordered, key, site));

        var set = items.ToHashSet();
        var frozenSet = items.ToFrozenSet();
        var immutableSet = items.ToImmutableHashSet();
        var sortedSet = new SortedSet<T>(items, comparer);
        var immutableSortedSet = items.ToImmutableSortedSet(comparer);
        HookAssert.Same("HashSet.Contains", () => set.Contains(key), site => CmpLog.HashSetContains(set, key, site));
        HookAssert.Same("ISet.Contains", () => ((ISet<T>)set).Contains(key), site => CmpLog.ISetContains(set, key, site));
        HookAssert.Same("IReadOnlySet.Contains", () => ((IReadOnlySet<T>)set).Contains(key), site => CmpLog.IReadOnlySetContains(set, key, site));
        HookAssert.Same("FrozenSet.Contains", () => frozenSet.Contains(key), site => CmpLog.FrozenSetContains(frozenSet, key, site));
        HookAssert.Same("ImmutableHashSet.Contains", () => immutableSet.Contains(key), site => CmpLog.ImmutableHashSetContains(immutableSet, key, site));
        HookAssert.Same("SortedSet.Contains", () => sortedSet.Contains(key), site => CmpLog.SortedSetContains(sortedSet, key, site));
        HookAssert.Same("ImmutableSortedSet.Contains", () => immutableSortedSet.Contains(key), site => CmpLog.ImmutableSortedSetContains(immutableSortedSet, key, site));

        var immutableList = items.ToImmutableList();
        var immutableArray = items.Count == 0 ? default : items.ToImmutableArray(); // The default array throws
        HookAssert.Same("ICollection.Contains", () => ((ICollection<T>)items).Contains(key), site => CmpLog.ICollectionContains(items, key, site));
        HookAssert.Same("List.Contains", () => items.Contains(key), site => CmpLog.ListContains(items, key, site));
        HookAssert.Same("List.IndexOf", () => items.IndexOf(key), site => CmpLog.ListIndexOf(items, key, site));
        HookAssert.Same("IList.IndexOf", () => ((IList<T>)items).IndexOf(key), site => CmpLog.IListIndexOf(items, key, site));
        HookAssert.Same("ImmutableList.Contains", () => immutableList.Contains(key), site => CmpLog.ImmutableListContains(immutableList, key, site));
        HookAssert.Same("ImmutableArray.Contains", () => immutableArray.Contains(key), site => CmpLog.ImmutableArrayContains(immutableArray, key, site));
        HookAssert.Same("ImmutableArray.IndexOf", () => immutableArray.IndexOf(key), site => CmpLog.ImmutableArrayIndexOf(immutableArray, key, site));

        // The method and the hook each remove the key from their own copy
        Remove("Dictionary.Remove", () => new Dictionary<T, int>(dictionary), c => (c.Remove(key), 0), (c, site) => (CmpLog.DictionaryRemove(c, key, site), 0));
        Remove("Dictionary.Remove", () => new Dictionary<T, int>(dictionary), c => (c.Remove(key, out var r), r), (c, site) => (CmpLog.DictionaryRemove(c, key, out var r, site), r));
        Remove("IDictionary.Remove", () => (IDictionary<T, int>)new Dictionary<T, int>(dictionary), c => (c.Remove(key), 0), (c, site) => (CmpLog.IDictionaryRemove(c, key, site), 0));
        Remove("SortedDictionary.Remove", () => new SortedDictionary<T, int>(dictionary, comparer), c => (c.Remove(key), 0), (c, site) => (CmpLog.SortedDictionaryRemove(c, key, site), 0));
        Remove("ConcurrentDictionary.TryRemove", () => new ConcurrentDictionary<T, int>(dictionary), c => (c.TryRemove(key, out var r), r), (c, site) => (CmpLog.ConcurrentDictionaryTryRemove(c, key, out var r, site), r));
        Remove("HashSet.Remove", () => new HashSet<T>(items), c => (c.Remove(key), 0), (c, site) => (CmpLog.HashSetRemove(c, key, site), 0));
        Remove("ICollection.Remove", () => (ICollection<T>)new List<T>(items), c => (c.Remove(key), 0), (c, site) => (CmpLog.ICollectionRemove(c, key, site), 0));
        Remove("List.Remove", () => new List<T>(items), c => (c.Remove(key), 0), (c, site) => (CmpLog.ListRemove(c, key, site), 0));

        var table = new Hashtable(dictionary);
        IDictionary objects = new SortedList(dictionary, (IComparer)comparer);
        HookAssert.Same("Hashtable[]", () => table[key], site => CmpLog.HashtableGetItem(table, key, site));
        HookAssert.Same("Hashtable.Contains", () => table.Contains(key), site => CmpLog.HashtableContains(table, key, site));
        HookAssert.Same("Hashtable.ContainsKey", () => table.ContainsKey(key), site => CmpLog.HashtableContainsKey(table, key, site));
        HookAssert.Same("IDictionary[]", () => objects[key], site => CmpLog.ObjectDictionaryGetItem(objects, key, site));
        HookAssert.Same("IDictionary.Contains", () => objects.Contains(key), site => CmpLog.ObjectDictionaryContains(objects, key, site));
    }

    private static void StringLookups(List<string> items, string key)
    {
        var array = items.ToArray();
        var lazy = items.Where(item => item.Length > 0);
        HookAssert.Same("Enumerable.Contains", () => Enumerable.Contains(items, key), site => CmpLog.EnumerableContainsString(items, key, site));
        HookAssert.Same("Enumerable.Contains", () => Enumerable.Contains(lazy, key), site => CmpLog.EnumerableContainsString(lazy, key, site));
        HookAssert.Same("Enumerable.Contains", () => Enumerable.Contains(items, key, StringComparer.OrdinalIgnoreCase), site => CmpLog.EnumerableContainsStringComparer(items, key, StringComparer.OrdinalIgnoreCase, site));
        HookAssert.Same("Enumerable.Contains", () => Enumerable.Contains(items, key, comparer: null), site => CmpLog.EnumerableContainsStringComparer(items, key, comparer: null, site));
        HookAssert.Same("Array.IndexOf", () => Array.IndexOf(array, key), site => CmpLog.ArrayIndexOfString(array, key, site));
        HookAssert.Same("Span.Contains", () => new ReadOnlySpan<string>(array).Contains(key), site => CmpLog.SpanContainsString(array, key, site));
        HookAssert.Same("Span.Contains", () => array.AsSpan().Contains(key), site => CmpLog.SpanContainsStringSpan(array, key, site));
        HookAssert.Same("Span.IndexOf", () => new ReadOnlySpan<string>(array).IndexOf(key), site => CmpLog.SpanIndexOfString(array, key, site));
        HookAssert.Same("Span.IndexOf", () => array.AsSpan().IndexOf(key), site => CmpLog.SpanIndexOfStringSpan(array, key, site));

        var comparer = StringComparer.OrdinalIgnoreCase;
        var dictionary = new Dictionary<string, int>(comparer);
        var names = new NameValueCollection();
        foreach (var item in items)
        {
            dictionary.TryAdd(item, dictionary.Count + 1);
            names.Add(item, item);
        }

        names.Add(name: null, "no name");
        HookAssert.Same("Dictionary[]", () => dictionary[key], site => CmpLog.DictionaryGetItem(dictionary, key, site));
        HookAssert.Same("NameValueCollection[]", () => names[key], site => CmpLog.NameValueCollectionGetItem(names, key, site));
    }

    private static void Remove<TCollection>(string name, Func<TCollection> create, Func<TCollection, (bool Removed, int Value)> method, Func<TCollection, int, (bool Removed, int Value)> hook)
        where TCollection : IEnumerable
    {
        var expected = create();
        var actual = create();
        HookAssert.Same(name, () => method(expected), site => hook(actual, site));
        if (!expected.Cast<object>().SequenceEqual(actual.Cast<object>()))
            throw new InvalidOperationException(name + " doesn't leave the same items");
    }

    private static List<T> Read<T>(FuzzInput input, Func<FuzzInput, T> readItem)
    {
        var result = new List<T>();
        var count = input.ReadByte() % (MaxItems + 1);
        for (var i = 0; i < count; i++)
        {
            result.Add(readItem(input));
        }

        return result;
    }

    private static string ReadString(FuzzInput input) => input.ReadString(encoding: LosslessUtf8Encoding.Instance);
}
