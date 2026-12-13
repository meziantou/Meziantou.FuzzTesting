using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Collections.Specialized;
using System.Globalization;

namespace Meziantou.FuzzTesting.Runtime;

// Lookups in more collections (immutable, sorted, ordered, non-generic), removals, and enum values. See CmpLog.Collections.cs.
public static unsafe partial class CmpLog
{
    private const int MaxValueKeyCandidates = 2;

    public static bool ImmutableDictionaryTryGetValue<TKey, TValue>(ImmutableDictionary<TKey, TValue> dictionary, TKey key, out TValue value, int site)
        where TKey : notnull
    {
        var result = dictionary.TryGetValue(key, out value!);
        if (!result && CanRecord(site)) RecordKeyLookup(key, dictionary, static d => d.Keys, site);
        return result;
    }

    public static bool ImmutableDictionaryContainsKey<TKey, TValue>(ImmutableDictionary<TKey, TValue> dictionary, TKey key, int site)
        where TKey : notnull
    {
        var result = dictionary.ContainsKey(key);
        if (!result && CanRecord(site)) RecordKeyLookup(key, dictionary, static d => d.Keys, site);
        return result;
    }

    public static TValue ImmutableDictionaryGetItem<TKey, TValue>(ImmutableDictionary<TKey, TValue> dictionary, TKey key, int site)
        where TKey : notnull
    {
        if (CanRecord(site)) RecordMissingKey(key, dictionary, static (d, k) => d.ContainsKey(k), static d => d.Keys, site);
        return dictionary[key];
    }

    public static bool ImmutableSortedDictionaryTryGetValue<TKey, TValue>(ImmutableSortedDictionary<TKey, TValue> dictionary, TKey key, out TValue value, int site)
        where TKey : notnull
    {
        var result = dictionary.TryGetValue(key, out value!);
        if (!result && CanRecord(site)) RecordKeyLookup(key, dictionary, static d => d.Keys, site);
        return result;
    }

    public static bool ImmutableSortedDictionaryContainsKey<TKey, TValue>(ImmutableSortedDictionary<TKey, TValue> dictionary, TKey key, int site)
        where TKey : notnull
    {
        var result = dictionary.ContainsKey(key);
        if (!result && CanRecord(site)) RecordKeyLookup(key, dictionary, static d => d.Keys, site);
        return result;
    }

    public static TValue ImmutableSortedDictionaryGetItem<TKey, TValue>(ImmutableSortedDictionary<TKey, TValue> dictionary, TKey key, int site)
        where TKey : notnull
    {
        if (CanRecord(site)) RecordMissingKey(key, dictionary, static (d, k) => d.ContainsKey(k), static d => d.Keys, site);
        return dictionary[key];
    }

    public static bool SortedDictionaryTryGetValue<TKey, TValue>(SortedDictionary<TKey, TValue> dictionary, TKey key, out TValue value, int site)
        where TKey : notnull
    {
        var result = dictionary.TryGetValue(key, out value!);
        if (!result && CanRecord(site)) RecordKeyLookup(key, dictionary, static d => d.Keys, site);
        return result;
    }

    public static bool SortedDictionaryContainsKey<TKey, TValue>(SortedDictionary<TKey, TValue> dictionary, TKey key, int site)
        where TKey : notnull
    {
        var result = dictionary.ContainsKey(key);
        if (!result && CanRecord(site)) RecordKeyLookup(key, dictionary, static d => d.Keys, site);
        return result;
    }

    public static TValue SortedDictionaryGetItem<TKey, TValue>(SortedDictionary<TKey, TValue> dictionary, TKey key, int site)
        where TKey : notnull
    {
        if (CanRecord(site)) RecordMissingKey(key, dictionary, static (d, k) => d.ContainsKey(k), static d => d.Keys, site);
        return dictionary[key];
    }

    public static bool SortedListTryGetValue<TKey, TValue>(SortedList<TKey, TValue> dictionary, TKey key, out TValue value, int site)
        where TKey : notnull
    {
        var result = dictionary.TryGetValue(key, out value!);
        if (!result && CanRecord(site)) RecordKeyLookup(key, dictionary, static d => d.Keys, site);
        return result;
    }

    public static bool SortedListContainsKey<TKey, TValue>(SortedList<TKey, TValue> dictionary, TKey key, int site)
        where TKey : notnull
    {
        var result = dictionary.ContainsKey(key);
        if (!result && CanRecord(site)) RecordKeyLookup(key, dictionary, static d => d.Keys, site);
        return result;
    }

    public static TValue SortedListGetItem<TKey, TValue>(SortedList<TKey, TValue> dictionary, TKey key, int site)
        where TKey : notnull
    {
        if (CanRecord(site)) RecordMissingKey(key, dictionary, static (d, k) => d.ContainsKey(k), static d => d.Keys, site);
        return dictionary[key];
    }

    public static bool OrderedDictionaryTryGetValue<TKey, TValue>(System.Collections.Generic.OrderedDictionary<TKey, TValue> dictionary, TKey key, out TValue value, int site)
        where TKey : notnull
    {
        var result = dictionary.TryGetValue(key, out value!);
        if (!result && CanRecord(site)) RecordKeyLookup(key, dictionary, static d => d.Keys, site);
        return result;
    }

    public static bool OrderedDictionaryContainsKey<TKey, TValue>(System.Collections.Generic.OrderedDictionary<TKey, TValue> dictionary, TKey key, int site)
        where TKey : notnull
    {
        var result = dictionary.ContainsKey(key);
        if (!result && CanRecord(site)) RecordKeyLookup(key, dictionary, static d => d.Keys, site);
        return result;
    }

    public static TValue OrderedDictionaryGetItem<TKey, TValue>(System.Collections.Generic.OrderedDictionary<TKey, TValue> dictionary, TKey key, int site)
        where TKey : notnull
    {
        if (CanRecord(site)) RecordMissingKey(key, dictionary, static (d, k) => d.ContainsKey(k), static d => d.Keys, site);
        return dictionary[key];
    }

    public static TValue ConcurrentDictionaryGetItem<TKey, TValue>(ConcurrentDictionary<TKey, TValue> dictionary, TKey key, int site)
        where TKey : notnull
    {
        if (CanRecord(site)) RecordMissingKey(key, dictionary, static (d, k) => d.ContainsKey(k), static d => d.Keys, site);
        return dictionary[key];
    }

    public static bool DictionaryRemove<TKey, TValue>(Dictionary<TKey, TValue> dictionary, TKey key, int site)
        where TKey : notnull
    {
        var result = dictionary.Remove(key);
        if (!result && CanRecord(site)) RecordKeyLookup(key, dictionary, static d => d.Keys, site);
        return result;
    }

    public static bool DictionaryRemove<TKey, TValue>(Dictionary<TKey, TValue> dictionary, TKey key, out TValue value, int site)
        where TKey : notnull
    {
        var result = dictionary.Remove(key, out value!);
        if (!result && CanRecord(site)) RecordKeyLookup(key, dictionary, static d => d.Keys, site);
        return result;
    }

    public static bool IDictionaryRemove<TKey, TValue>(IDictionary<TKey, TValue> dictionary, TKey key, int site)
    {
        var result = dictionary.Remove(key);
        if (!result && CanRecord(site)) RecordKeyLookup(key, dictionary, static d => d.Keys, site);
        return result;
    }

    public static bool SortedDictionaryRemove<TKey, TValue>(SortedDictionary<TKey, TValue> dictionary, TKey key, int site)
        where TKey : notnull
    {
        var result = dictionary.Remove(key);
        if (!result && CanRecord(site)) RecordKeyLookup(key, dictionary, static d => d.Keys, site);
        return result;
    }

    public static bool ConcurrentDictionaryTryRemove<TKey, TValue>(ConcurrentDictionary<TKey, TValue> dictionary, TKey key, out TValue value, int site)
        where TKey : notnull
    {
        var result = dictionary.TryRemove(key, out value!);
        if (!result && CanRecord(site)) RecordKeyLookup(key, dictionary, static d => d.Keys, site);
        return result;
    }

    public static TValue? GetValueOrDefault<TKey, TValue>(IReadOnlyDictionary<TKey, TValue> dictionary, TKey key, int site)
    {
        var result = dictionary.GetValueOrDefault(key);
        if (CanRecord(site)) RecordMissingKey(key, dictionary, static (d, k) => d.ContainsKey(k), static d => d.Keys, site);
        return result;
    }

    public static TValue GetValueOrDefault<TKey, TValue>(IReadOnlyDictionary<TKey, TValue> dictionary, TKey key, TValue defaultValue, int site)
    {
        var result = dictionary.GetValueOrDefault(key, defaultValue);
        if (CanRecord(site)) RecordMissingKey(key, dictionary, static (d, k) => d.ContainsKey(k), static d => d.Keys, site);
        return result;
    }

    // Sets and lists

    public static bool ImmutableHashSetContains<T>(ImmutableHashSet<T> collection, T item, int site)
    {
        var result = collection.Contains(item);
        if (!result && CanRecord(site)) RecordKeyLookup(item, collection, static c => c, site);
        return result;
    }

    public static bool ImmutableSortedSetContains<T>(ImmutableSortedSet<T> collection, T item, int site)
    {
        var result = collection.Contains(item);
        if (!result && CanRecord(site)) RecordKeyLookup(item, collection, static c => c, site);
        return result;
    }

    public static bool SortedSetContains<T>(SortedSet<T> collection, T item, int site)
    {
        var result = collection.Contains(item);
        if (!result && CanRecord(site)) RecordKeyLookup(item, collection, static c => c, site);
        return result;
    }

    public static bool ImmutableListContains<T>(ImmutableList<T> collection, T item, int site)
    {
        var result = collection.Contains(item);
        if (!result && CanRecord(site)) RecordKeyLookup(item, collection, static c => c, site);
        return result;
    }

    public static bool ImmutableArrayContains<T>(in ImmutableArray<T> collection, T item, int site)
    {
        var result = collection.Contains(item);
        if (!result && CanRecord(site)) RecordKeyLookup(item, collection, static c => c, site);
        return result;
    }

    public static bool HashSetRemove<T>(HashSet<T> collection, T item, int site)
    {
        var result = collection.Remove(item);
        if (!result && CanRecord(site)) RecordKeyLookup(item, collection, static c => c, site);
        return result;
    }

    public static bool ICollectionRemove<T>(ICollection<T> collection, T item, int site)
    {
        var result = collection.Remove(item);
        if (!result && CanRecord(site)) RecordKeyLookup(item, collection, static c => c, site);
        return result;
    }

    public static bool ListRemove<T>(List<T> collection, T item, int site)
    {
        var result = collection.Remove(item);
        if (!result && CanRecord(site)) RecordKeyLookup(item, collection, static c => c, site);
        return result;
    }

    public static int ListIndexOf<T>(List<T> collection, T item, int site)
    {
        var result = collection.IndexOf(item);
        if (result < 0 && CanRecord(site)) RecordKeyLookup(item, collection, static c => c, site);
        return result;
    }

    public static int IListIndexOf<T>(IList<T> collection, T item, int site)
    {
        var result = collection.IndexOf(item);
        if (result < 0 && CanRecord(site)) RecordKeyLookup(item, collection, static c => c, site);
        return result;
    }

    public static int ImmutableArrayIndexOf<T>(in ImmutableArray<T> collection, T item, int site)
    {
        var result = collection.IndexOf(item);
        if (result < 0 && CanRecord(site)) RecordKeyLookup(item, collection, static c => c, site);
        return result;
    }

    // Non-generic collections: only string keys are recorded

    public static object? HashtableGetItem(Hashtable table, object key, int site)
    {
        var result = table[key];
        if (result is null && CanRecord(site)) RecordObjectKeyLookup(key, table, site);
        return result;
    }

    public static bool HashtableContains(Hashtable table, object key, int site)
    {
        var result = table.Contains(key);
        if (!result && CanRecord(site)) RecordObjectKeyLookup(key, table, site);
        return result;
    }

    public static bool HashtableContainsKey(Hashtable table, object key, int site)
    {
        var result = table.ContainsKey(key);
        if (!result && CanRecord(site)) RecordObjectKeyLookup(key, table, site);
        return result;
    }

    public static object? ObjectDictionaryGetItem(IDictionary dictionary, object key, int site)
    {
        var result = dictionary[key];
        if (result is null && CanRecord(site)) RecordObjectKeyLookup(key, dictionary, site);
        return result;
    }

    public static bool ObjectDictionaryContains(IDictionary dictionary, object key, int site)
    {
        var result = dictionary.Contains(key);
        if (!result && CanRecord(site)) RecordObjectKeyLookup(key, dictionary, site);
        return result;
    }

    public static string? NameValueCollectionGetItem(NameValueCollection collection, string? name, int site)
    {
        var result = collection[name];
        if (result is null && name is not null && CanRecord(site))
        {
            RecordKeyLookup(name, collection, static c => c.AllKeys!, site);
        }

        return result;
    }

    private static void RecordObjectKeyLookup(object key, IDictionary dictionary, int site)
    {
        if (key is string text)
        {
            RecordKeyLookup(text, dictionary, static d => d.Keys.OfType<string>(), site);
        }
    }

    // Enum values

    public static bool EnumIsDefined(Type enumType, object value, int site)
    {
        var result = Enum.IsDefined(enumType, value);
        if (!result && CanRecord(site)) RecordEnumValue(enumType, value, site);
        return result;
    }

    public static bool EnumIsDefinedGeneric<TEnum>(TEnum value, int site)
        where TEnum : struct, Enum
    {
        var result = Enum.IsDefined(value);
        if (!result && CanRecord(site)) RecordEnumValue(typeof(TEnum), value, site);
        return result;
    }

    public static TEnum EnumParseChars<TEnum>(ReadOnlySpan<char> value, int site)
        where TEnum : struct
    {
        if (CanRecord(site)) RecordEnumParse(typeof(TEnum), value.ToString(), ignoreCase: false, site);
        return Enum.Parse<TEnum>(value);
    }

    public static TEnum EnumParseCharsIgnoreCase<TEnum>(ReadOnlySpan<char> value, bool ignoreCase, int site)
        where TEnum : struct
    {
        if (CanRecord(site)) RecordEnumParse(typeof(TEnum), value.ToString(), ignoreCase, site);
        return Enum.Parse<TEnum>(value, ignoreCase);
    }

    public static bool EnumTryParseChars<TEnum>(ReadOnlySpan<char> value, out TEnum result, int site)
        where TEnum : struct
    {
        var success = Enum.TryParse(value, out result);
        if (!success && CanRecord(site)) RecordEnumParse(typeof(TEnum), value.ToString(), ignoreCase: false, site);
        return success;
    }

    public static bool EnumTryParseCharsIgnoreCase<TEnum>(ReadOnlySpan<char> value, bool ignoreCase, out TEnum result, int site)
        where TEnum : struct
    {
        var success = Enum.TryParse(value, ignoreCase, out result);
        if (!success && CanRecord(site)) RecordEnumParse(typeof(TEnum), value.ToString(), ignoreCase, site);
        return success;
    }

    private static void RecordEnumValue(Type enumType, object value, int site)
    {
        try
        {
            if (value is string name)
            {
                RecordKeyLookup(name, Enum.GetNames(enumType), site, ignoreCase: false);
                return;
            }

            var number = value is Enum ? Convert.ChangeType(value, Enum.GetUnderlyingType(enumType), CultureInfo.InvariantCulture) : value;
            RecordValueKeyLookup(number, [.. Enum.GetValuesAsUnderlyingType(enumType).Cast<object>()], site);
        }
        catch (Exception)
        {
            // Never change the behavior of the target
        }
    }

    // Keys that are not strings: integers are recorded as integers, the other values (GUIDs, dates) as in their comparisons

    private static void RecordValueKeyLookup<TKey>(TKey key, IReadOnlyList<TKey> keys, int site)
    {
        if (key is null)
            return;

        var isInteger = TryGetInteger(key, out var integer, out var size);
        foreach (var candidate in Rotate(keys, site, MaxValueKeyCandidates))
        {
            if (isInteger)
            {
                if (candidate is null || !TryGetInteger(candidate, out var other, out _) || other == integer)
                    continue;

                var entry = Allocate(site);
                if (entry is not null)
                {
                    SetIntegers(entry, site, CmpKind.KeyLookup, integer, other, size, result: false);
                }
            }
            else
            {
                RecordValues(key, candidate, CmpKind.Equal, result: false, site);
            }
        }
    }

    private static bool TryGetInteger(object value, out long integer, out byte size)
    {
        (integer, size) = value switch
        {
            byte v => (v, (byte)1),
            sbyte v => (v, (byte)1),
            short v => (v, (byte)2),
            ushort v => (v, (byte)2),
            char v => (v, (byte)2),
            int v => (v, (byte)4),
            uint v => (v, (byte)4),
            long v => (v, (byte)8),
            ulong v => (unchecked((long)v), (byte)8),
            _ => (0L, (byte)0),
        };
        return size > 0;
    }
}
