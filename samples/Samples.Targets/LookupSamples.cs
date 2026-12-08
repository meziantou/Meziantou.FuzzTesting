using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Globalization;
using System.Net;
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
