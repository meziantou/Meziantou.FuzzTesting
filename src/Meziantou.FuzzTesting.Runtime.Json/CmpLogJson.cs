using System.Buffers;
using System.ComponentModel;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;

namespace Meziantou.FuzzTesting.Runtime;

// System.Text.Json compares the property names in its own code. The wrappers record:
// - Utf8JsonReader.ValueTextEquals: the raw text of the token (as it is in the input) and the expected text;
// - JsonProperty.NameEquals: the name of the property and the expected name;
// - JsonElement / JsonObject lookups that fail: the missing name compared with names of the object, and the quoted
//   name for the dictionary;
// - JsonSerializer.Deserialize<T>: the quoted names of the properties of T for the dictionary, a few per call.
// The wrappers are in their own assembly, loaded in the context of the fuzz target (not shared with the agent like
// Meziantou.FuzzTesting.Runtime): they bind to the System.Text.Json of the target, which is an instrumented copy with
// --include System.Text.Json. They record through the shared CmpLog.
[EditorBrowsable(EditorBrowsableState.Never)]
public static class CmpLogJson
{
    public static bool JsonReaderValueTextEquals(ref Utf8JsonReader reader, string? text, int site)
    {
        var result = reader.ValueTextEquals(text);
        if (CmpLog.CanRecordSite(site) && text is not null)
        {
            RecordJsonToken(ref reader, Encoding.UTF8.GetBytes(text), result, site);
        }

        return result;
    }

    public static bool JsonReaderValueTextEqualsChars(ref Utf8JsonReader reader, ReadOnlySpan<char> text, int site)
    {
        var result = reader.ValueTextEquals(text);
        if (CmpLog.CanRecordSite(site))
        {
            RecordJsonToken(ref reader, Encoding.UTF8.GetBytes(text.ToString()), result, site);
        }

        return result;
    }

    public static bool JsonReaderValueTextEqualsBytes(ref Utf8JsonReader reader, ReadOnlySpan<byte> utf8Text, int site)
    {
        var result = reader.ValueTextEquals(utf8Text);
        if (CmpLog.CanRecordSite(site))
        {
            RecordJsonToken(ref reader, utf8Text.ToArray(), result, site);
        }

        return result;
    }

    public static bool JsonElementTryGetProperty(in JsonElement element, string propertyName, out JsonElement value, int site)
    {
        var result = element.TryGetProperty(propertyName, out value);
        if (!result && CmpLog.CanRecordSite(site))
        {
            RecordJsonProperty(element, propertyName, site);
        }

        return result;
    }

    public static bool JsonElementTryGetPropertyChars(in JsonElement element, ReadOnlySpan<char> propertyName, out JsonElement value, int site)
    {
        var result = element.TryGetProperty(propertyName, out value);
        if (!result && CmpLog.CanRecordSite(site))
        {
            RecordJsonProperty(element, propertyName.ToString(), site);
        }

        return result;
    }

    public static bool JsonElementTryGetPropertyBytes(in JsonElement element, ReadOnlySpan<byte> utf8PropertyName, out JsonElement value, int site)
    {
        var result = element.TryGetProperty(utf8PropertyName, out value);
        if (!result && CmpLog.CanRecordSite(site))
        {
            RecordJsonProperty(element, Encoding.UTF8.GetString(utf8PropertyName), site);
        }

        return result;
    }

    public static JsonElement JsonElementGetProperty(in JsonElement element, string propertyName, int site)
    {
        if (CmpLog.CanRecordSite(site))
        {
            RecordMissingJsonProperty(element, propertyName, static (e, name) => e.TryGetProperty(name, out _), site);
        }

        return element.GetProperty(propertyName);
    }

    public static JsonElement JsonElementGetPropertyChars(in JsonElement element, ReadOnlySpan<char> propertyName, int site)
    {
        if (CmpLog.CanRecordSite(site))
        {
            RecordMissingJsonProperty(element, propertyName.ToString(), static (e, name) => e.TryGetProperty(name.AsSpan(), out _), site);
        }

        return element.GetProperty(propertyName);
    }

    public static JsonElement JsonElementGetPropertyBytes(in JsonElement element, ReadOnlySpan<byte> utf8PropertyName, int site)
    {
        if (CmpLog.CanRecordSite(site))
        {
            var bytes = utf8PropertyName.ToArray();
            RecordMissingJsonProperty(element, bytes, static (e, name) => e.TryGetProperty(name, out _), site);
        }

        return element.GetProperty(utf8PropertyName);
    }

    public static bool JsonPropertyNameEquals(in JsonProperty property, string? text, int site)
    {
        var result = property.NameEquals(text);
        if (!result && CmpLog.CanRecordSite(site))
        {
            RecordJsonPropertyName(property, text, site);
        }

        return result;
    }

    public static bool JsonPropertyNameEqualsChars(in JsonProperty property, ReadOnlySpan<char> text, int site)
    {
        var result = property.NameEquals(text);
        if (!result && CmpLog.CanRecordSite(site))
        {
            RecordJsonPropertyName(property, text.ToString(), site);
        }

        return result;
    }

    public static bool JsonPropertyNameEqualsBytes(in JsonProperty property, ReadOnlySpan<byte> utf8Text, int site)
    {
        var result = property.NameEquals(utf8Text);
        if (!result && CmpLog.CanRecordSite(site))
        {
            RecordJsonPropertyName(property, Encoding.UTF8.GetString(utf8Text), site);
        }

        return result;
    }

    public static JsonNode? JsonNodeGetItem(JsonNode node, string propertyName, int site)
    {
        var result = node[propertyName];
        if (result is null && CmpLog.CanRecordSite(site) && node is JsonObject obj)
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
        if (!result && CmpLog.CanRecordSite(site))
        {
            RecordJsonObjectProperty(obj, propertyName, site);
        }

        return result;
    }

    public static bool JsonObjectContainsKey(JsonObject obj, string propertyName, int site)
    {
        var result = obj.ContainsKey(propertyName);
        if (!result && CmpLog.CanRecordSite(site))
        {
            RecordJsonObjectProperty(obj, propertyName, site);
        }

        return result;
    }

    public static TValue? JsonDeserialize<TValue>(string json, JsonSerializerOptions? options, int site)
    {
        if (CmpLog.CanRecordSite(site))
        {
            RecordJsonPropertyNames(typeof(TValue), options, typeInfo: null, site);
        }

        return JsonSerializer.Deserialize<TValue>(json, options);
    }

    public static TValue? JsonDeserializeBytes<TValue>(ReadOnlySpan<byte> utf8Json, JsonSerializerOptions? options, int site)
    {
        if (CmpLog.CanRecordSite(site))
        {
            RecordJsonPropertyNames(typeof(TValue), options, typeInfo: null, site);
        }

        return JsonSerializer.Deserialize<TValue>(utf8Json, options);
    }

    public static TValue? JsonDeserializeTypeInfo<TValue>(string json, JsonTypeInfo<TValue> jsonTypeInfo, int site)
    {
        if (CmpLog.CanRecordSite(site))
        {
            RecordJsonPropertyNames(typeof(TValue), options: null, jsonTypeInfo, site);
        }

        return JsonSerializer.Deserialize(json, jsonTypeInfo);
    }

    public static TValue? JsonDeserializeBytesTypeInfo<TValue>(ReadOnlySpan<byte> utf8Json, JsonTypeInfo<TValue> jsonTypeInfo, int site)
    {
        if (CmpLog.CanRecordSite(site))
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
            CmpLog.Memory(actual, expected, site, CmpKind.JsonProperty, result);
            if (!result)
            {
                CmpLog.DictionaryWord("\"" + Encoding.UTF8.GetString(expected) + "\"", site, CmpKind.JsonProperty);
            }
        }
        catch (Exception)
        {
        }
    }

    private static void RecordJsonPropertyName(JsonProperty property, string? expected, int site)
    {
        if (expected is null)
            return;

        try
        {
            CmpLog.DictionaryWord("\"" + expected + "\":", site, CmpKind.JsonProperty);
            CmpLog.String(property.Name, expected, site, CmpKind.JsonProperty, result: false);
        }
        catch (Exception)
        {
            // Invalid UTF-8 in the name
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

            CmpLog.DictionaryWord("\"" + propertyName + "\":", site, CmpKind.JsonProperty);
            var names = new List<string>();
            foreach (var property in element.EnumerateObject())
            {
                if (TryGetName(property) is { } name)
                {
                    names.Add(name);
                    if (names.Count >= CmpLog.MaxEnumeratedKeys)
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
            CmpLog.DictionaryWord("\"" + propertyName + "\":", site, CmpKind.JsonProperty);
            var names = new List<string>();
            foreach (var property in obj)
            {
                names.Add(property.Key);
                if (names.Count >= CmpLog.MaxEnumeratedKeys)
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
        foreach (var name in CmpLog.Rotate(names, site, CmpLog.MaxKeyCandidates - 1))
        {
            if (name != propertyName)
            {
                CmpLog.String(name, propertyName, site, CmpKind.JsonProperty, result: false);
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
            foreach (var name in CmpLog.Rotate(names, site, CmpLog.MaxDictionaryWordsPerCall))
            {
                CmpLog.DictionaryWord(name, site, CmpKind.JsonProperty);
            }
        }
        catch (Exception)
        {
            // No metadata for the type (reflection disabled, unsupported type): Deserialize reports it
        }
    }
}
