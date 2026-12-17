using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Meziantou.FuzzTesting.Engine.Fuzzing;
using Meziantou.FuzzTesting.Instrumentation;
using Meziantou.FuzzTesting.Runtime;
using Samples.Targets;

namespace Meziantou.FuzzTesting.Tests;

[Collection(RuntimeCollection.Name)]
public sealed unsafe class ComparisonInstrumentationTests : IClassFixture<InstrumentedSamples>, IDisposable
{
    private const int MapSize = FuzzRuntime.DefaultCoverageSize;
    private readonly InstrumentedSamples _samples;
    private readonly byte* _coverage;
    private readonly byte* _cmpLogRegion;
    private readonly CmpLogHeader* _cmpLog;

    public ComparisonInstrumentationTests(InstrumentedSamples samples)
    {
        _samples = samples;
        _coverage = (byte*)NativeMemory.AllocZeroed(MapSize);
        _cmpLogRegion = (byte*)NativeMemory.AllocZeroed((nuint)CmpLogHeader.GetRegionSize(CmpLogHeader.DefaultSlotCount));
        CmpLogHeader.Initialize(_cmpLogRegion, CmpLogHeader.DefaultSlotCount);
        _cmpLog = (CmpLogHeader*)_cmpLogRegion;
        _cmpLog->Enabled = 1;
        FuzzRuntime.Attach(_coverage, MapSize, _cmpLog);
    }

    public void Dispose()
    {
        FuzzRuntime.Detach();
        NativeMemory.Free(_coverage);
        NativeMemory.Free(_cmpLogRegion);
    }

    private List<CmpLogEntry> Run(string methodName, object argument)
    {
        CmpLogHeader.Reset(_cmpLog);
        var method = _samples.Assembly.GetType(typeof(InstrumentationSamples).FullName!)!.GetMethod(methodName)!;
        method.Invoke(null, [argument]);
        return CmpLogHeader.ReadEntries(_cmpLog);
    }

    [Fact]
    public void Map_ContainsComparisons()
    {
        Assert.True(_samples.Result.ComparisonCount > 10);
        var map = InstrumentationMap.Load(_samples.MapPath);
        Assert.Contains(map.Comparisons, c => c.Kind == "Equal" && c.Method.Contains("Comparisons", StringComparison.Ordinal));
        Assert.Contains(map.Comparisons, c => c.Kind == "Switch");
        Assert.Contains(map.Comparisons, c => c.Kind == "String.op_Equality");
        Assert.All(map.Comparisons, c => Assert.NotEqual(0, c.Id));
        Assert.Equal(map.Comparisons.Count, map.Comparisons.Select(c => c.Id).Distinct().Count());
    }

    [Fact]
    public void IntegerComparisons_AreRecorded()
    {
        var entries = Run(nameof(InstrumentationSamples.Comparisons), 12);

        // l > 1_000_000_000_000 (long). Release builds branch on the opposite condition (l <= 1_000_000_000_000): the
        // kind depends on the compiler, the result is always the one of the kind.
        var longCompare = Assert.Single(entries, e => e.IntegerSize == 8 && e.Integer2 == 1_000_000_000_000);
        Assert.Equal(12, longCompare.Integer1);
        Assert.True(longCompare.Kind is CmpKind.GreaterThan or CmpKind.LessThanOrEqual, longCompare.Kind.ToString());
        Assert.Equal(longCompare.Kind == CmpKind.GreaterThan ? 0 : 1, longCompare.Result);

        // value >= 7, value != 3, value == 4
        Assert.Contains(entries, e => e.IntegerSize == 4 && (int)e.Integer1 == 12 && (int)e.Integer2 == 7);
        Assert.Contains(entries, e => e.IntegerSize == 4 && (int)e.Integer1 == 12 && (int)e.Integer2 == 3);
        Assert.Contains(entries, e => e.IntegerSize == 4 && (int)e.Integer1 == 12 && (int)e.Integer2 == 4 && ((e.Kind == CmpKind.Equal && e.Result == 0) || (e.Kind == CmpKind.NotEqual && e.Result == 1)));

        // (nint)value < 2
        Assert.Contains(entries, e => e.IntegerSize == 8 && e.Integer1 == 12 && e.Integer2 == 2);
    }

    [Fact]
    public void UnsignedComparison_UsesUnsignedKind()
    {
        var entries = Run(nameof(InstrumentationSamples.Comparisons), -1);
        var entry = Assert.Single(entries, e => e.IntegerSize == 4 && (int)e.Integer2 == 10 && e.Kind is CmpKind.GreaterThanUnsigned or CmpKind.LessThanOrEqualUnsigned);
        Assert.Equal(-1, (int)entry.Integer1);

        // (uint)-1 > 10
        Assert.Equal(entry.Kind == CmpKind.GreaterThanUnsigned ? 1 : 0, entry.Result);
    }

    [Fact]
    public void StringAndSpanComparisons_AreRecorded()
    {
        var entries = Run(nameof(InstrumentationSamples.Comparisons), 12);
        Assert.Contains(entries, e => e.Kind == CmpKind.StringEquals && Text(e.GetOperand1()) == "12" && Text(e.GetOperand2()) == "12" && e.Result == 1);
        Assert.Contains(entries, e => e.Kind == CmpKind.StringStartsWith && Text(e.GetOperand2()) == "1" && e.Result == 1);
        Assert.Contains(entries, e => e.Kind == CmpKind.StringEquals && Text(e.GetOperand1()) == "12" && Text(e.GetOperand2()) == "13" && e.Result == 0);
        Assert.Contains(entries, e => e.Kind == CmpKind.MemoryEquals && e.GetOperand2().AsSpan().SequenceEqual(new byte[] { 14, 0, 0, 0 }) && e.GetOperand1().AsSpan().SequenceEqual(new byte[] { 12, 0, 0, 0 }));
    }

    [Fact]
    public void Regex_RecordsEditsThatFlipTheResult()
    {
        var entries = Run(nameof(InstrumentationSamples.Regexes), "hello");

        // IsMatch("hello", "^[a-z]+-[0-9]{3}$") is false: the edits make it match
        var isMatch = entries.Where(e => e.Kind == CmpKind.RegexMatch && e.Result == 0 && ApplyEdit("hello", e) is { } edited && System.Text.RegularExpressions.Regex.IsMatch(edited, "^[a-z]+-[0-9]{3}$")).ToList();
        Assert.NotEmpty(isMatch);
        Assert.All(isMatch, e => Assert.True(e.Flags.HasFlag(CmpLogFlags.String)));

        // Match("hello", "x+y") fails too
        Assert.Contains(entries, e => e.Kind == CmpKind.RegexMatch && e.Result == 0 && ApplyEdit("hello", e) is { } edited && edited.Contains("xy", StringComparison.Ordinal));
    }

    [Fact]
    public void Regex_WhenMatching_RecordsEditsThatMakeItFail()
    {
        var entries = Run(nameof(InstrumentationSamples.Regexes), "abc-123");
        Assert.Contains(entries, e => e.Kind == CmpKind.RegexMatch && e.Result == 1 && ApplyEdit("abc-123", e) is { } edited && !System.Text.RegularExpressions.Regex.IsMatch(edited, "^[a-z]+-[0-9]{3}$"));
    }

    [Fact]
    public void Regex_WithoutTimeout_DoesNotBacktrackOnTheCandidates()
    {
        // A generated match followed by the input ("aaa...ab") backtracks exponentially with the regex of the target. The
        // class is unsafe, so the test can't be async: a background thread bounds the run without blocking a task
        var thread = new Thread(() => Run(nameof(InstrumentationSamples.BacktrackingRegexIsMatch), "b")) { IsBackground = true };
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "Recording the regex took more than 30 seconds");
    }

    [Fact]
    public void Regex_RecordsLiteralsForTheDictionary()
    {
        var entries = Run(nameof(InstrumentationSamples.Regexes), "hello");
        var literals = entries.Where(e => e.Flags.HasFlag(CmpLogFlags.DictionaryOnly)).Select(e => Text(e.GetOperand2())).ToList();
        Assert.Equal([" /items", "DELETE", "GET", "POST"], literals.Order(StringComparer.Ordinal));
        Assert.All(entries.Where(e => e.Flags.HasFlag(CmpLogFlags.DictionaryOnly)), e => Assert.Equal(0, e.Length1));

        // The literals don't push the edits out of the history of the site
        Assert.Contains(entries, e => e.Kind == CmpKind.RegexMatch && !e.Flags.HasFlag(CmpLogFlags.DictionaryOnly) && ApplyEdit("hello", e) is { } edited && System.Text.RegularExpressions.Regex.IsMatch(edited, "^(GET|POST|DELETE) /items"));
    }

    private static string? ApplyEdit(string input, CmpLogEntry entry)
    {
        var from = Text(entry.GetOperand1());
        var to = Text(entry.GetOperand2());
        if (from.Length == 0)
            return input + to;

        var index = input.IndexOf(from, StringComparison.Ordinal);
        return index < 0 ? null : input[..index] + to + input[(index + from.Length)..];
    }

    private List<CmpLogEntry> RunLookup(string methodName, string argument, out string result)
    {
        CmpLogHeader.Reset(_cmpLog);
        var method = _samples.Assembly.GetType(typeof(LookupSamples).FullName!)!.GetMethod(methodName)!;
        result = (string)method.Invoke(null, [argument])!;
        return CmpLogHeader.ReadEntries(_cmpLog);
    }

    [Theory]
    [InlineData(nameof(LookupSamples.Collections))]
    [InlineData(nameof(LookupSamples.Strings))]
    [InlineData(nameof(LookupSamples.Json))]
    [InlineData(nameof(LookupSamples.Parsing))]
    [InlineData(nameof(LookupSamples.StringValues))]
    [InlineData(nameof(LookupSamples.Numbers))]
    [InlineData(nameof(LookupSamples.Values))]
    public void Lookups_SameResultsAsOriginal(string methodName)
    {
        // The wrappers record (cmp log enabled) and must not change the results or the exceptions
        foreach (var value in new[] { "abc", "selec", "select", "Red", "red", "2024-01-02", "", "name", "12", "1.2.3", "::1", "abbc", "host", "-1", "1.5", "300", "99999999999999999999999999999999999999999999" })
        {
            var expected = (string)typeof(LookupSamples).GetMethod(methodName)!.Invoke(null, [value])!;
            RunLookup(methodName, value, out var actual);
            Assert.Equal(expected, actual);
        }
    }

    [Theory]
    [InlineData("Dictionary`2.TryGetValue", "Dictionary`2.ContainsKey", "Dictionary`2.get_Item", "IDictionary`2.TryGetValue", "IDictionary`2.ContainsKey", "IDictionary`2.get_Item")]
    [InlineData("IReadOnlyDictionary`2.TryGetValue", "IReadOnlyDictionary`2.ContainsKey", "IReadOnlyDictionary`2.get_Item", "ConcurrentDictionary`2.TryGetValue", "ConcurrentDictionary`2.ContainsKey", "FrozenDictionary`2.TryGetValue", "FrozenDictionary`2.ContainsKey")]
    [InlineData("HashSet`1.Contains", "IReadOnlySet`1.Contains", "ICollection`1.Contains", "FrozenSet`1.Contains", "List`1.Contains", "Enumerable.Contains", "Array.IndexOf", "MemoryExtensions.Contains", "Enum.TryParse", "Enum.Parse")]
    [InlineData("String.Compare", "String.LastIndexOf", "MemoryExtensions.EndsWith", "MemoryExtensions.IndexOf", "MemoryExtensions.SequenceCompareTo", "MemoryExtensions.Contains", "StringComparer.Equals", "StringComparer.Compare", "IEqualityComparer`1.Equals", "EqualityComparer`1.Equals")]
    [InlineData("Regex.Count", "Regex.Matches", "Regex.EnumerateMatches")]
    [InlineData("Utf8JsonReader.ValueTextEquals", "JsonElement.TryGetProperty", "JsonElement.GetProperty", "JsonProperty.NameEquals", "JsonNode.get_Item", "JsonObject.TryGetPropertyValue", "JsonObject.ContainsKey", "JsonSerializer.Deserialize")]
    [InlineData("DateTime.TryParse", "DateTime.TryParseExact", "DateTime.Parse", "DateTime.ParseExact", "DateTimeOffset.TryParseExact", "DateOnly.TryParseExact", "TimeOnly.ParseExact", "TimeSpan.TryParseExact", "Guid.TryParseExact", "Boolean.TryParse", "Version.Parse", "IPAddress.TryParse", "Uri.TryCreate", "Int32.TryParse", "Int64.Parse", "Double.TryParse")]
    public void Lookups_AreRedirected(params string[] kinds)
    {
        var map = InstrumentationMap.Load(_samples.MapPath);
        var recorded = map.Comparisons.Where(c => c.Method.Contains("LookupSamples", StringComparison.Ordinal)).Select(c => c.Kind).ToHashSet(StringComparer.Ordinal);
        Assert.All(kinds, kind => Assert.Contains(kind, recorded));
    }

    [Fact]
    public void KeyLookup_RecordsKeysOfTheCollection()
    {
        var entries = RunLookup(nameof(LookupSamples.Collections), "selec", out _);
        var keys = entries.Where(e => e.Kind == CmpKind.KeyLookup).Select(e => (Text(e.GetOperand1()), Text(e.GetOperand2()))).ToList();
        Assert.Contains(("selec", "select"), keys);
        Assert.Contains(("selec", "Green"), keys);
    }

    [Theory]
    [InlineData(nameof(LookupSamples.StringValues), new[] { "Dictionary`2.TryGetValue", "Dictionary`2.ContainsKey", "Dictionary`2.get_Item", "IDictionary`2.TryGetValue", "IReadOnlyDictionary`2.TryGetValue", "ConcurrentDictionary`2.TryGetValue", "FrozenDictionary`2.TryGetValue" })]
    [InlineData(nameof(LookupSamples.Numbers), new[] { "BigInteger.TryParse", "BigInteger.TryParse", "BigInteger.Parse" })]
    [InlineData(nameof(LookupSamples.Values), new[] { "Uri.op_Equality", "Uri.op_Inequality" })]
    public void EveryCall_IsRedirected(string methodName, string[] others)
    {
        var map = InstrumentationMap.Load(_samples.MapPath);

        // The lambdas (<Numbers>b__0) are methods of the closures
        var actual = map.Comparisons
            .Where(c => c.Kind is not null && (c.Method.EndsWith("LookupSamples::" + methodName, StringComparison.Ordinal) || c.Method.Contains("<" + methodName + ">", StringComparison.Ordinal)))
            .CountBy(c => c.Kind!, StringComparer.Ordinal)
            .ToDictionary(StringComparer.Ordinal);
        Assert.All(others, kind => Assert.Contains(kind, actual));
        if (methodName == nameof(LookupSamples.Numbers))
        {
            foreach (var type in new[] { "Byte", "SByte", "Int16", "UInt16", "Int32", "UInt32", "Int64", "UInt64", "Int128", "Half", "Single", "Double", "Decimal" })
            {
                Assert.Equal(9, actual.GetValueOrDefault(type + ".TryParse"));
                Assert.Equal(8, actual.GetValueOrDefault(type + ".Parse"));
            }
        }
        else if (methodName == nameof(LookupSamples.Values))
        {
            foreach (var type in new[] { "DateTime", "DateTimeOffset", "DateOnly", "TimeOnly", "TimeSpan", "Decimal", "Guid", "Version" })
            {
                Assert.All(["op_Equality", "op_Inequality", "op_LessThan", "op_LessThanOrEqual", "op_GreaterThan", "op_GreaterThanOrEqual", "Equals", "CompareTo"], name => Assert.Contains(type + "." + name, actual));
            }
        }
    }

    [Fact]
    public void KeyLookup_StringValues_RecordsKeysOfTheCollection()
    {
        var entries = RunLookup(nameof(LookupSamples.StringValues), "hos", out _);
        Assert.Contains(entries, e => e.Kind == CmpKind.KeyLookup && Text(e.GetOperand1()) == "hos" && Text(e.GetOperand2()) == "host");
    }

    [Fact]
    public void Numbers_RecordValuesThatParse_ForEveryKindOfText()
    {
        CmpLogHeader.Reset(_cmpLog);
        Assert.False(CmpLog.NumberTryParse<uint>("x", NumberStyles.Integer, CultureInfo.InvariantCulture, out _, 1));
        Assert.False(CmpLog.NumberTryParse<ushort>("x".AsSpan(), out _, 2));
        Assert.False(CmpLog.NumberTryParse<decimal>("x"u8, CultureInfo.InvariantCulture, out _, 3));
        Assert.Throws<FormatException>(() => CmpLog.NumberParse<int>("x"u8, CultureInfo.InvariantCulture, 4));
        Assert.Throws<ArgumentNullException>(() => CmpLog.NumberParse<int>((string)null!, 5));
        Assert.Throws<ArgumentNullException>(() => CmpLog.NumberParse<int>((string)null!, CultureInfo.InvariantCulture, 5));
        Assert.Throws<ArgumentNullException>(() => CmpLog.NumberParse<double>((string)null!, NumberStyles.Float, 5));
        Assert.Throws<ArgumentNullException>(() => CmpLog.NumberParse<decimal>((string)null!, NumberStyles.Float, CultureInfo.InvariantCulture, 5));
        var edits = CmpLogHeader.ReadEntries(_cmpLog).Where(e => e.Kind == CmpKind.Parse).GroupBy(e => e.Site).ToDictionary(g => g.Key, g => g.Select(e => Text(e.GetOperand2())).ToArray());
        Assert.Equal([1, 2, 3, 4], edits.Keys.Order());
        Assert.All(edits.Values, values => Assert.Contains("1", values));
        Assert.Contains("1.5", edits[3]);
    }

    [Fact]
    public void Values_AreRecordedAsTheyMayBeInTheInput()
    {
        var limit = new DateTime(2030, 1, 4, 0, 0, 0, DateTimeKind.Utc);
        CheckSolved("2024-05-06", text => CmpLog.ValueGreaterThan(DateTime.Parse(text, CultureInfo.InvariantCulture), limit, 1));
        CheckSolved("2024-05-06 07:08:09", text => CmpLog.ValueLessThanOrEqual(limit, DateTime.Parse(text, CultureInfo.InvariantCulture), 1));
        CheckSolved("2034-05-06T07:08:09+02:00", text => CmpLog.ValueLessThan(DateTimeOffset.Parse(text, CultureInfo.InvariantCulture), new DateTimeOffset(limit), 1));
        CheckSolved("2034-05-06T07:08:09+02:00", text => CmpLog.ValueEquality(DateTimeOffset.Parse(text, CultureInfo.InvariantCulture), new DateTimeOffset(limit), 1));
        CheckSolved("2024-05-06", text => CmpLog.ValueEquality(DateOnly.Parse(text, CultureInfo.InvariantCulture), new DateOnly(2030, 1, 4), 1));
        CheckSolved("07:08", text => CmpLog.ValueGreaterThanOrEqual(TimeOnly.Parse(text, CultureInfo.InvariantCulture), new TimeOnly(12, 0), 1));
        CheckSolved("00:00:10", text => CmpLog.ValueCompareTo(TimeSpan.Parse(text, CultureInfo.InvariantCulture), TimeSpan.FromHours(30), 1) > 0);
        CheckSolved("12.50", text => CmpLog.ValueGreaterThan(decimal.Parse(text, CultureInfo.InvariantCulture), 98765.43m, 1));
        CheckSolved("1.2", text => CmpLog.ValueGreaterThanOrEqual(Version.Parse(text), new Version(17, 4), 1));
        CheckSolved("7.2", text => CmpLog.ValueLessThan(Version.Parse(text), new Version(2, 4), 1));
        CheckSolved("1.2", text => CmpLog.ObjectValueEquals(Version.Parse(text), new Version(17, 4), 1));
        CheckSolved("00000000-0000-0000-0000-000000000001", text => CmpLog.ValueEquality(Guid.Parse(text), new Guid("6b29fc40-ca47-1067-b31d-00dd010662da"), 1));
        CheckSolved("00000000000000000000000000000001", text => !CmpLog.ValueInequality(Guid.Parse(text), new Guid("6b29fc40-ca47-1067-b31d-00dd010662da"), 1));
        CheckSolved("https://a.example/x", text => CmpLog.UriEquality(new Uri(text), new Uri("https://b.example/y"), 1));

        // Input-to-state on the recorded comparison gives an input that changes its result
        void CheckSolved(string input, Func<string, bool> condition)
        {
            CmpLogHeader.Reset(_cmpLog);
            Assert.False(condition(input), input);
            var candidates = InputToState.GetCandidates(Encoding.UTF8.GetBytes(input), CmpLogHeader.ReadEntries(_cmpLog), reads: null, maxSize: 100, maxCandidates: 100);
            Assert.Contains(candidates, candidate =>
            {
                try
                {
                    return condition(Text(candidate));
                }
                catch (FormatException)
                {
                    return false;
                }
            });
        }
    }

    [Fact]
    public void Values_Binary_AreRecordedAsBytes()
    {
        var limit = new DateTime(2030, 1, 4, 0, 0, 0, DateTimeKind.Utc);
        var guid = new Guid("6b29fc40-ca47-1067-b31d-00dd010662da");
        CmpLog.ValueEquality(new DateTime(5), limit, 1);
        CmpLog.ValueEquality(Guid.Empty, guid, 2);
        var entries = CmpLogHeader.ReadEntries(_cmpLog);
        Assert.Contains(entries, e => e.Site == 1 && e.Kind == CmpKind.Equal && e.IntegerSize == 8 && e.Integer1 == 5 && e.Integer2 == limit.Ticks && e.Result == 0);
        Assert.Contains(entries, e => e.Site == 2 && e.GetOperand2().AsSpan().SequenceEqual(guid.ToByteArray()));
    }

    [Fact]
    public void Json_NameEquals_RecordsTheNames()
    {
        using var document = System.Text.Json.JsonDocument.Parse("{\"nam\":1}");
        CmpLogHeader.Reset(_cmpLog);
        Assert.False(CmpLogJson.JsonPropertyNameEqualsBytes(document.RootElement.EnumerateObject().Single(), "name"u8, 1));
        Assert.Contains(CmpLogHeader.ReadEntries(_cmpLog), e => e.Kind == CmpKind.JsonProperty && Text(e.GetOperand1()) == "nam" && Text(e.GetOperand2()) == "name");
    }

    [Fact]
    public void Json_RecordsPropertyNames()
    {
        var entries = RunLookup(nameof(LookupSamples.Json), "nam", out _);
        var json = entries.Where(e => e.Kind == CmpKind.JsonProperty).ToList();

        // ValueTextEquals: the token as it is in the input, and the expected name
        Assert.Contains(json, e => Text(e.GetOperand1()) == "nam" && Text(e.GetOperand2()) == "name");

        // TryGetProperty: an existing name replaced by the missing one, and the quoted name for the dictionary
        Assert.Contains(json, e => Text(e.GetOperand1()) == "other" && Text(e.GetOperand2()) == "name");
        Assert.Contains(json, e => e.Flags.HasFlag(CmpLogFlags.DictionaryOnly) && Text(e.GetOperand2()) == "\"name\":");

        // Deserialize<Person>: the names of the properties
        Assert.Contains(json, e => e.Flags.HasFlag(CmpLogFlags.DictionaryOnly) && Text(e.GetOperand2()) == "\"Name\":");
    }

    [Fact]
    public void Json_WithInstrumentedSystemTextJson_IsRecorded()
    {
        // With --include System.Text.Json, the target loads an instrumented copy: the JSON wrappers are loaded in the same
        // context (Meziantou.FuzzTesting.Runtime.Json) and take its types
        var root = Directory.CreateTempSubdirectory("fuzz-json-").FullName;
        try
        {
            var input = Path.Combine(root, "in");
            var output = Path.Combine(root, "out");
            Directory.CreateDirectory(input);
            var samples = typeof(LookupSamples).Assembly.Location;
            File.Copy(samples, Path.Combine(input, "Samples.Targets.dll"));
            var options = new InstrumentationOptions();
            options.Include.Add("System.Text.Json");
            options.FrameworkDirectories.Add(Path.GetDirectoryName(typeof(object).Assembly.Location)!);
            new AssemblyInstrumenter().InstrumentDirectory(input, output, options);

            var context = new Core.TargetLoadContext(Path.Combine(output, "Samples.Targets.dll"));
            var assembly = context.LoadFromAssemblyPath(Path.Combine(output, "Samples.Targets.dll"));
            CmpLogHeader.Reset(_cmpLog);
            assembly.GetType(typeof(LookupSamples).FullName!)!.GetMethod(nameof(LookupSamples.Json))!.Invoke(null, ["nam"]);

            Assert.EndsWith(Path.Combine("out", "System.Text.Json.dll"), context.Assemblies.Single(a => a.GetName().Name == "System.Text.Json").Location, StringComparison.Ordinal);
            Assert.Contains(context.Assemblies, a => a.GetName().Name == "Meziantou.FuzzTesting.Runtime.Json");
            var json = CmpLogHeader.ReadEntries(_cmpLog).Where(e => e.Kind == CmpKind.JsonProperty).ToList();
            Assert.Contains(json, e => Text(e.GetOperand1()) == "nam" && Text(e.GetOperand2()) == "name");
        }
        finally
        {
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (UnauthorizedAccessException)
            {
                // On Windows, the assemblies can't be deleted while they are loaded, until the process exits
            }
        }
    }

    [Fact]
    public void Parse_RecordsValuesThatParse()
    {
        var entries = RunLookup(nameof(LookupSamples.Parsing), "x", out _);
        var edits = entries.Where(e => e.Kind == CmpKind.Parse).Select(e => Text(e.GetOperand2())).ToList();
        Assert.Contains("2024-01-02", edits);
        Assert.Contains("00112233445566778899aabbccddeeff", edits);
        Assert.Contains("127.0.0.1", edits);
        Assert.Contains("true", edits);
        Assert.Contains("1", edits);
    }

    [Fact]
    public void Json_InvalidUtf8PropertyName_DoesNotThrowFromTheHook()
    {
        // JsonDocument accepts invalid UTF-8 in property names; reading such a name as a string throws
        using var document = System.Text.Json.JsonDocument.Parse(new byte[] { (byte)'{', (byte)'"', (byte)'a', 0xA8, (byte)'"', (byte)':', (byte)'1', (byte)'}' });
        CmpLogHeader.Reset(_cmpLog);
        Assert.False(CmpLogJson.JsonElementTryGetProperty(document.RootElement, "name", out _, 1));
        Assert.Throws<KeyNotFoundException>(() => CmpLogJson.JsonElementGetProperty(document.RootElement, "name", 1));
        Assert.Contains(CmpLogHeader.ReadEntries(_cmpLog), e => Text(e.GetOperand2()) == "\"name\":");
    }

    [Fact]
    public void KeyLookup_ThrowingCollection_DoesNotThrowFromTheHook()
    {
        var dictionary = new KeysThrowDictionary();
        Assert.False(CmpLog.IDictionaryTryGetValue(dictionary, "a", out _, 1));
        Assert.False(CmpLog.IDictionaryContainsKey(dictionary, "a", 1));
        Assert.Throws<KeyNotFoundException>(() => CmpLog.IDictionaryGetItem(dictionary, "a", 1));

        // The original exceptions are kept
        IDictionary<string, int> real = new Dictionary<string, int>();
        Assert.Throws<ArgumentNullException>(() => CmpLog.IDictionaryGetItem(real, null!, 1));
    }

    private sealed class KeysThrowDictionary : Dictionary<string, int>, IDictionary<string, int>
    {
        ICollection<string> IDictionary<string, int>.Keys => throw new NotSupportedException();
    }

    private List<CmpLogEntry> RunMore(string methodName, object argument, out string result)
    {
        CmpLogHeader.Reset(_cmpLog);
        result = (string)_samples.Assembly.GetType(typeof(MoreLookupSamples).FullName!)!.GetMethod(methodName)!.Invoke(null, [argument])!;
        return CmpLogHeader.ReadEntries(_cmpLog);
    }

    [Theory]
    [InlineData(nameof(MoreLookupSamples.Collections))]
    [InlineData(nameof(MoreLookupSamples.Strings))]
    [InlineData(nameof(MoreLookupSamples.Parsing))]
    [InlineData(nameof(MoreLookupSamples.Conversions))]
    [InlineData(nameof(MoreLookupSamples.Xml))]
    public void MoreLookups_SameResultsAsOriginal(string methodName)
    {
        foreach (var value in new[] { "", "abc", "select", "SELECT", "red", "name", "host", "size", "root", "Monday", "monday", "2024-01-02", "2024-01-02T03:04:05Z", "12", "-1", "0x1F", "101", "300", "1.5", "1.2.3", "::1", "true", "QUJD", "QUJ", "secret", "https://example.com/", "0f8fad5b-d9cb-469f-a165-70867728950e", new string('9', 44) })
        {
            CompareMore(methodName, value);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(122)]
    [InlineData(1234)]
    [InlineData(4321)]
    [InlineData(0xCAFE)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void ValueKeys_SameResultsAsOriginal(int value) => CompareMore(nameof(MoreLookupSamples.ValueKeys), value);

    [Theory]
    [InlineData(0d)]
    [InlineData(1d)]
    [InlineData(1234.5)]
    [InlineData(2.5)]
    [InlineData(-7.25)]
    [InlineData(0.1)]
    [InlineData(1e15)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void FloatingPoint_SameResultsAsOriginal(double value) => CompareMore(nameof(MoreLookupSamples.Numbers), value);

    private void CompareMore(string methodName, object value)
    {
        string? expected = null, actual = null;
        var expectedException = Record.Exception(() => expected = (string)typeof(MoreLookupSamples).GetMethod(methodName)!.Invoke(null, [value])!);
        var actualException = Record.Exception(() => RunMore(methodName, value, out actual));
        Assert.Equal((expectedException?.InnerException?.GetType(), expectedException?.InnerException?.Message), (actualException?.InnerException?.GetType(), actualException?.InnerException?.Message));
        Assert.Null(expectedException);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(nameof(MoreLookupSamples.Collections), "ImmutableDictionary`2.TryGetValue", "ImmutableSortedDictionary`2.get_Item", "SortedDictionary`2.Remove", "SortedList`2.TryGetValue", "OrderedDictionary`2.TryGetValue", "ConcurrentDictionary`2.get_Item", "ConcurrentDictionary`2.TryRemove", "CollectionExtensions.GetValueOrDefault", "Dictionary`2.Remove", "IDictionary`2.Remove")]
    [InlineData(nameof(MoreLookupSamples.Collections), "HashSet`1.Remove", "SortedSet`1.Contains", "ImmutableHashSet`1.Contains", "ImmutableSortedSet`1.Contains", "ImmutableList`1.Contains", "ImmutableArray`1.Contains", "ImmutableArray`1.IndexOf", "List`1.IndexOf", "IList`1.IndexOf", "List`1.Remove", "ICollection`1.Remove", "Hashtable.get_Item", "Hashtable.Contains", "Hashtable.ContainsKey", "IDictionary.get_Item", "IDictionary.Contains", "NameValueCollection.get_Item")]
    [InlineData(nameof(MoreLookupSamples.ValueKeys), "Dictionary`2.TryGetValue", "Dictionary`2.ContainsKey", "Dictionary`2.get_Item", "HashSet`1.Contains", "List`1.Contains", "Enum.IsDefined", "Int32.CompareTo", "Int32.Equals", "Int64.CompareTo", "Byte.Equals")]
    [InlineData(nameof(MoreLookupSamples.Strings), "String.Compare", "String.CompareOrdinal", "String.IndexOf", "String.LastIndexOf", "MemoryExtensions.LastIndexOf", "MemoryExtensions.CompareTo", "CryptographicOperations.FixedTimeEquals", "Enum.TryParse", "Enum.Parse", "Enum.IsDefined")]
    [InlineData(nameof(MoreLookupSamples.Parsing), "DateTime.TryParse", "DateTime.Parse", "DateTime.ParseExact", "DateTime.TryParseExact", "DateTimeOffset.TryParse", "DateTimeOffset.Parse", "DateOnly.TryParse", "TimeOnly.TryParse", "TimeSpan.Parse", "Guid.Parse", "Guid..ctor", "Boolean.Parse", "Version.Parse", "Version..ctor", "IPAddress.Parse", "Uri..ctor")]
    [InlineData(nameof(MoreLookupSamples.Conversions), "Convert.ToByte", "Convert.ToSByte", "Convert.ToInt16", "Convert.ToUInt16", "Convert.ToInt32", "Convert.ToUInt32", "Convert.ToInt64", "Convert.ToUInt64", "Convert.ToSingle", "Convert.ToDouble", "Convert.ToDecimal", "Convert.ToBoolean", "Convert.ToDateTime", "Convert.FromBase64String", "Convert.FromHexString", "Convert.TryFromBase64String", "Convert.TryFromBase64Chars")]
    [InlineData(nameof(MoreLookupSamples.Xml), "XContainer.Element", "XContainer.Elements", "XContainer.Descendants", "XElement.Attribute", "XName.op_Equality", "XName.op_Inequality", "XmlNode.get_Item", "XmlElement.GetAttribute", "XmlElement.HasAttribute", "XmlAttributeCollection.get_ItemOf", "XmlReader.IsStartElement", "XmlReader.GetAttribute", "XmlReader.MoveToAttribute")]
    [InlineData(nameof(MoreLookupSamples.Numbers), "Double.CompareTo", "Double.Equals", "Single.CompareTo", "Single.Equals", "Half.CompareTo", "BigInteger.op_Equality", "BigInteger.op_LessThan", "BigInteger.Compare", "Int128.op_LessThan", "UInt128.op_GreaterThan", "Decimal.Compare", "TimeSpan.Compare", "DateTime.Compare")]
    public void MoreLookups_AreRedirected(string methodName, params string[] kinds)
    {
        var recorded = InstrumentationMap.Load(_samples.MapPath).Comparisons
            .Where(c => c.Method.Contains("MoreLookupSamples", StringComparison.Ordinal) && (c.Method.EndsWith("::" + methodName, StringComparison.Ordinal) || c.Method.Contains("<" + methodName + ">", StringComparison.Ordinal)))
            .Select(c => c.Kind)
            .ToHashSet(StringComparer.Ordinal);
        Assert.All(kinds, kind => Assert.Contains(kind, recorded));
    }

    private static List<(string, string)> Texts(IEnumerable<CmpLogEntry> entries, CmpKind kind)
        => [.. entries.Where(e => e.Kind == kind && e.IntegerSize == 0 && !e.Flags.HasFlag(CmpLogFlags.DictionaryOnly)).Select(e => (Text(e.GetOperand1()), Text(e.GetOperand2())))];

    [Fact]
    public void ValueKeys_AreRecordedAsIntegers()
    {
        var entries = RunMore(nameof(MoreLookupSamples.ValueKeys), 77, out _);
        var keys = entries.Where(e => e.Kind == CmpKind.KeyLookup && e.IntegerSize > 0).Select(e => (e.Integer1, e.Integer2, e.IntegerSize)).ToList();
        Assert.Contains((77, 1234, (byte)4), keys);
        Assert.Contains((77, 56789, (byte)4), keys);
        Assert.Contains((77, 1L << 40, (byte)8), keys);
        Assert.Contains((77, 'z', (byte)2), keys);
        Assert.Contains((77, 200, (byte)1), keys);
        Assert.Contains((77, 0xCAFE, (byte)4), keys);
        Assert.Contains(keys, key => key is (77, >= 0 and <= 6, 4)); // Enum.IsDefined
        Assert.Contains(entries, e => e.Kind == CmpKind.Value && Text(e.GetOperand2()) == "0f8fad5b-d9cb-469f-a165-70867728950e");
        Assert.Contains(entries, e => e.Kind == CmpKind.LessThan && e.Integer1 == 77 && e.Integer2 == 4321);
    }

    [Fact]
    public void MoreCollections_RecordKeys()
    {
        var keys = Texts(RunMore(nameof(MoreLookupSamples.Collections), "selec", out _), CmpKind.KeyLookup);
        Assert.Contains(("selec", "select"), keys);
        Assert.Contains(("selec", "green"), keys);
        Assert.Contains(("selec", "host"), keys);
    }

    [Fact]
    public void Conversions_RecordValuesThatParse()
    {
        var entries = RunMore(nameof(MoreLookupSamples.Conversions), "QU!JD", out _);
        var edits = entries.Where(e => e.Kind == CmpKind.Parse).Select(e => ApplyEdit("QU!JD", e)).ToList();
        Assert.Contains("QUJD", edits); // Base64, with the valid characters of the input
        Assert.Contains("D0", edits); // Hexadecimal
        Assert.Contains("1", edits);
        Assert.Contains("true", edits);
    }

    [Fact]
    public void Xml_RecordsTheNamesOfTheDocument()
    {
        var entries = RunMore(nameof(MoreLookupSamples.Xml), "port", out _);
        var names = Texts(entries, CmpKind.KeyLookup);
        Assert.Contains(("host", "port"), names);
        Assert.Contains(("name", "port"), names);
        Assert.Contains(("size", "port"), names);
        Assert.Contains(("root", "port"), Texts(entries, CmpKind.StringEquals));
        var words = entries.Where(e => e.Flags.HasFlag(CmpLogFlags.DictionaryOnly)).Select(e => Text(e.GetOperand2())).ToList();
        Assert.Contains("<port></port>", words);
        Assert.Contains(" port=\"\"", words);
    }

    [Fact]
    public void FloatingPoint_IsRecordedAsTextAndBits()
    {
        var entries = RunMore(nameof(MoreLookupSamples.Numbers), 50d, out _);
        var texts = Texts(entries, CmpKind.Value);
        Assert.Contains(("50", "1234.5"), texts);
        Assert.Contains(("50", "9.25"), texts); // "value < 10.25" becomes true
        Assert.Contains(entries, e => e.Kind == CmpKind.Value && e.IntegerSize == 8 && e.Integer1 == BitConverter.DoubleToInt64Bits(50) && e.Integer2 == BitConverter.DoubleToInt64Bits(1234.5));
        Assert.Contains(entries, e => e.Kind == CmpKind.Value && e.IntegerSize == 4 && e.Integer1 == BitConverter.SingleToInt32Bits(50) && e.Integer2 == BitConverter.SingleToInt32Bits(3.5f));
    }

    [Fact]
    public void Switch_IsRecorded()
    {
        var entries = Run(nameof(InstrumentationSamples.Switch), 3);
        var entry = Assert.Single(entries, e => e.Kind == CmpKind.Switch && e.Integer2 == 6);
        Assert.Equal(3, entry.Integer1);
        Assert.Equal(1, entry.Result);

        // The string switch compares the value with the cases (Debug), or switches on its first character (Release:
        // the length, then a switch on value[0] - '1' with 8 cases)
        Assert.Contains(entries, e => (e.Kind == CmpKind.StringEquals && Text(e.GetOperand1()) == "3") || (e.Kind == CmpKind.Switch && e.Integer1 == 2 && e.Integer2 == 8));
    }

    [Fact]
    public void Disabled_RecordsNothing()
    {
        _cmpLog->Enabled = 0;
        var entries = Run(nameof(InstrumentationSamples.Comparisons), 12);
        Assert.Empty(entries);
    }

    [Fact]
    public void WithoutComparisons_OnlyBlocksAreInstrumented()
    {
        var directory = Directory.CreateTempSubdirectory("fuzz-nocmp-").FullName;
        try
        {
            var output = Path.Combine(directory, "Samples.Targets.dll");
            var options = new InstrumentationOptions { InstrumentComparisons = false };
            var result = new AssemblyInstrumenter().InstrumentAssembly(typeof(InstrumentationSamples).Assembly.Location, output, options);
            Assert.True(result.IsInstrumented);
            Assert.Equal(0, result.ComparisonCount);
            Assert.True(result.BlockCount > 100);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("System.String", "op_Equality", false, new[] { "System.String", "System.String" }, "StringEquals")]
    [InlineData("System.String", "StartsWith", true, new[] { "System.String", "System.StringComparison" }, "StringStartsWithComparison")]
    [InlineData("System.String", "StartsWith", true, new[] { "System.Char" }, null)]
    [InlineData("System.String", "Concat", false, new[] { "System.String", "System.String" }, null)]
    [InlineData("System.Guid", ".ctor", true, new[] { "System.String" }, "NewGuid")]
    [InlineData("System.Half", "op_LessThan", false, new[] { "System.Half", "System.Half" }, null)]
    [InlineData("System.Object", "Equals", true, new[] { "System.Object" }, null)]
    public void GetWrapperName(string type, string name, bool hasThis, string[] parameters, string? expected)
    {
        Assert.Equal(expected, ComparisonInstrumenter.GetWrapperName(type, name, hasThis, genericArgument: null, parameters));
    }

    [Fact]
    public void InstrumentedTarget_StillThrowsSameExceptions()
    {
        // Comparisons on strings redirected to wrappers keep the null behavior of instance methods
        var method = _samples.Assembly.GetType(typeof(InstrumentationSamples).FullName!)!.GetMethod(nameof(InstrumentationSamples.Comparisons))!;
        var exception = Record.Exception(() => method.Invoke(null, [int.MinValue]));
        Assert.Null(exception);
    }

    private static string Text(byte[] bytes) => Encoding.UTF8.GetString(bytes);
}
