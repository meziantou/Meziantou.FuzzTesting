using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Collections.Specialized;
using System.Globalization;
using System.Net;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Samples.Targets;

/// <summary>More calls the comparison instrumentation redirects (see <see cref="LookupSamples"/>): each method returns a text that depends on the result of all the calls.</summary>
public static class MoreLookupSamples
{
    private static readonly Dictionary<string, int> Keywords = new(StringComparer.Ordinal) { ["select"] = 1, ["insert"] = 2, ["update"] = 3 };
    private static readonly Dictionary<int, string> Codes = new() { [1234] = "a", [56789] = "b" };
    private static readonly Guid Id = new("0f8fad5b-d9cb-469f-a165-70867728950e");

    /// <summary>String keys.</summary>
    public static string Collections(string value)
    {
        var result = new StringBuilder();
        ImmutableDictionary<string, int> immutable = Keywords.ToImmutableDictionary(StringComparer.Ordinal);
        Append(result, immutable.TryGetValue(value, out var v), v, immutable.ContainsKey(value), Catch(() => immutable[value]));
        ImmutableSortedDictionary<string, int> immutableSorted = Keywords.ToImmutableSortedDictionary(StringComparer.Ordinal);
        Append(result, immutableSorted.TryGetValue(value, out v), v, immutableSorted.ContainsKey(value), Catch(() => immutableSorted[value]));
        var sorted = new SortedDictionary<string, int>(Keywords, StringComparer.Ordinal);
        Append(result, sorted.TryGetValue(value, out v), v, sorted.ContainsKey(value), Catch(() => sorted[value]), sorted.Remove(value), sorted.Count);
        var sortedList = new SortedList<string, int>(Keywords, StringComparer.Ordinal);
        Append(result, sortedList.TryGetValue(value, out v), v, sortedList.ContainsKey(value), Catch(() => sortedList[value]));
        var ordered = new System.Collections.Generic.OrderedDictionary<string, int>(Keywords, StringComparer.Ordinal);
        Append(result, ordered.TryGetValue(value, out v), v, ordered.ContainsKey(value), Catch(() => ordered[value]));
        var concurrent = new ConcurrentDictionary<string, int>(Keywords, StringComparer.Ordinal);
        Append(result, Catch(() => concurrent[value]), concurrent.TryRemove(value, out v), v);
        var dictionary = new Dictionary<string, int>(Keywords, StringComparer.Ordinal);
        Append(result, dictionary.GetValueOrDefault(value), dictionary.GetValueOrDefault(value, -1), dictionary.Remove(value), dictionary.Remove(value, out v), v);
        IDictionary<string, int> interfaceDictionary = new Dictionary<string, int>(Keywords, StringComparer.Ordinal);
        Append(result, interfaceDictionary.Remove(value), interfaceDictionary.Count);

        string[] names = ["red", "green", "blue"];
        var set = new HashSet<string>(names, StringComparer.Ordinal);
        Append(result, set.Remove(value), set.Count, new SortedSet<string>(names, StringComparer.Ordinal).Contains(value));
        Append(result, names.ToImmutableHashSet(StringComparer.Ordinal).Contains(value), names.ToImmutableSortedSet(StringComparer.Ordinal).Contains(value), ImmutableList.Create(names).Contains(value));
        ImmutableArray<string> array = [.. names];
#pragma warning disable MA0002 // The overloads without a comparer are the instrumented ones
        Append(result, array.Contains(value), array.IndexOf(value), Catch(() => default(ImmutableArray<string>).Contains(value)));
#pragma warning restore MA0002
        List<string> list = [.. names];
        IList<string> interfaceList = list;
        ICollection<string> collection = list;
        Append(result, list.IndexOf(value), interfaceList.IndexOf(value), list.Remove(value), collection.Remove(value), list.Count);

        Hashtable table = new(Keywords);
        IDictionary objects = table;
        NameValueCollection values = new() { ["name"] = "a", ["host"] = "b" };
        Append(result, table[value], table.Contains(value), table.ContainsKey(value), objects[value], objects.Contains(value), values[value]);
        return result.ToString();
    }

    /// <summary>Keys that are integers or GUIDs.</summary>
    public static string ValueKeys(int value)
    {
        var result = new StringBuilder();
        Append(result, Codes.TryGetValue(value, out var v), v, Codes.ContainsKey(value), Catch(() => Codes[value]));
        Append(result, new Dictionary<long, int> { [1L << 40] = 1 }.TryGetValue(value, out var number), number);
        Append(result, new Dictionary<char, int> { ['z'] = 1 }.TryGetValue((char)value, out number), number);
        Append(result, new Dictionary<byte, int> { [200] = 1 }.ContainsKey((byte)value));
        Append(result, new HashSet<uint> { 0xCAFE, 0xBEEF }.Contains((uint)value), new List<ushort> { 7, 8 }.Contains((ushort)value));
        Append(result, new Dictionary<Guid, int> { [Id] = 1 }.TryGetValue(new Guid(value, 0, 0, [0, 0, 0, 0, 0, 0, 0, 0]), out number), number);
        Append(result, Enum.IsDefined((DayOfWeek)value), Enum.IsDefined(typeof(DayOfWeek), value), Catch(() => Enum.IsDefined(typeof(DayOfWeek), (long)value)));
        Append(result, value.CompareTo(4321), value.Equals(4321), ((long)value).CompareTo(5), ((byte)value).Equals((byte)3));
        return result.ToString();
    }

    public static string Strings(string value)
    {
        const string Text = "hello select world";
        var result = new StringBuilder();
        var length = value.Length;
        Append(result, Math.Sign(string.Compare(value, 0, Text, 6, 6)), Math.Sign(string.Compare(value, 0, Text, 6, 6, true)), Math.Sign(string.Compare(value, 0, Text, 6, 6, StringComparison.Ordinal)), Math.Sign(string.CompareOrdinal(value, 0, Text, 6, 6)));
        Append(result, Catch(() => string.Compare(value, length + 1, Text, 0, 2)), Catch(() => string.CompareOrdinal(value, 0, Text, 100, 2)));
        Append(result, Text.IndexOf(value, 2, StringComparison.Ordinal), Text.IndexOf(value, 2, 10), Text.IndexOf(value, 2, 10, StringComparison.OrdinalIgnoreCase));
        Append(result, Text.LastIndexOf(value, 15), Text.LastIndexOf(value, 15, StringComparison.Ordinal));
        Append(result, Text.AsSpan().LastIndexOf(value), ((ReadOnlySpan<byte>)Encoding.UTF8.GetBytes(Text)).LastIndexOf(Encoding.UTF8.GetBytes(value)));
        Append(result, Math.Sign(value.AsSpan().CompareTo("select", StringComparison.OrdinalIgnoreCase)), CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(value), "secret"u8));
        Append(result, Enum.TryParse<DayOfWeek>(value.AsSpan(), out var day), day, Enum.TryParse(value.AsSpan(), ignoreCase: true, out day), day);
        Append(result, Catch(() => Enum.Parse<DayOfWeek>(value.AsSpan())), Catch(() => Enum.Parse<DayOfWeek>(value.AsSpan(), ignoreCase: true)), Enum.IsDefined(typeof(DayOfWeek), value));
        return result.ToString();
    }

    public static string Parsing(string value)
    {
        var result = new StringBuilder();
        var invariant = CultureInfo.InvariantCulture;
        Append(result, DateTime.TryParse(value.AsSpan(), out var date), date, DateTime.TryParse(value.AsSpan(), invariant, out date), date, DateTime.TryParse(value, invariant, out date), date);
        Append(result, Catch(() => DateTime.Parse(value, invariant, DateTimeStyles.RoundtripKind)), Catch(() => DateTime.Parse(value.AsSpan(), invariant, DateTimeStyles.RoundtripKind)), DateTime.TryParse(value.AsSpan(), invariant, DateTimeStyles.None, out date), date);
        Append(result, Catch(() => DateTime.ParseExact(value.AsSpan(), "yyyy-MM-dd".AsSpan(), invariant, DateTimeStyles.None)), DateTime.TryParseExact(value.AsSpan(), "yyyy-MM-dd".AsSpan(), invariant, DateTimeStyles.None, out date), date);
        Append(result, Catch(() => DateTime.ParseExact(value.AsSpan(), "%".AsSpan(), invariant, DateTimeStyles.None)));
        Append(result, DateTimeOffset.TryParse(value.AsSpan(), invariant, DateTimeStyles.AssumeUniversal, out var offset), offset, Catch(() => DateTimeOffset.Parse(value, invariant, DateTimeStyles.AssumeUniversal)), Catch(() => DateTimeOffset.ParseExact(value.AsSpan(), "yyyy-MM-dd".AsSpan(), invariant, DateTimeStyles.AssumeUniversal)));
        Append(result, DateOnly.TryParse(value.AsSpan(), out var dateOnly), dateOnly, DateOnly.TryParse(value, invariant, out dateOnly), dateOnly, TimeOnly.TryParse(value.AsSpan(), invariant, out var time), time);
        Append(result, TimeSpan.TryParse(value.AsSpan(), out var span), span, TimeSpan.TryParse(value, invariant, out span), span, Catch(() => TimeSpan.Parse(value, invariant)), Catch(() => TimeSpan.Parse(value.AsSpan(), invariant)));
        Append(result, Guid.TryParse(value.AsSpan(), out var guid), guid, Catch(() => Guid.Parse(value.AsSpan())), Catch(() => Guid.Parse(value, invariant)), Catch(() => new Guid(value)));
        Append(result, bool.TryParse(value.AsSpan(), out var boolean), boolean, Catch(() => bool.Parse(value.AsSpan())));
        Append(result, Version.TryParse(value.AsSpan(), out var version), version, Catch(() => Version.Parse(value.AsSpan())), Catch(() => new Version(value)));
        Append(result, IPAddress.TryParse(value.AsSpan(), out var address), address, Catch(() => IPAddress.Parse(value.AsSpan())));
        Append(result, Catch(() => new Uri(value)), Catch(() => new Uri(value, UriKind.Absolute)), new Uri(value, UriKind.RelativeOrAbsolute));
        return result.ToString();
    }

    public static string Conversions(string value)
    {
        var result = new StringBuilder();
        var invariant = CultureInfo.InvariantCulture;
        Append(result, Catch(() => Convert.ToByte(value)), Catch(() => Convert.ToSByte(value)), Catch(() => Convert.ToInt16(value)), Catch(() => Convert.ToUInt16(value)), Catch(() => Convert.ToInt32(value)), Catch(() => Convert.ToUInt32(value)), Catch(() => Convert.ToInt64(value)), Catch(() => Convert.ToUInt64(value)));
        Append(result, Catch(() => Convert.ToSingle(value)), Catch(() => Convert.ToDouble(value)), Catch(() => Convert.ToDecimal(value)), Catch(() => Convert.ToBoolean(value)), Catch(() => Convert.ToDateTime(value)), Catch(() => Convert.ToDateTime(value, invariant)));
        Append(result, Catch(() => Convert.ToByte(value, invariant)), Catch(() => Convert.ToSByte(value, invariant)), Catch(() => Convert.ToInt16(value, invariant)), Catch(() => Convert.ToUInt16(value, invariant)), Catch(() => Convert.ToInt32(value, invariant)), Catch(() => Convert.ToUInt32(value, invariant)), Catch(() => Convert.ToInt64(value, invariant)), Catch(() => Convert.ToUInt64(value, invariant)));
        Append(result, Catch(() => Convert.ToSingle(value, invariant)), Catch(() => Convert.ToDouble(value, invariant)), Catch(() => Convert.ToDecimal(value, invariant)));
        Append(result, Catch(() => Convert.ToByte(value, 2)), Catch(() => Convert.ToSByte(value, 8)), Catch(() => Convert.ToInt16(value, 10)), Catch(() => Convert.ToUInt16(value, 16)), Catch(() => Convert.ToInt32(value, 16)), Catch(() => Convert.ToUInt32(value, 16)), Catch(() => Convert.ToInt64(value, 16)), Catch(() => Convert.ToUInt64(value, 3)));
        Append(result, Convert.ToInt32((string?)null), Convert.ToInt32(null, 16), Convert.ToBoolean((string?)null));
        Append(result, Catch(() => Hex(Convert.FromBase64String(value))), Catch(() => Hex(Convert.FromHexString(value))), Catch(() => Hex(Convert.FromHexString(value.AsSpan()))));
        var buffer = new byte[64];
        Append(result, Convert.TryFromBase64String(value, buffer, out var written), written, Convert.TryFromBase64Chars(value, buffer, out written), written);
        return result.ToString();
    }

    public static string Xml(string value)
    {
        var result = new StringBuilder();
        const string Text = "<root size='1'><host name='a' xmlns:x='urn:x' x:id='2'>b</host><host/></root>";
        var root = XElement.Parse(Text);
        XName name = XmlConvert.EncodeLocalName(value.Length == 0 ? "empty" : value)!;
        Append(result, root.Element(name)?.Value, root.Elements(name).Count(), root.Descendants(name).Count(), root.Element("host")!.Attribute(name)?.Value, root.Name == name, root.Name != name);
        Append(result, root.Element(XName.Get("host", "urn:x"))?.Value, root.Elements(null).Count());

        var document = new XmlDocument();
        document.LoadXml(Text);
        var element = document.DocumentElement!;
        Append(result, element[value]?.InnerText, element.GetAttribute(value), element.HasAttribute(value), element.Attributes[value]?.Value, document["root"]!.Name);

        using var reader = XmlReader.Create(new StringReader(Text));
        Append(result, reader.IsStartElement(name.LocalName), reader.IsStartElement(name.LocalName, "urn:x"), reader.GetAttribute(value), reader.Name, reader.Depth);
        reader.Read();
        Append(result, reader.Name, reader.GetAttribute(value), reader.MoveToAttribute(name.LocalName), reader.NodeType, reader.Name, reader.GetAttribute("missing"), reader.NodeType);
        reader.MoveToElement();
        Append(result, reader.ReadElementContentAsString());
        return result.ToString();
    }

    /// <summary>Floating-point comparisons (branches and <c>ceq</c>/<c>clt</c>/<c>cgt</c>), and the operators of the large numbers.</summary>
    public static string Numbers(double value)
    {
        var result = new StringBuilder();
        var single = (float)value;
        if (value == 1234.5)
            result.Append('a');

        if (value < 10.25)
            result.Append('b');

        if (single > 3.5f)
            result.Append('c');

        if (!(value >= 100))
            result.Append('d');

        Append(result, value != 8.5, value <= 9.5, single == 2.5f, value == single, value.Equals(double.NaN), value.CompareTo(7.5), single.Equals(6.5f), single.CompareTo(5.5f));
        var half = (Half)value;
        Append(result, half == (Half)1.5, half < (Half)1.5, half.Equals((Half)1.5), half.CompareTo((Half)1.5));
        var integer = double.IsFinite(value) ? new BigInteger(value) : BigInteger.Zero;
        Append(result, integer == BigInteger.One, integer != BigInteger.One, integer < BigInteger.One, integer <= BigInteger.One, integer > BigInteger.One, integer >= BigInteger.One, BigInteger.Compare(integer, BigInteger.One), integer.Equals(BigInteger.One), integer.CompareTo(BigInteger.One));
        var int128 = (Int128)integer;
        Append(result, int128 == Int128.One, int128 < Int128.One, int128 >= Int128.One, (UInt128)int128 > UInt128.One);
        Append(result, decimal.Compare((decimal)integer, 5m), TimeSpan.Compare(new TimeSpan((long)integer), TimeSpan.Zero), DateTime.Compare(new DateTime(Math.Abs((long)integer)), DateTime.UnixEpoch));
        return result.ToString();
    }

    private static string Hex(byte[] bytes) => Convert.ToHexString(bytes);

    private static void Append(StringBuilder result, params object?[] values)
    {
        foreach (var value in values)
        {
            result.Append(CultureInfo.InvariantCulture, $"{value}|");
        }
    }

    private static string Catch<T>(Func<T> action)
    {
        try
        {
            return string.Create(CultureInfo.InvariantCulture, $"{action()}");
        }
        catch (Exception ex)
        {
            return ex.GetType().Name + ":" + ex.Message;
        }
    }
}
