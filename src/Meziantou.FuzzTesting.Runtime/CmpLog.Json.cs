using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;

namespace Meziantou.FuzzTesting.Runtime;

// System.Text.Json compares the property names in its own code. The wrappers record:
// - Utf8JsonReader.ValueTextEquals: the raw text of the token (as it is in the input) and the expected text;
// - JsonElement / JsonObject lookups that fail: the missing name compared with names of the object, and the quoted
//   name for the dictionary;
// - JsonSerializer.Deserialize<T>: the quoted names of the properties of T for the dictionary, a few per call.
public static partial class CmpLog
{
    public static bool JsonReaderValueTextEquals(ref Utf8JsonReader reader, string? text, int site)
    {
        var result = reader.ValueTextEquals(text);
        if (CanRecord(site) && text is not null)
        {
            RecordJsonToken(ref reader, Encoding.UTF8.GetBytes(text), result, site);
        }

        return result;
    }

    public static bool JsonReaderValueTextEqualsChars(ref Utf8JsonReader reader, ReadOnlySpan<char> text, int site)
    {
        var result = reader.ValueTextEquals(text);
        if (CanRecord(site))
        {
            RecordJsonToken(ref reader, Encoding.UTF8.GetBytes(text.ToString()), result, site);
        }

        return result;
    }

    public static bool JsonReaderValueTextEqualsBytes(ref Utf8JsonReader reader, ReadOnlySpan<byte> utf8Text, int site)
    {
        var result = reader.ValueTextEquals(utf8Text);
        if (CanRecord(site))
        {
            RecordJsonToken(ref reader, utf8Text.ToArray(), result, site);
        }

        return result;
    }

    public static bool JsonElementTryGetProperty(in JsonElement element, string propertyName, out JsonElement value, int site)
    {
        var result = element.TryGetProperty(propertyName, out value);
        if (!result && CanRecord(site))
        {
            RecordJsonProperty(element, propertyName, site);
        }

        return result;
    }

    public static bool JsonElementTryGetPropertyChars(in JsonElement element, ReadOnlySpan<char> propertyName, out JsonElement value, int site)
    {
        var result = element.TryGetProperty(propertyName, out value);
        if (!result && CanRecord(site))
        {
            RecordJsonProperty(element, propertyName.ToString(), site);
        }

        return result;
    }

    public static bool JsonElementTryGetPropertyBytes(in JsonElement element, ReadOnlySpan<byte> utf8PropertyName, out JsonElement value, int site)
    {
        var result = element.TryGetProperty(utf8PropertyName, out value);
        if (!result && CanRecord(site))
        {
            RecordJsonProperty(element, Encoding.UTF8.GetString(utf8PropertyName), site);
        }

        return result;
    }

    public static JsonElement JsonElementGetProperty(in JsonElement element, string propertyName, int site)
    {
        if (CanRecord(site))
        {
            RecordMissingJsonProperty(element, propertyName, static (e, name) => e.TryGetProperty(name, out _), site);
        }

        return element.GetProperty(propertyName);
    }

    public static JsonElement JsonElementGetPropertyChars(in JsonElement element, ReadOnlySpan<char> propertyName, int site)
    {
        if (CanRecord(site))
        {
            RecordMissingJsonProperty(element, propertyName.ToString(), static (e, name) => e.TryGetProperty(name.AsSpan(), out _), site);
        }

        return element.GetProperty(propertyName);
    }

    public static JsonElement JsonElementGetPropertyBytes(in JsonElement element, ReadOnlySpan<byte> utf8PropertyName, int site)
    {
        if (CanRecord(site))
        {
            var bytes = utf8PropertyName.ToArray();
            RecordMissingJsonProperty(element, bytes, static (e, name) => e.TryGetProperty(name, out _), site);
        }

        return element.GetProperty(utf8PropertyName);
    }

    public static JsonNode? JsonNodeGetItem(JsonNode node, string propertyName, int site)
    {
        var result = node[propertyName];
        if (result is null && CanRecord(site) && node is JsonObject obj)
        {
            try
            {
                if (!obj.ContainsKey(propertyName))
                {
                    RecordJsonObjectProperty(obj, propertyName, site);
                }
            }
            catch (Exception)
            {
            }
        }

        return result;
    }

    public static bool JsonObjectTryGetPropertyValue(JsonObject obj, string propertyName, out JsonNode? jsonNode, int site)
    {
        var result = obj.TryGetPropertyValue(propertyName, out jsonNode);
        if (!result && CanRecord(site))
        {
            RecordJsonObjectProperty(obj, propertyName, site);
        }

        return result;
    }

    public static bool JsonObjectContainsKey(JsonObject obj, string propertyName, int site)
    {
        var result = obj.ContainsKey(propertyName);
        if (!result && CanRecord(site))
        {
            RecordJsonObjectProperty(obj, propertyName, site);
        }

        return result;
    }

    public static TValue? JsonDeserialize<TValue>(string json, JsonSerializerOptions? options, int site)
    {
        if (CanRecord(site))
        {
            RecordJsonPropertyNames(typeof(TValue), options, typeInfo: null, site);
        }

        return JsonSerializer.Deserialize<TValue>(json, options);
    }

    public static TValue? JsonDeserializeBytes<TValue>(ReadOnlySpan<byte> utf8Json, JsonSerializerOptions? options, int site)
    {
        if (CanRecord(site))
        {
            RecordJsonPropertyNames(typeof(TValue), options, typeInfo: null, site);
        }

        return JsonSerializer.Deserialize<TValue>(utf8Json, options);
    }

    public static TValue? JsonDeserializeTypeInfo<TValue>(string json, JsonTypeInfo<TValue> jsonTypeInfo, int site)
    {
        if (CanRecord(site))
        {
            RecordJsonPropertyNames(typeof(TValue), options: null, jsonTypeInfo, site);
        }

        return JsonSerializer.Deserialize(json, jsonTypeInfo);
    }

    public static TValue? JsonDeserializeBytesTypeInfo<TValue>(ReadOnlySpan<byte> utf8Json, JsonTypeInfo<TValue> jsonTypeInfo, int site)
    {
        if (CanRecord(site))
        {
            RecordJsonPropertyNames(typeof(TValue), options: null, jsonTypeInfo, site);
        }

        return JsonSerializer.Deserialize(utf8Json, jsonTypeInfo);
    }

    // The recording code runs in the target: it must never change its behavior, so it swallows any exception
    // (JsonDocument accepts invalid UTF-8 in property names, and reading such a name as a string throws).

    private static void RecordJsonToken(ref Utf8JsonReader reader, byte[] expected, bool result, int site)
    {
        try
        {
            if (reader.TokenType is not (JsonTokenType.PropertyName or JsonTokenType.String))
                return;

            // The raw text, as it is in the input (escaped)
            var actual = reader.HasValueSequence ? reader.ValueSequence.ToArray() : reader.ValueSpan;
            Memory(actual, expected, site, CmpKind.JsonProperty, result);
            if (!result)
            {
                RecordDictionaryWord("\"" + Encoding.UTF8.GetString(expected) + "\"", site, CmpKind.JsonProperty);
            }
        }
        catch (Exception)
        {
        }
    }

    private static void RecordMissingJsonProperty<TName>(JsonElement element, TName name, Func<JsonElement, TName, bool> tryGetProperty, int site)
    {
        try
        {
            if (element.ValueKind == JsonValueKind.Object && !tryGetProperty(element, name))
            {
                RecordJsonProperty(element, name as string ?? Encoding.UTF8.GetString((byte[])(object)name!), site);
            }
        }
        catch (Exception)
        {
            // The original call reports the error (disposed document…)
        }
    }

    private static void RecordJsonProperty(JsonElement element, string propertyName, int site)
    {
        try
        {
            if (element.ValueKind != JsonValueKind.Object)
                return;

            RecordDictionaryWord("\"" + propertyName + "\":", site, CmpKind.JsonProperty);
            var names = new List<string>();
            foreach (var property in element.EnumerateObject())
            {
                if (TryGetName(property) is { } name)
                {
                    names.Add(name);
                    if (names.Count >= MaxEnumeratedKeys)
                        break;
                }
            }

            RecordPropertyNames(propertyName, names, site);
        }
        catch (Exception)
        {
        }

        static string? TryGetName(JsonProperty property)
        {
            try
            {
                return property.Name;
            }
            catch (InvalidOperationException)
            {
                // Invalid UTF-8 in the name
                return null;
            }
        }
    }

    private static void RecordJsonObjectProperty(JsonObject obj, string propertyName, int site)
    {
        try
        {
            RecordDictionaryWord("\"" + propertyName + "\":", site, CmpKind.JsonProperty);
            var names = new List<string>();
            foreach (var property in obj)
            {
                names.Add(property.Key);
                if (names.Count >= MaxEnumeratedKeys)
                    break;
            }

            RecordPropertyNames(propertyName, names, site);
        }
        catch (Exception)
        {
        }
    }

    private static void RecordPropertyNames(string propertyName, List<string> names, int site)
    {
        // An existing name of the object, replaced by the missing one. Fewer than the keys of a collection: the
        // quoted name above uses a slot of the site
        foreach (var name in Rotate(names, site, MaxKeyCandidates - 1))
        {
            if (name != propertyName)
            {
                String(name, propertyName, site, CmpKind.JsonProperty, result: false);
            }
        }
    }

    private static void RecordJsonPropertyNames(Type type, JsonSerializerOptions? options, JsonTypeInfo? typeInfo, int site)
    {
        try
        {
            typeInfo ??= (options ?? JsonSerializerOptions.Default).GetTypeInfo(type);
            if (typeInfo.Kind != JsonTypeInfoKind.Object)
                return;

            var names = typeInfo.Properties.Select(property => "\"" + property.Name + "\":").ToList();
            foreach (var name in Rotate(names, site, MaxRegexLiteralsPerCall))
            {
                RecordDictionaryWord(name, site, CmpKind.JsonProperty);
            }
        }
        catch (Exception)
        {
            // No metadata for the type (reflection disabled, unsupported type): Deserialize reports it
        }
    }
}
