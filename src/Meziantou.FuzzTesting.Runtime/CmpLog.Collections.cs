using System.Collections.Concurrent;
using System.Collections.Frozen;

namespace Meziantou.FuzzTesting.Runtime;

// Lookups of string keys in collections (dictionaries, sets, lists, enum names). The comparison happens in the
// framework, through hash codes: the target only sees found / not found. On a miss, the wrappers record the key
// compared with a few keys of the collection (a different window at each call), so input-to-state can replace it.
// The wrappers are generic over the type arguments of the collection; they are used when the key type is a string, an
// integer, a char or a GUID.
public static partial class CmpLog
{
    internal const int MaxKeyCandidates = 4;
    internal const int MaxEnumeratedKeys = 4096;

    private static readonly ConcurrentDictionary<int, int> RotationPositions = new();

    // Dictionaries

    public static bool DictionaryTryGetValue<TKey, TValue>(Dictionary<TKey, TValue> dictionary, TKey key, out TValue value, int site)
        where TKey : notnull
    {
        var result = dictionary.TryGetValue(key, out value!);
        if (!result && CanRecord(site))
        {
            RecordKeyLookup(key, dictionary, static d => d.Keys, site);
        }

        return result;
    }

    public static bool DictionaryContainsKey<TKey, TValue>(Dictionary<TKey, TValue> dictionary, TKey key, int site)
        where TKey : notnull
    {
        var result = dictionary.ContainsKey(key);
        if (!result && CanRecord(site))
        {
            RecordKeyLookup(key, dictionary, static d => d.Keys, site);
        }

        return result;
    }

    public static TValue DictionaryGetItem<TKey, TValue>(Dictionary<TKey, TValue> dictionary, TKey key, int site)
        where TKey : notnull
    {
        if (CanRecord(site))
        {
            RecordMissingKey(key, dictionary, static (d, k) => d.ContainsKey(k), static d => d.Keys, site);
        }

        return dictionary[key];
    }

    public static bool IDictionaryTryGetValue<TKey, TValue>(IDictionary<TKey, TValue> dictionary, TKey key, out TValue value, int site)
    {
        var result = dictionary.TryGetValue(key, out value!);
        if (!result && CanRecord(site))
        {
            RecordKeyLookup(key, dictionary, static d => d.Keys, site);
        }

        return result;
    }

    public static bool IDictionaryContainsKey<TKey, TValue>(IDictionary<TKey, TValue> dictionary, TKey key, int site)
    {
        var result = dictionary.ContainsKey(key);
        if (!result && CanRecord(site))
        {
            RecordKeyLookup(key, dictionary, static d => d.Keys, site);
        }

        return result;
    }

    public static TValue IDictionaryGetItem<TKey, TValue>(IDictionary<TKey, TValue> dictionary, TKey key, int site)
    {
        if (CanRecord(site))
        {
            RecordMissingKey(key, dictionary, static (d, k) => d.ContainsKey(k), static d => d.Keys, site);
        }

        return dictionary[key];
    }

    public static bool IReadOnlyDictionaryTryGetValue<TKey, TValue>(IReadOnlyDictionary<TKey, TValue> dictionary, TKey key, out TValue value, int site)
    {
        var result = dictionary.TryGetValue(key, out value!);
        if (!result && CanRecord(site))
        {
            RecordKeyLookup(key, dictionary, static d => d.Keys, site);
        }

        return result;
    }

    public static bool IReadOnlyDictionaryContainsKey<TKey, TValue>(IReadOnlyDictionary<TKey, TValue> dictionary, TKey key, int site)
    {
        var result = dictionary.ContainsKey(key);
        if (!result && CanRecord(site))
        {
            RecordKeyLookup(key, dictionary, static d => d.Keys, site);
        }

        return result;
    }

    public static TValue IReadOnlyDictionaryGetItem<TKey, TValue>(IReadOnlyDictionary<TKey, TValue> dictionary, TKey key, int site)
    {
        if (CanRecord(site))
        {
            RecordMissingKey(key, dictionary, static (d, k) => d.ContainsKey(k), static d => d.Keys, site);
        }

        return dictionary[key];
    }

    public static bool ConcurrentDictionaryTryGetValue<TKey, TValue>(ConcurrentDictionary<TKey, TValue> dictionary, TKey key, out TValue value, int site)
        where TKey : notnull
    {
        var result = dictionary.TryGetValue(key, out value!);
        if (!result && CanRecord(site))
        {
            RecordKeyLookup(key, dictionary, static d => d.Keys, site);
        }

        return result;
    }

    public static bool ConcurrentDictionaryContainsKey<TKey, TValue>(ConcurrentDictionary<TKey, TValue> dictionary, TKey key, int site)
        where TKey : notnull
    {
        var result = dictionary.ContainsKey(key);
        if (!result && CanRecord(site))
        {
            RecordKeyLookup(key, dictionary, static d => d.Keys, site);
        }

        return result;
    }

    public static bool FrozenDictionaryTryGetValue<TKey, TValue>(FrozenDictionary<TKey, TValue> dictionary, TKey key, out TValue value, int site)
        where TKey : notnull
    {
        var result = dictionary.TryGetValue(key, out value!);
        if (!result && CanRecord(site))
        {
            RecordKeyLookup(key, dictionary, static d => d.Keys, site);
        }

        return result;
    }

    public static bool FrozenDictionaryContainsKey<TKey, TValue>(FrozenDictionary<TKey, TValue> dictionary, TKey key, int site)
        where TKey : notnull
    {
        var result = dictionary.ContainsKey(key);
        if (!result && CanRecord(site))
        {
            RecordKeyLookup(key, dictionary, static d => d.Keys, site);
        }

        return result;
    }

    // Sets and lists

    public static bool HashSetContains<T>(HashSet<T> set, T item, int site)
    {
        var result = set.Contains(item);
        if (!result && CanRecord(site))
        {
            RecordKeyLookup(item, set, static c => c, site);
        }

        return result;
    }

    public static bool ISetContains<T>(ISet<T> set, T item, int site)
    {
        var result = set.Contains(item);
        if (!result && CanRecord(site))
        {
            RecordKeyLookup(item, set, static c => c, site);
        }

        return result;
    }

    public static bool IReadOnlySetContains<T>(IReadOnlySet<T> set, T item, int site)
    {
        var result = set.Contains(item);
        if (!result && CanRecord(site))
        {
            RecordKeyLookup(item, set, static c => c, site);
        }

        return result;
    }

    public static bool FrozenSetContains<T>(FrozenSet<T> set, T item, int site)
    {
        var result = set.Contains(item);
        if (!result && CanRecord(site))
        {
            RecordKeyLookup(item, set, static c => c, site);
        }

        return result;
    }

    public static bool ICollectionContains<T>(ICollection<T> collection, T item, int site)
    {
        var result = collection.Contains(item);
        if (!result && CanRecord(site))
        {
            RecordKeyLookup(item, collection, static c => c, site);
        }

        return result;
    }

    public static bool ListContains<T>(List<T> list, T item, int site)
    {
        var result = list.Contains(item);
        if (!result && CanRecord(site))
        {
            RecordKeyLookup(item, list, static c => c, site);
        }

        return result;
    }

    public static bool EnumerableContainsString(IEnumerable<string> source, string value, int site)
    {
        var result = source.Contains(value);
        RecordEnumerableLookup(source, value, result, site);
        return result;
    }

    public static bool EnumerableContainsStringComparer(IEnumerable<string> source, string value, IEqualityComparer<string>? comparer, int site)
    {
        var result = source.Contains(value, comparer);
        RecordEnumerableLookup(source, value, result, site);
        return result;
    }

    public static int ArrayIndexOfString(string[] array, string value, int site)
    {
        var result = Array.IndexOf(array, value);
        if (result < 0 && CanRecord(site))
        {
            RecordKeyLookup(value, array, static c => c, site);
        }

        return result;
    }

    public static bool SpanContainsString(ReadOnlySpan<string> span, string value, int site)
    {
        var result = span.Contains(value);
        if (!result && CanRecord(site))
        {
            RecordKeyLookup(value, span.ToArray(), site, ignoreCase: false);
        }

        return result;
    }

    public static bool SpanContainsStringSpan(Span<string> span, string value, int site) => SpanContainsString(span, value, site);

    public static int SpanIndexOfString(ReadOnlySpan<string> span, string value, int site)
    {
        var result = span.IndexOf(value);
        if (result < 0 && CanRecord(site))
        {
            RecordKeyLookup(value, span.ToArray(), site, ignoreCase: false);
        }

        return result;
    }

    public static int SpanIndexOfStringSpan(Span<string> span, string value, int site) => SpanIndexOfString(span, value, site);

    // Enums

    public static object EnumParse(Type enumType, string value, int site)
    {
        RecordEnumParse(enumType, value, ignoreCase: false, site);
        return Enum.Parse(enumType, value);
    }

    public static object EnumParseIgnoreCase(Type enumType, string value, bool ignoreCase, int site)
    {
        RecordEnumParse(enumType, value, ignoreCase, site);
        return Enum.Parse(enumType, value, ignoreCase);
    }

    public static bool EnumTryParse(Type enumType, string? value, out object? result, int site)
    {
        var success = Enum.TryParse(enumType, value, out result);
        if (!success)
        {
            RecordEnumParse(enumType, value, ignoreCase: false, site);
        }

        return success;
    }

    public static bool EnumTryParseIgnoreCase(Type enumType, string? value, bool ignoreCase, out object? result, int site)
    {
        var success = Enum.TryParse(enumType, value, ignoreCase, out result);
        if (!success)
        {
            RecordEnumParse(enumType, value, ignoreCase, site);
        }

        return success;
    }

    public static TEnum EnumParseGeneric<TEnum>(string value, int site)
        where TEnum : struct
    {
        RecordEnumParse(typeof(TEnum), value, ignoreCase: false, site);
        return Enum.Parse<TEnum>(value);
    }

    public static TEnum EnumParseGenericIgnoreCase<TEnum>(string value, bool ignoreCase, int site)
        where TEnum : struct
    {
        RecordEnumParse(typeof(TEnum), value, ignoreCase, site);
        return Enum.Parse<TEnum>(value, ignoreCase);
    }

    public static bool EnumTryParseGeneric<TEnum>(string? value, out TEnum result, int site)
        where TEnum : struct
    {
        var success = Enum.TryParse(value, out result);
        if (!success)
        {
            RecordEnumParse(typeof(TEnum), value, ignoreCase: false, site);
        }

        return success;
    }

    public static bool EnumTryParseGenericIgnoreCase<TEnum>(string? value, bool ignoreCase, out TEnum result, int site)
        where TEnum : struct
    {
        var success = Enum.TryParse(value, ignoreCase, out result);
        if (!success)
        {
            RecordEnumParse(typeof(TEnum), value, ignoreCase, site);
        }

        return success;
    }

    private static void RecordEnumParse(Type enumType, string? value, bool ignoreCase, int site)
    {
        if (!CanRecord(site) || value is null)
            return;

        try
        {
            if (!enumType.IsEnum || Enum.TryParse(enumType, value, ignoreCase, out _))
                return;

            RecordKeyLookup(value, Enum.GetNames(enumType), site, ignoreCase);
        }
        catch (Exception)
        {
        }
    }

    private static void RecordEnumerableLookup(IEnumerable<string> source, string value, bool result, int site)
    {
        // Only materialized collections: enumerating a lazy sequence again could run code of the target twice
        if (!result && CanRecord(site) && source is ICollection<string> or IReadOnlyCollection<string>)
        {
            RecordKeyLookup(value, source, static c => c, site);
        }
    }

    // The recording code runs in the target: it must never change its behavior, so it swallows any exception (a custom
    // collection whose Keys throws, a collection modified by another thread…). The keys are read inside, through a
    // static lambda, so nothing is allocated when the cmp log is disabled.

    private static void RecordKeyLookup<TCollection, TKey>(TKey key, TCollection collection, Func<TCollection, IEnumerable<TKey>> getKeys, int site)
    {
        try
        {
            if (key is string text)
            {
                if (getKeys(collection) is IEnumerable<string> strings)
                {
                    RecordKeyLookup(text, strings, site, ignoreCase: false);
                }
            }
            else if (key is not null)
            {
                RecordValueKeyLookup(key, [.. getKeys(collection).Take(MaxEnumeratedKeys)], site);
            }
        }
        catch (Exception)
        {
        }
    }

    private static void RecordMissingKey<TCollection, TKey>(TKey key, TCollection collection, Func<TCollection, TKey, bool> contains, Func<TCollection, IEnumerable<TKey>> getKeys, int site)
    {
        try
        {
            if (key is not null && !contains(collection, key))
            {
                RecordKeyLookup(key, collection, getKeys, site);
            }
        }
        catch (Exception)
        {
            // The original call reports the error (null key…)
        }
    }

    /// <summary>Records <paramref name="key"/> compared with a few of <paramref name="keys"/>, a different window at each call.</summary>
    private static void RecordKeyLookup(string key, IEnumerable<string> keys, int site, bool ignoreCase)
    {
        if (!CanRecord(site))
            return;

        try
        {
            var list = new List<string>();
            foreach (var candidate in keys)
            {
                if (candidate is not null && candidate != key)
                {
                    list.Add(candidate);
                    if (list.Count >= MaxEnumeratedKeys)
                        break;
                }
            }

            foreach (var candidate in Rotate(list, site, MaxKeyCandidates))
            {
                String(key, candidate, site, CmpKind.KeyLookup, result: false, ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
            }
        }
        catch (Exception)
        {
        }
    }

    /// <summary>Returns <paramref name="count"/> items, starting after the items returned by the previous call for the site.</summary>
    internal static IEnumerable<T> Rotate<T>(IReadOnlyList<T> items, int site, int count)
    {
        if (items.Count == 0)
            yield break;

        count = Math.Min(count, items.Count);
        var start = 0;
        if (items.Count > count)
        {
            var end = RotationPositions.AddOrUpdate(site, static (_, count) => count, static (_, position, count) => position + count, count);
            start = (int)((uint)(end - count) % (uint)items.Count);
        }

        for (var i = 0; i < count; i++)
        {
            yield return items[(start + i) % items.Count];
        }
    }
}
