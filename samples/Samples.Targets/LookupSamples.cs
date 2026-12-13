using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Globalization;
using System.Net;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Samples.Targets;

/// <summary>
/// Calls the methods redirected to CmpLog wrappers (collections, enums, JSON, parsing, string overloads). Tests run
/// them before and after instrumentation: the results must be identical, and every call must be redirected.
/// </summary>
public static class LookupSamples
{
    public enum Color
    {
        Red,
        Green,
        Blue,
    }

    public sealed class Person
    {
        public string? Name { get; set; }

        public int Age { get; set; }
    }

    private static readonly Dictionary<string, int> Keywords = new(StringComparer.Ordinal) { ["select"] = 1, ["insert"] = 2, ["update"] = 3, ["delete"] = 4, ["create"] = 5 };

    private static readonly Dictionary<string, string> Texts = new(StringComparer.Ordinal) { ["host"] = "a", ["port"] = "b" };

    /// <summary>Collections whose values are strings too.</summary>
    public static string StringValues(string value)
    {
        var result = new StringBuilder();
        result.Append(Texts.TryGetValue(value, out var text) ? text : "-");
        result.Append(Texts.ContainsKey(value) ? 'a' : 'b');
        result.Append(Catch(() => Texts[value]));
        IDictionary<string, string> dictionary = Texts;
        result.Append(dictionary.TryGetValue(value, out text) ? text : "-");
        IReadOnlyDictionary<string, string> readOnly = Texts;
        result.Append(readOnly.TryGetValue(value, out text) ? text : "-");
        result.Append(new ConcurrentDictionary<string, string>(Texts).TryGetValue(value, out text) ? text : "-");
        result.Append(Texts.ToFrozenDictionary().TryGetValue(value, out text) ? text : "-");
        return result.ToString();
    }

    public static string Collections(string value)
    {
        var result = new StringBuilder();
        result.Append(Keywords.TryGetValue(value, out var id) ? id : 0);
        result.Append(Keywords.ContainsKey(value) ? 'a' : 'b');
        result.Append(Catch(() => Keywords[value]));

        IDictionary<string, int> dictionary = Keywords;
        result.Append(dictionary.TryGetValue(value, out id) ? id : 0);
        result.Append(dictionary.ContainsKey(value) ? 'a' : 'b');
        result.Append(Catch(() => dictionary[value]));

        IReadOnlyDictionary<string, int> readOnly = Keywords;
        result.Append(readOnly.TryGetValue(value, out id) ? id : 0);
        result.Append(readOnly.ContainsKey(value) ? 'a' : 'b');
        result.Append(Catch(() => readOnly[value]));

        var concurrent = new ConcurrentDictionary<string, int>(Keywords);
        result.Append(concurrent.TryGetValue(value, out id) ? id : 0);
        result.Append(concurrent.ContainsKey(value) ? 'a' : 'b');

        var frozen = Keywords.ToFrozenDictionary();
        result.Append(frozen.TryGetValue(value, out id) ? id : 0);
        result.Append(frozen.ContainsKey(value) ? 'a' : 'b');

        var set = new HashSet<string>(Keywords.Keys);
        result.Append(set.Contains(value) ? 'a' : 'b');
        IReadOnlySet<string> readOnlySet = set;
        result.Append(readOnlySet.Contains(value) ? 'a' : 'b');
        ICollection<string> collection = set;
        result.Append(collection.Contains(value) ? 'a' : 'b');
        result.Append(set.ToFrozenSet().Contains(value) ? 'a' : 'b');
        var list = Keywords.Keys.ToList();
        result.Append(list.Contains(value) ? 'a' : 'b');
        IEnumerable<string> enumerable = list;
        result.Append(enumerable.Contains(value) ? 'a' : 'b');
        result.Append(enumerable.Contains(value, StringComparer.OrdinalIgnoreCase) ? 'a' : 'b');
        var array = list.ToArray();
        result.Append(Array.IndexOf(array, value));
        result.Append(array.Contains(value) ? 'a' : 'b');

        result.Append(Enum.TryParse<Color>(value, out var color) ? color : "-");
        result.Append(Enum.TryParse<Color>(value, ignoreCase: true, out color) ? color : "-");
        result.Append(Enum.TryParse(typeof(Color), value, out var boxed) ? boxed : "-");
        result.Append(Enum.TryParse(typeof(Color), value, ignoreCase: true, out boxed) ? boxed : "-");
        result.Append(Catch(() => Enum.Parse<Color>(value)));
        result.Append(Catch(() => Enum.Parse<Color>(value, ignoreCase: true)));
        result.Append(Catch(() => Enum.Parse(typeof(Color), value)));
        result.Append(Catch(() => Enum.Parse(typeof(Color), value, ignoreCase: true)));
        return result.ToString();
    }

    public static string Strings(string value)
    {
        var result = new StringBuilder();
        result.Append(string.Compare(value, "abc", ignoreCase: true));
        result.Append(string.Compare(value, "abc", CultureInfo.InvariantCulture, CompareOptions.IgnoreCase));
        result.Append(value.IndexOf("b", 0, StringComparison.Ordinal));
        result.Append(value.IndexOf("b", 0));
        result.Append(value.LastIndexOf("b"));
        result.Append(value.LastIndexOf("b", StringComparison.Ordinal));
        var span = value.AsSpan();
        result.Append(span.EndsWith("bc".AsSpan()) ? 'a' : 'b');
        result.Append(span.IndexOf("bc".AsSpan()));
        result.Append(span.SequenceCompareTo("abc".AsSpan()));
        result.Append(span.EndsWith("BC", StringComparison.OrdinalIgnoreCase) ? 'a' : 'b');
        result.Append(span.Contains("BC", StringComparison.OrdinalIgnoreCase) ? 'a' : 'b');
        result.Append(span.IndexOf("BC", StringComparison.OrdinalIgnoreCase));
        Span<char> buffer = value.ToCharArray();
        result.Append(buffer.EndsWith("bc".AsSpan()) ? 'a' : 'b');
        result.Append(buffer.StartsWith("ab".AsSpan()) ? 'a' : 'b');
        result.Append(buffer.IndexOf("bc".AsSpan()));
        result.Append(Encoding.UTF8.GetBytes(value).AsSpan().SequenceCompareTo("abc"u8));
        result.Append(StringComparer.OrdinalIgnoreCase.Equals(value, "ABC") ? 'a' : 'b');
        result.Append(StringComparer.Ordinal.Compare(value, "abc"));
        IEqualityComparer<string> comparer = StringComparer.Ordinal;
        result.Append(comparer.Equals(value, "abc") ? 'a' : 'b');
        result.Append(EqualityComparer<string>.Default.Equals(value, "abc") ? 'a' : 'b');

        var regex = new Regex("b+c");
        result.Append(regex.IsMatch(value, 0) ? 'a' : 'b');
        result.Append(regex.Match(value, 0).Success ? 'a' : 'b');
        result.Append(regex.Count(value));
        result.Append(regex.Count(value.AsSpan()));
        result.Append(Regex.Count(value, "b+c"));
        result.Append(Regex.Count(value, "b+c", RegexOptions.IgnoreCase));
        result.Append(regex.Matches(value).Count);
        result.Append(Regex.Matches(value, "b+c").Count);
        result.Append(Regex.Matches(value, "b+c", RegexOptions.IgnoreCase).Count);
        foreach (var match in regex.EnumerateMatches(value.AsSpan()))
        {
            result.Append(match.Index);
        }

        foreach (var match in Regex.EnumerateMatches(value.AsSpan(), "b+c"))
        {
            result.Append(match.Index);
        }

        return result.ToString();
    }

    public static string Json(string value)
    {
        var result = new StringBuilder();
        var json = "{\"" + value + "\":1,\"other\":2}";
        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(json));
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.PropertyName)
            {
                result.Append(reader.ValueTextEquals("name") ? 'a' : 'b');
                result.Append(reader.ValueTextEquals("name".AsSpan()) ? 'a' : 'b');
                result.Append(reader.ValueTextEquals("name"u8) ? 'a' : 'b');
            }
        }

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        foreach (var item in root.EnumerateObject())
        {
            result.Append(item.NameEquals("name") ? 'a' : 'b');
            result.Append(item.NameEquals("name".AsSpan()) ? 'a' : 'b');
            result.Append(item.NameEquals("name"u8) ? 'a' : 'b');
        }

        result.Append(root.TryGetProperty("name", out var property) ? property.GetInt32() : 0);
        result.Append(root.TryGetProperty("name".AsSpan(), out property) ? property.GetInt32() : 0);
        result.Append(root.TryGetProperty("name"u8, out property) ? property.GetInt32() : 0);
        result.Append(Catch(() => root.GetProperty("name").GetInt32()));
        result.Append(Catch(() => root.GetProperty("name".AsSpan()).GetInt32()));
        result.Append(Catch(() => root.GetProperty("name"u8).GetInt32()));

        var node = JsonNode.Parse(json)!;
        result.Append(node["name"]?.GetValue<int>() ?? 0);
        var obj = node.AsObject();
        result.Append(obj.TryGetPropertyValue("name", out var child) ? child!.GetValue<int>() : 0);
        result.Append(obj.ContainsKey("name") ? 'a' : 'b');

        var person = JsonSerializer.Deserialize<Person>("{\"Name\":\"" + value + "\",\"Age\":3}", (JsonSerializerOptions?)null);
        result.Append(person?.Name).Append(person?.Age);
        person = JsonSerializer.Deserialize<Person>(Encoding.UTF8.GetBytes("{\"Age\":4}").AsSpan(), (JsonSerializerOptions?)null);
        result.Append(person?.Age);
        return result.ToString();
    }

    public static string Parsing(string value)
    {
        var result = new StringBuilder();
        var invariant = CultureInfo.InvariantCulture;
        result.Append(DateTime.TryParse(value, out var date) ? date.Ticks : 0);
        result.Append(DateTime.TryParse(value, invariant, DateTimeStyles.None, out date) ? date.Ticks : 0);
        result.Append(DateTime.TryParseExact(value, "yyyy-MM-dd", invariant, DateTimeStyles.None, out date) ? date.Ticks : 0);
        result.Append(DateTime.TryParseExact(value, ["yyyyMMdd", "yyyy-MM-dd"], invariant, DateTimeStyles.None, out date) ? date.Ticks : 0);
        result.Append(Catch(() => DateTime.Parse(value).Ticks));
        result.Append(Catch(() => DateTime.Parse(value, invariant).Ticks));
        result.Append(Catch(() => DateTime.ParseExact(value, "yyyy-MM-dd", invariant).Ticks));
        result.Append(Catch(() => DateTime.ParseExact(value, "yyyy-MM-dd", invariant, DateTimeStyles.None).Ticks));
        result.Append(DateTimeOffset.TryParse(value, out var offset) ? offset.Ticks : 0);
        result.Append(DateTimeOffset.TryParse(value, invariant, DateTimeStyles.None, out offset) ? offset.Ticks : 0);
        result.Append(DateTimeOffset.TryParseExact(value, "yyyy-MM-dd", invariant, DateTimeStyles.AssumeUniversal, out offset) ? offset.Ticks : 0);
        result.Append(DateTimeOffset.TryParseExact(value, ["yyyyMMdd"], invariant, DateTimeStyles.AssumeUniversal, out offset) ? offset.Ticks : 0);
        result.Append(Catch(() => DateTimeOffset.Parse(value).Ticks));
        result.Append(Catch(() => DateTimeOffset.Parse(value, invariant).Ticks));
        result.Append(Catch(() => DateTimeOffset.ParseExact(value, "yyyy-MM-dd", invariant).Ticks));
        result.Append(Catch(() => DateTimeOffset.ParseExact(value, "yyyy-MM-dd", invariant, DateTimeStyles.AssumeUniversal).Ticks));
        result.Append(DateOnly.TryParse(value, out var dateOnly) ? dateOnly.DayNumber : 0);
        result.Append(DateOnly.TryParseExact(value, "yyyy-MM-dd", out dateOnly) ? dateOnly.DayNumber : 0);
        result.Append(DateOnly.TryParseExact(value, "yyyy-MM-dd", invariant, DateTimeStyles.None, out dateOnly) ? dateOnly.DayNumber : 0);
        result.Append(Catch(() => DateOnly.Parse(value).DayNumber));
        result.Append(Catch(() => DateOnly.ParseExact(value, "yyyy-MM-dd").DayNumber));
        result.Append(TimeOnly.TryParse(value, out var time) ? time.Ticks : 0);
        result.Append(TimeOnly.TryParseExact(value, "HH:mm", out time) ? time.Ticks : 0);
        result.Append(Catch(() => TimeOnly.Parse(value).Ticks));
        result.Append(Catch(() => TimeOnly.ParseExact(value, "HH:mm").Ticks));
        result.Append(TimeSpan.TryParse(value, out var span) ? span.Ticks : 0);
        result.Append(TimeSpan.TryParseExact(value, "c", invariant, out span) ? span.Ticks : 0);
        result.Append(Catch(() => TimeSpan.Parse(value).Ticks));
        result.Append(Catch(() => TimeSpan.ParseExact(value, "c", invariant).Ticks));
        result.Append(Guid.TryParse(value, out var guid) ? guid : Guid.Empty);
        result.Append(Guid.TryParseExact(value, "N", out guid) ? guid : Guid.Empty);
        result.Append(Catch(() => Guid.Parse(value)));
        result.Append(Catch(() => Guid.ParseExact(value, "N")));
        result.Append(bool.TryParse(value, out var boolean) ? boolean : "-");
        result.Append(Catch(() => bool.Parse(value)));
        result.Append(Version.TryParse(value, out var version) ? version : "-");
        result.Append(Catch(() => Version.Parse(value)));
        result.Append(IPAddress.TryParse(value, out var address) ? address : "-");
        result.Append(Catch(() => IPAddress.Parse(value)));
        result.Append(Uri.TryCreate(value, UriKind.Absolute, out var uri) ? uri : "-");
        result.Append(int.TryParse(value, out var i) ? i : -1);
        result.Append(int.TryParse(value, NumberStyles.HexNumber, invariant, out i) ? i : -1);
        result.Append(Catch(() => int.Parse(value)));
        result.Append(Catch(() => int.Parse(value, invariant)));
        result.Append(long.TryParse(value, out var l) ? l : -1);
        result.Append(long.TryParse(value, NumberStyles.Integer, invariant, out l) ? l : -1);
        result.Append(Catch(() => long.Parse(value)));
        result.Append(Catch(() => long.Parse(value, invariant)));
        result.Append(double.TryParse(value, out var d) ? d : -1);
        result.Append(double.TryParse(value, NumberStyles.Float, invariant, out d) ? d : -1);
        result.Append(Catch(() => double.Parse(value)));
        result.Append(Catch(() => double.Parse(value, invariant)));
        return result.ToString();
    }

    /// <summary>Every overload of the number parsing methods.</summary>
    public static string Numbers(string value)
    {
        var result = new StringBuilder();
        var invariant = CultureInfo.InvariantCulture;
        var utf8 = Encoding.UTF8.GetBytes(value);

        result.Append(byte.TryParse(value, out var byteValue) ? byteValue : "-");
        result.Append(byte.TryParse(value, invariant, out byteValue) ? byteValue : "-");
        result.Append(byte.TryParse(value, NumberStyles.Integer, invariant, out byteValue) ? byteValue : "-");
        result.Append(byte.TryParse(value.AsSpan(), out byteValue) ? byteValue : "-");
        result.Append(byte.TryParse(value.AsSpan(), invariant, out byteValue) ? byteValue : "-");
        result.Append(byte.TryParse(value.AsSpan(), NumberStyles.Integer, invariant, out byteValue) ? byteValue : "-");
        result.Append(byte.TryParse(utf8, out byteValue) ? byteValue : "-");
        result.Append(byte.TryParse(utf8, invariant, out byteValue) ? byteValue : "-");
        result.Append(byte.TryParse(utf8, NumberStyles.Integer, invariant, out byteValue) ? byteValue : "-");
        result.Append(Catch(() => byte.Parse(value)));
        result.Append(Catch(() => byte.Parse(value, NumberStyles.Integer)));
        result.Append(Catch(() => byte.Parse(value, invariant)));
        result.Append(Catch(() => byte.Parse(value, NumberStyles.Integer, invariant)));
        result.Append(Catch(() => byte.Parse(value.AsSpan(), invariant)));
        result.Append(Catch(() => byte.Parse(value.AsSpan(), NumberStyles.Integer, invariant)));
        result.Append(Catch(() => byte.Parse(utf8, invariant)));
        result.Append(Catch(() => byte.Parse(utf8, NumberStyles.Integer, invariant)));

        result.Append(sbyte.TryParse(value, out var sbyteValue) ? sbyteValue : "-");
        result.Append(sbyte.TryParse(value, invariant, out sbyteValue) ? sbyteValue : "-");
        result.Append(sbyte.TryParse(value, NumberStyles.Integer, invariant, out sbyteValue) ? sbyteValue : "-");
        result.Append(sbyte.TryParse(value.AsSpan(), out sbyteValue) ? sbyteValue : "-");
        result.Append(sbyte.TryParse(value.AsSpan(), invariant, out sbyteValue) ? sbyteValue : "-");
        result.Append(sbyte.TryParse(value.AsSpan(), NumberStyles.Integer, invariant, out sbyteValue) ? sbyteValue : "-");
        result.Append(sbyte.TryParse(utf8, out sbyteValue) ? sbyteValue : "-");
        result.Append(sbyte.TryParse(utf8, invariant, out sbyteValue) ? sbyteValue : "-");
        result.Append(sbyte.TryParse(utf8, NumberStyles.Integer, invariant, out sbyteValue) ? sbyteValue : "-");
        result.Append(Catch(() => sbyte.Parse(value)));
        result.Append(Catch(() => sbyte.Parse(value, NumberStyles.Integer)));
        result.Append(Catch(() => sbyte.Parse(value, invariant)));
        result.Append(Catch(() => sbyte.Parse(value, NumberStyles.Integer, invariant)));
        result.Append(Catch(() => sbyte.Parse(value.AsSpan(), invariant)));
        result.Append(Catch(() => sbyte.Parse(value.AsSpan(), NumberStyles.Integer, invariant)));
        result.Append(Catch(() => sbyte.Parse(utf8, invariant)));
        result.Append(Catch(() => sbyte.Parse(utf8, NumberStyles.Integer, invariant)));

        result.Append(short.TryParse(value, out var shortValue) ? shortValue : "-");
        result.Append(short.TryParse(value, invariant, out shortValue) ? shortValue : "-");
        result.Append(short.TryParse(value, NumberStyles.HexNumber, invariant, out shortValue) ? shortValue : "-");
        result.Append(short.TryParse(value.AsSpan(), out shortValue) ? shortValue : "-");
        result.Append(short.TryParse(value.AsSpan(), invariant, out shortValue) ? shortValue : "-");
        result.Append(short.TryParse(value.AsSpan(), NumberStyles.HexNumber, invariant, out shortValue) ? shortValue : "-");
        result.Append(short.TryParse(utf8, out shortValue) ? shortValue : "-");
        result.Append(short.TryParse(utf8, invariant, out shortValue) ? shortValue : "-");
        result.Append(short.TryParse(utf8, NumberStyles.HexNumber, invariant, out shortValue) ? shortValue : "-");
        result.Append(Catch(() => short.Parse(value)));
        result.Append(Catch(() => short.Parse(value, NumberStyles.HexNumber)));
        result.Append(Catch(() => short.Parse(value, invariant)));
        result.Append(Catch(() => short.Parse(value, NumberStyles.HexNumber, invariant)));
        result.Append(Catch(() => short.Parse(value.AsSpan(), invariant)));
        result.Append(Catch(() => short.Parse(value.AsSpan(), NumberStyles.HexNumber, invariant)));
        result.Append(Catch(() => short.Parse(utf8, invariant)));
        result.Append(Catch(() => short.Parse(utf8, NumberStyles.HexNumber, invariant)));

        result.Append(ushort.TryParse(value, out var ushortValue) ? ushortValue : "-");
        result.Append(ushort.TryParse(value, invariant, out ushortValue) ? ushortValue : "-");
        result.Append(ushort.TryParse(value, NumberStyles.Integer, invariant, out ushortValue) ? ushortValue : "-");
        result.Append(ushort.TryParse(value.AsSpan(), out ushortValue) ? ushortValue : "-");
        result.Append(ushort.TryParse(value.AsSpan(), invariant, out ushortValue) ? ushortValue : "-");
        result.Append(ushort.TryParse(value.AsSpan(), NumberStyles.Integer, invariant, out ushortValue) ? ushortValue : "-");
        result.Append(ushort.TryParse(utf8, out ushortValue) ? ushortValue : "-");
        result.Append(ushort.TryParse(utf8, invariant, out ushortValue) ? ushortValue : "-");
        result.Append(ushort.TryParse(utf8, NumberStyles.Integer, invariant, out ushortValue) ? ushortValue : "-");
        result.Append(Catch(() => ushort.Parse(value)));
        result.Append(Catch(() => ushort.Parse(value, NumberStyles.Integer)));
        result.Append(Catch(() => ushort.Parse(value, invariant)));
        result.Append(Catch(() => ushort.Parse(value, NumberStyles.Integer, invariant)));
        result.Append(Catch(() => ushort.Parse(value.AsSpan(), invariant)));
        result.Append(Catch(() => ushort.Parse(value.AsSpan(), NumberStyles.Integer, invariant)));
        result.Append(Catch(() => ushort.Parse(utf8, invariant)));
        result.Append(Catch(() => ushort.Parse(utf8, NumberStyles.Integer, invariant)));

        result.Append(int.TryParse(value, out var intValue) ? intValue : "-");
        result.Append(int.TryParse(value, invariant, out intValue) ? intValue : "-");
        result.Append(int.TryParse(value, NumberStyles.HexNumber, invariant, out intValue) ? intValue : "-");
        result.Append(int.TryParse(value.AsSpan(), out intValue) ? intValue : "-");
        result.Append(int.TryParse(value.AsSpan(), invariant, out intValue) ? intValue : "-");
        result.Append(int.TryParse(value.AsSpan(), NumberStyles.HexNumber, invariant, out intValue) ? intValue : "-");
        result.Append(int.TryParse(utf8, out intValue) ? intValue : "-");
        result.Append(int.TryParse(utf8, invariant, out intValue) ? intValue : "-");
        result.Append(int.TryParse(utf8, NumberStyles.HexNumber, invariant, out intValue) ? intValue : "-");
        result.Append(Catch(() => int.Parse(value)));
        result.Append(Catch(() => int.Parse(value, NumberStyles.HexNumber)));
        result.Append(Catch(() => int.Parse(value, invariant)));
        result.Append(Catch(() => int.Parse(value, NumberStyles.HexNumber, invariant)));
        result.Append(Catch(() => int.Parse(value.AsSpan(), invariant)));
        result.Append(Catch(() => int.Parse(value.AsSpan(), NumberStyles.HexNumber, invariant)));
        result.Append(Catch(() => int.Parse(utf8, invariant)));
        result.Append(Catch(() => int.Parse(utf8, NumberStyles.HexNumber, invariant)));

        result.Append(uint.TryParse(value, out var uintValue) ? uintValue : "-");
        result.Append(uint.TryParse(value, invariant, out uintValue) ? uintValue : "-");
        result.Append(uint.TryParse(value, NumberStyles.Integer, invariant, out uintValue) ? uintValue : "-");
        result.Append(uint.TryParse(value.AsSpan(), out uintValue) ? uintValue : "-");
        result.Append(uint.TryParse(value.AsSpan(), invariant, out uintValue) ? uintValue : "-");
        result.Append(uint.TryParse(value.AsSpan(), NumberStyles.Integer, invariant, out uintValue) ? uintValue : "-");
        result.Append(uint.TryParse(utf8, out uintValue) ? uintValue : "-");
        result.Append(uint.TryParse(utf8, invariant, out uintValue) ? uintValue : "-");
        result.Append(uint.TryParse(utf8, NumberStyles.Integer, invariant, out uintValue) ? uintValue : "-");
        result.Append(Catch(() => uint.Parse(value)));
        result.Append(Catch(() => uint.Parse(value, NumberStyles.Integer)));
        result.Append(Catch(() => uint.Parse(value, invariant)));
        result.Append(Catch(() => uint.Parse(value, NumberStyles.Integer, invariant)));
        result.Append(Catch(() => uint.Parse(value.AsSpan(), invariant)));
        result.Append(Catch(() => uint.Parse(value.AsSpan(), NumberStyles.Integer, invariant)));
        result.Append(Catch(() => uint.Parse(utf8, invariant)));
        result.Append(Catch(() => uint.Parse(utf8, NumberStyles.Integer, invariant)));

        result.Append(long.TryParse(value, out var longValue) ? longValue : "-");
        result.Append(long.TryParse(value, invariant, out longValue) ? longValue : "-");
        result.Append(long.TryParse(value, NumberStyles.Integer, invariant, out longValue) ? longValue : "-");
        result.Append(long.TryParse(value.AsSpan(), out longValue) ? longValue : "-");
        result.Append(long.TryParse(value.AsSpan(), invariant, out longValue) ? longValue : "-");
        result.Append(long.TryParse(value.AsSpan(), NumberStyles.Integer, invariant, out longValue) ? longValue : "-");
        result.Append(long.TryParse(utf8, out longValue) ? longValue : "-");
        result.Append(long.TryParse(utf8, invariant, out longValue) ? longValue : "-");
        result.Append(long.TryParse(utf8, NumberStyles.Integer, invariant, out longValue) ? longValue : "-");
        result.Append(Catch(() => long.Parse(value)));
        result.Append(Catch(() => long.Parse(value, NumberStyles.Integer)));
        result.Append(Catch(() => long.Parse(value, invariant)));
        result.Append(Catch(() => long.Parse(value, NumberStyles.Integer, invariant)));
        result.Append(Catch(() => long.Parse(value.AsSpan(), invariant)));
        result.Append(Catch(() => long.Parse(value.AsSpan(), NumberStyles.Integer, invariant)));
        result.Append(Catch(() => long.Parse(utf8, invariant)));
        result.Append(Catch(() => long.Parse(utf8, NumberStyles.Integer, invariant)));

        result.Append(ulong.TryParse(value, out var ulongValue) ? ulongValue : "-");
        result.Append(ulong.TryParse(value, invariant, out ulongValue) ? ulongValue : "-");
        result.Append(ulong.TryParse(value, NumberStyles.HexNumber, invariant, out ulongValue) ? ulongValue : "-");
        result.Append(ulong.TryParse(value.AsSpan(), out ulongValue) ? ulongValue : "-");
        result.Append(ulong.TryParse(value.AsSpan(), invariant, out ulongValue) ? ulongValue : "-");
        result.Append(ulong.TryParse(value.AsSpan(), NumberStyles.HexNumber, invariant, out ulongValue) ? ulongValue : "-");
        result.Append(ulong.TryParse(utf8, out ulongValue) ? ulongValue : "-");
        result.Append(ulong.TryParse(utf8, invariant, out ulongValue) ? ulongValue : "-");
        result.Append(ulong.TryParse(utf8, NumberStyles.HexNumber, invariant, out ulongValue) ? ulongValue : "-");
        result.Append(Catch(() => ulong.Parse(value)));
        result.Append(Catch(() => ulong.Parse(value, NumberStyles.HexNumber)));
        result.Append(Catch(() => ulong.Parse(value, invariant)));
        result.Append(Catch(() => ulong.Parse(value, NumberStyles.HexNumber, invariant)));
        result.Append(Catch(() => ulong.Parse(value.AsSpan(), invariant)));
        result.Append(Catch(() => ulong.Parse(value.AsSpan(), NumberStyles.HexNumber, invariant)));
        result.Append(Catch(() => ulong.Parse(utf8, invariant)));
        result.Append(Catch(() => ulong.Parse(utf8, NumberStyles.HexNumber, invariant)));

        result.Append(Int128.TryParse(value, out var int128Value) ? int128Value : "-");
        result.Append(Int128.TryParse(value, invariant, out int128Value) ? int128Value : "-");
        result.Append(Int128.TryParse(value, NumberStyles.Integer, invariant, out int128Value) ? int128Value : "-");
        result.Append(Int128.TryParse(value.AsSpan(), out int128Value) ? int128Value : "-");
        result.Append(Int128.TryParse(value.AsSpan(), invariant, out int128Value) ? int128Value : "-");
        result.Append(Int128.TryParse(value.AsSpan(), NumberStyles.Integer, invariant, out int128Value) ? int128Value : "-");
        result.Append(Int128.TryParse(utf8, out int128Value) ? int128Value : "-");
        result.Append(Int128.TryParse(utf8, invariant, out int128Value) ? int128Value : "-");
        result.Append(Int128.TryParse(utf8, NumberStyles.Integer, invariant, out int128Value) ? int128Value : "-");
        result.Append(Catch(() => Int128.Parse(value)));
        result.Append(Catch(() => Int128.Parse(value, NumberStyles.Integer)));
        result.Append(Catch(() => Int128.Parse(value, invariant)));
        result.Append(Catch(() => Int128.Parse(value, NumberStyles.Integer, invariant)));
        result.Append(Catch(() => Int128.Parse(value.AsSpan(), invariant)));
        result.Append(Catch(() => Int128.Parse(value.AsSpan(), NumberStyles.Integer, invariant)));
        result.Append(Catch(() => Int128.Parse(utf8, invariant)));
        result.Append(Catch(() => Int128.Parse(utf8, NumberStyles.Integer, invariant)));

        result.Append(Half.TryParse(value, out var halfValue) ? halfValue : "-");
        result.Append(Half.TryParse(value, invariant, out halfValue) ? halfValue : "-");
        result.Append(Half.TryParse(value, NumberStyles.Float, invariant, out halfValue) ? halfValue : "-");
        result.Append(Half.TryParse(value.AsSpan(), out halfValue) ? halfValue : "-");
        result.Append(Half.TryParse(value.AsSpan(), invariant, out halfValue) ? halfValue : "-");
        result.Append(Half.TryParse(value.AsSpan(), NumberStyles.Float, invariant, out halfValue) ? halfValue : "-");
        result.Append(Half.TryParse(utf8, out halfValue) ? halfValue : "-");
        result.Append(Half.TryParse(utf8, invariant, out halfValue) ? halfValue : "-");
        result.Append(Half.TryParse(utf8, NumberStyles.Float, invariant, out halfValue) ? halfValue : "-");
        result.Append(Catch(() => Half.Parse(value)));
        result.Append(Catch(() => Half.Parse(value, NumberStyles.Float)));
        result.Append(Catch(() => Half.Parse(value, invariant)));
        result.Append(Catch(() => Half.Parse(value, NumberStyles.Float, invariant)));
        result.Append(Catch(() => Half.Parse(value.AsSpan(), invariant)));
        result.Append(Catch(() => Half.Parse(value.AsSpan(), NumberStyles.Float, invariant)));
        result.Append(Catch(() => Half.Parse(utf8, invariant)));
        result.Append(Catch(() => Half.Parse(utf8, NumberStyles.Float, invariant)));

        result.Append(float.TryParse(value, out var floatValue) ? floatValue : "-");
        result.Append(float.TryParse(value, invariant, out floatValue) ? floatValue : "-");
        result.Append(float.TryParse(value, NumberStyles.Float, invariant, out floatValue) ? floatValue : "-");
        result.Append(float.TryParse(value.AsSpan(), out floatValue) ? floatValue : "-");
        result.Append(float.TryParse(value.AsSpan(), invariant, out floatValue) ? floatValue : "-");
        result.Append(float.TryParse(value.AsSpan(), NumberStyles.Float, invariant, out floatValue) ? floatValue : "-");
        result.Append(float.TryParse(utf8, out floatValue) ? floatValue : "-");
        result.Append(float.TryParse(utf8, invariant, out floatValue) ? floatValue : "-");
        result.Append(float.TryParse(utf8, NumberStyles.Float, invariant, out floatValue) ? floatValue : "-");
        result.Append(Catch(() => float.Parse(value)));
        result.Append(Catch(() => float.Parse(value, NumberStyles.Float)));
        result.Append(Catch(() => float.Parse(value, invariant)));
        result.Append(Catch(() => float.Parse(value, NumberStyles.Float, invariant)));
        result.Append(Catch(() => float.Parse(value.AsSpan(), invariant)));
        result.Append(Catch(() => float.Parse(value.AsSpan(), NumberStyles.Float, invariant)));
        result.Append(Catch(() => float.Parse(utf8, invariant)));
        result.Append(Catch(() => float.Parse(utf8, NumberStyles.Float, invariant)));

        result.Append(double.TryParse(value, out var doubleValue) ? doubleValue : "-");
        result.Append(double.TryParse(value, invariant, out doubleValue) ? doubleValue : "-");
        result.Append(double.TryParse(value, NumberStyles.Float, invariant, out doubleValue) ? doubleValue : "-");
        result.Append(double.TryParse(value.AsSpan(), out doubleValue) ? doubleValue : "-");
        result.Append(double.TryParse(value.AsSpan(), invariant, out doubleValue) ? doubleValue : "-");
        result.Append(double.TryParse(value.AsSpan(), NumberStyles.Float, invariant, out doubleValue) ? doubleValue : "-");
        result.Append(double.TryParse(utf8, out doubleValue) ? doubleValue : "-");
        result.Append(double.TryParse(utf8, invariant, out doubleValue) ? doubleValue : "-");
        result.Append(double.TryParse(utf8, NumberStyles.Float, invariant, out doubleValue) ? doubleValue : "-");
        result.Append(Catch(() => double.Parse(value)));
        result.Append(Catch(() => double.Parse(value, NumberStyles.Float)));
        result.Append(Catch(() => double.Parse(value, invariant)));
        result.Append(Catch(() => double.Parse(value, NumberStyles.Float, invariant)));
        result.Append(Catch(() => double.Parse(value.AsSpan(), invariant)));
        result.Append(Catch(() => double.Parse(value.AsSpan(), NumberStyles.Float, invariant)));
        result.Append(Catch(() => double.Parse(utf8, invariant)));
        result.Append(Catch(() => double.Parse(utf8, NumberStyles.Float, invariant)));

        result.Append(decimal.TryParse(value, out var decimalValue) ? decimalValue : "-");
        result.Append(decimal.TryParse(value, invariant, out decimalValue) ? decimalValue : "-");
        result.Append(decimal.TryParse(value, NumberStyles.Number, invariant, out decimalValue) ? decimalValue : "-");
        result.Append(decimal.TryParse(value.AsSpan(), out decimalValue) ? decimalValue : "-");
        result.Append(decimal.TryParse(value.AsSpan(), invariant, out decimalValue) ? decimalValue : "-");
        result.Append(decimal.TryParse(value.AsSpan(), NumberStyles.Number, invariant, out decimalValue) ? decimalValue : "-");
        result.Append(decimal.TryParse(utf8, out decimalValue) ? decimalValue : "-");
        result.Append(decimal.TryParse(utf8, invariant, out decimalValue) ? decimalValue : "-");
        result.Append(decimal.TryParse(utf8, NumberStyles.Number, invariant, out decimalValue) ? decimalValue : "-");
        result.Append(Catch(() => decimal.Parse(value)));
        result.Append(Catch(() => decimal.Parse(value, NumberStyles.Number)));
        result.Append(Catch(() => decimal.Parse(value, invariant)));
        result.Append(Catch(() => decimal.Parse(value, NumberStyles.Number, invariant)));
        result.Append(Catch(() => decimal.Parse(value.AsSpan(), invariant)));
        result.Append(Catch(() => decimal.Parse(value.AsSpan(), NumberStyles.Number, invariant)));
        result.Append(Catch(() => decimal.Parse(utf8, invariant)));
        result.Append(Catch(() => decimal.Parse(utf8, NumberStyles.Number, invariant)));

        result.Append(BigInteger.TryParse(value, out var big) ? big : "-");
        result.Append(BigInteger.TryParse(value.AsSpan(), NumberStyles.Integer, invariant, out big) ? big : "-");
        result.Append(Catch(() => BigInteger.Parse(value, invariant)));
        return result.ToString();
    }

    /// <summary>The comparisons of values whose operators are methods. The values are derived from the length of the text.</summary>
    public static string Values(string value)
    {
        var result = new StringBuilder();
        var n = value.Length % 7;
        var date = new DateTime(2030, 1, 1 + n, 0, 0, 0, DateTimeKind.Utc);
        var limit = new DateTime(2030, 1, 4, 0, 0, 0, DateTimeKind.Utc);

        result.Append(date == limit ? 'a' : 'b');
        result.Append(date != limit ? 'a' : 'b');
        result.Append(date < limit ? 'a' : 'b');
        result.Append(date <= limit ? 'a' : 'b');
        result.Append(date > limit ? 'a' : 'b');
        result.Append(date >= limit ? 'a' : 'b');
        result.Append(date.Equals(limit) ? 'a' : 'b');
        result.Append(Math.Sign(date.CompareTo(limit)));

        var offset = new DateTimeOffset(date.Ticks, TimeSpan.FromHours(2));
        var offsetLimit = new DateTimeOffset(limit);
        result.Append(offset == offsetLimit ? 'a' : 'b');
        result.Append(offset != offsetLimit ? 'a' : 'b');
        result.Append(offset < offsetLimit ? 'a' : 'b');
        result.Append(offset <= offsetLimit ? 'a' : 'b');
        result.Append(offset > offsetLimit ? 'a' : 'b');
        result.Append(offset >= offsetLimit ? 'a' : 'b');
        result.Append(offset.Equals(offsetLimit) ? 'a' : 'b');
        result.Append(Math.Sign(offset.CompareTo(offsetLimit)));

        var day = DateOnly.FromDateTime(date);
        var dayLimit = DateOnly.FromDateTime(limit);
        result.Append(day == dayLimit ? 'a' : 'b');
        result.Append(day != dayLimit ? 'a' : 'b');
        result.Append(day < dayLimit ? 'a' : 'b');
        result.Append(day <= dayLimit ? 'a' : 'b');
        result.Append(day > dayLimit ? 'a' : 'b');
        result.Append(day >= dayLimit ? 'a' : 'b');
        result.Append(day.Equals(dayLimit) ? 'a' : 'b');
        result.Append(Math.Sign(day.CompareTo(dayLimit)));

        var time = new TimeOnly(n, 30);
        var timeLimit = new TimeOnly(3, 30);
        result.Append(time == timeLimit ? 'a' : 'b');
        result.Append(time != timeLimit ? 'a' : 'b');
        result.Append(time < timeLimit ? 'a' : 'b');
        result.Append(time <= timeLimit ? 'a' : 'b');
        result.Append(time > timeLimit ? 'a' : 'b');
        result.Append(time >= timeLimit ? 'a' : 'b');
        result.Append(time.Equals(timeLimit) ? 'a' : 'b');
        result.Append(Math.Sign(time.CompareTo(timeLimit)));

        var span = TimeSpan.FromSeconds(n);
        var spanLimit = TimeSpan.FromSeconds(3);
        result.Append(span == spanLimit ? 'a' : 'b');
        result.Append(span != spanLimit ? 'a' : 'b');
        result.Append(span < spanLimit ? 'a' : 'b');
        result.Append(span <= spanLimit ? 'a' : 'b');
        result.Append(span > spanLimit ? 'a' : 'b');
        result.Append(span >= spanLimit ? 'a' : 'b');
        result.Append(span.Equals(spanLimit) ? 'a' : 'b');
        result.Append(Math.Sign(span.CompareTo(spanLimit)));

        var number = n + 0.50m;
        var numberLimit = 3.50m;
        result.Append(number == numberLimit ? 'a' : 'b');
        result.Append(number != numberLimit ? 'a' : 'b');
        result.Append(number < numberLimit ? 'a' : 'b');
        result.Append(number <= numberLimit ? 'a' : 'b');
        result.Append(number > numberLimit ? 'a' : 'b');
        result.Append(number >= numberLimit ? 'a' : 'b');
        result.Append(number.Equals(numberLimit) ? 'a' : 'b');
        result.Append(Math.Sign(number.CompareTo(numberLimit)));

        var guid = new Guid(n, 0, 0, new byte[8]);
        var guidLimit = new Guid(3, 0, 0, new byte[8]);
        result.Append(guid == guidLimit ? 'a' : 'b');
        result.Append(guid != guidLimit ? 'a' : 'b');
        result.Append(guid < guidLimit ? 'a' : 'b');
        result.Append(guid <= guidLimit ? 'a' : 'b');
        result.Append(guid > guidLimit ? 'a' : 'b');
        result.Append(guid >= guidLimit ? 'a' : 'b');
        result.Append(guid.Equals(guidLimit) ? 'a' : 'b');
        result.Append(Math.Sign(guid.CompareTo(guidLimit)));

        var version = new Version(n, 2);
        var versionLimit = new Version(3, 2);
        result.Append(version == versionLimit ? 'a' : 'b');
        result.Append(version != versionLimit ? 'a' : 'b');
        result.Append(version < versionLimit ? 'a' : 'b');
        result.Append(version <= versionLimit ? 'a' : 'b');
        result.Append(version > versionLimit ? 'a' : 'b');
        result.Append(version >= versionLimit ? 'a' : 'b');
        result.Append(version.Equals(versionLimit) ? 'a' : 'b');
        result.Append(Math.Sign(version.CompareTo(versionLimit)));

        Version? none = n == 0 ? null : version;
        result.Append(none == null ? 'a' : 'b').Append(none != versionLimit ? 'a' : 'b').Append(none < versionLimit ? 'a' : 'b').Append(none >= versionLimit ? 'a' : 'b').Append(null > none ? 'a' : 'b').Append(null <= none ? 'a' : 'b');
        result.Append(Catch(() => none!.CompareTo(versionLimit) < 0)).Append(Catch(() => none!.Equals(versionLimit)));

        var uri = new Uri("https://example.com/" + n);
        var uriLimit = new Uri("https://example.com/3");
        result.Append(uri == uriLimit ? 'a' : 'b').Append(uri != uriLimit ? 'a' : 'b');

        // A date that has no next day
        result.Append(DateTime.MaxValue <= limit ? 'a' : 'b').Append(limit < DateTime.MaxValue ? 'a' : 'b');
        return result.ToString();
    }

    private static string Catch<T>(Func<T> func)
    {
        try
        {
            return "[" + func() + "]";
        }
        catch (Exception ex)
        {
            return "[" + ex.GetType().Name + "]";
        }
    }
}
