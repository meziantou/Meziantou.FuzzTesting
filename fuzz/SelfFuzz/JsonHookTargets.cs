using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Meziantou.FuzzTesting;
using Meziantou.FuzzTesting.Runtime;

namespace SelfFuzz;

public static class JsonHookTargets
{
    private const string Sample = """{"Name":"a","b":{"Count":1},"\u0062c":[1,null]}""";

    private delegate T ReaderFunc<T>(ref Utf8JsonReader reader);

    private delegate T ReaderHook<T>(ref Utf8JsonReader reader, int site);

    private sealed record Item(string? Name, int Count, Item? Child, int[]? Values);

    /// <summary>The hooks of the JSON documents, nodes and serializer do what the methods do.</summary>
    [FuzzTarget(MaxLength = 256)]
    [FuzzSeed("\0Name\\ " + Sample)]
    [FuzzSeed("\u0001missing\\ " + Sample)]
    [FuzzSeed("\u0002bc\\ " + Sample)]
    public static void Documents(FuzzInput input)
    {
        var name = ReadName(input);
        var json = input.ReadRemainingBytes();
        var utf8Name = LosslessUtf8Encoding.Instance.GetBytes(name ?? "");
        var text = LosslessUtf8Encoding.Instance.GetString(json);

        var options = new JsonSerializerOptions { TypeInfoResolver = new DefaultJsonTypeInfoResolver(), PropertyNameCaseInsensitive = true };
        var typeInfo = (JsonTypeInfo<Item>)options.GetTypeInfo(typeof(Item));
        HookAssert.Same("Deserialize", () => Deserialize(JsonSerializer.Deserialize<Item>(text)), site => Deserialize(CmpLogJson.JsonDeserialize<Item>(text, options: null, site)));
        HookAssert.Same("Deserialize", () => Deserialize(JsonSerializer.Deserialize<Item>(text, options)), site => Deserialize(CmpLogJson.JsonDeserialize<Item>(text, options, site)));
        HookAssert.Same("Deserialize", () => Deserialize(JsonSerializer.Deserialize<Item>(json)), site => Deserialize(CmpLogJson.JsonDeserializeBytes<Item>(json, options: null, site)));
        HookAssert.Same("Deserialize", () => Deserialize(JsonSerializer.Deserialize(text, typeInfo)), site => Deserialize(CmpLogJson.JsonDeserializeTypeInfo(text, typeInfo, site)));
        HookAssert.Same("Deserialize", () => Deserialize(JsonSerializer.Deserialize(json, typeInfo)), site => Deserialize(CmpLogJson.JsonDeserializeBytesTypeInfo(json, typeInfo, site)));

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return;
        }

        using (document)
        {
            var element = document.RootElement;
            HookAssert.Same("TryGetProperty", () => (element.TryGetProperty(name!, out var r), r), site => (CmpLogJson.JsonElementTryGetProperty(element, name!, out var r, site), r));
            HookAssert.Same("TryGetProperty", () => (element.TryGetProperty(name.AsSpan(), out var r), r), site => (CmpLogJson.JsonElementTryGetPropertyChars(element, name, out var r, site), r));
            HookAssert.Same("TryGetProperty", () => (element.TryGetProperty(utf8Name, out var r), r), site => (CmpLogJson.JsonElementTryGetPropertyBytes(element, utf8Name, out var r, site), r));
            HookAssert.Same("GetProperty", () => element.GetProperty(name!), site => CmpLogJson.JsonElementGetProperty(element, name!, site));
            HookAssert.Same("GetProperty", () => element.GetProperty(name.AsSpan()), site => CmpLogJson.JsonElementGetPropertyChars(element, name, site));
            HookAssert.Same("GetProperty", () => element.GetProperty(utf8Name), site => CmpLogJson.JsonElementGetPropertyBytes(element, utf8Name, site));
            if (element.ValueKind is JsonValueKind.Object)
            {
                foreach (var property in element.EnumerateObject())
                {
                    HookAssert.Same("NameEquals", () => property.NameEquals(name), site => CmpLogJson.JsonPropertyNameEquals(property, name, site));
                    HookAssert.Same("NameEquals", () => property.NameEquals(name.AsSpan()), site => CmpLogJson.JsonPropertyNameEqualsChars(property, name, site));
                    HookAssert.Same("NameEquals", () => property.NameEquals(utf8Name), site => CmpLogJson.JsonPropertyNameEqualsBytes(property, utf8Name, site));
                }
            }
        }

        // The nodes are created on the first access: each call has its own object
        HookAssert.Same("JsonNode[]", () => GetText(JsonNode.Parse(json)![name!]), site => GetText(CmpLogJson.JsonNodeGetItem(JsonNode.Parse(json)!, name!, site)));
        if (JsonNode.Parse(json) is JsonObject)
        {
            HookAssert.Same("TryGetPropertyValue", () => (ParseObject().TryGetPropertyValue(name!, out var r), GetText(r)), site => (CmpLogJson.JsonObjectTryGetPropertyValue(ParseObject(), name!, out var r, site), GetText(r)));
            HookAssert.Same("ContainsKey", () => ParseObject().ContainsKey(name!), site => CmpLogJson.JsonObjectContainsKey(ParseObject(), name!, site));
        }

        JsonObject ParseObject() => (JsonObject)JsonNode.Parse(json)!;

        static string? GetText(JsonNode? node) => node?.ToJsonString();

        static string Deserialize(Item? item) => JsonSerializer.Serialize(item);
    }

    /// <summary>The hooks of <see cref="Utf8JsonReader"/> do what the methods do, for each token, and don't move the reader.</summary>
    [FuzzTarget(MaxLength = 256)]
    [FuzzSeed("\0Name\\ " + Sample)]
    [FuzzSeed("\u0001missing\\ " + Sample)]
    [FuzzSeed("\u0002bc\\ " + Sample)]
    public static void Readers(FuzzInput input)
    {
        var name = ReadName(input);
        var json = input.ReadRemainingBytes();
        var utf8Name = LosslessUtf8Encoding.Instance.GetBytes(name ?? "");
        for (var position = 0; ; position++)
        {
            var reader = new Utf8JsonReader(json);
            try
            {
                for (var i = 0; i < position; i++)
                {
                    if (!reader.Read())
                        return;
                }
            }
            catch (JsonException)
            {
                return;
            }

            Same(position, (ref r) => r.ValueTextEquals(name), (ref r, site) => CmpLogJson.JsonReaderValueTextEquals(ref r, name, site));
            Same(position, (ref r) => r.ValueTextEquals(name.AsSpan()), (ref r, site) => CmpLogJson.JsonReaderValueTextEqualsChars(ref r, name, site));
            Same(position, (ref r) => r.ValueTextEquals(utf8Name), (ref r, site) => CmpLogJson.JsonReaderValueTextEqualsBytes(ref r, utf8Name, site));
        }

        void Same<T>(int position, ReaderFunc<T> method, ReaderHook<T> hook)
        {
            HookAssert.Same("ValueTextEquals", () => Run(method), site => Run((ref r) => hook(ref r, site)));

            (T, long, JsonTokenType) Run(ReaderFunc<T> function)
            {
                var reader = new Utf8JsonReader(json);
                for (var i = 0; i < position; i++)
                {
                    reader.Read();
                }

                return (function(ref reader), reader.BytesConsumed, reader.TokenType);
            }
        }
    }

    private static string? ReadName(FuzzInput input)
    {
        var isNull = input.ReadByte() == 255;
        var name = input.ReadString(encoding: LosslessUtf8Encoding.Instance);
        return isNull ? null : name;
    }
}
