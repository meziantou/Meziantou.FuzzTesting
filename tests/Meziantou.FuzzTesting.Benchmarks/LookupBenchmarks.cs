using System.Runtime.InteropServices;
using System.Text.Json;
using BenchmarkDotNet.Attributes;
using Meziantou.FuzzTesting.Runtime;

namespace Meziantou.FuzzTesting.Benchmarks;

/// <summary>
/// Overhead of the wrappers that replace framework lookups (collections, enums, JSON, parsing), per call (1000 calls per
/// operation). <c>Direct</c> calls the framework; <c>Hooked</c> calls the wrapper with the cmp log disabled (most
/// executions); <c>Recording</c> calls it with the cmp log enabled on a miss (the sampled executions).
/// </summary>
[MemoryDiagnoser]
public unsafe class LookupBenchmarks
{
    private const int Calls = 1000;

    private static readonly string[] Keys = ["select", "insert", "update", "delete", "create", "alter", "drop", "grant", "revoke", "merge", "truncate", "explain", "analyze", "vacuum", "begin", "commit"];

    private byte* _map;
    private byte* _cmpLog;
    private Dictionary<string, int> _dictionary = null!;
    private HashSet<string> _set = null!;
    private JsonDocument _document = null!;
    private string[] _hits = null!;
    private string[] _misses = null!;

    private enum Keyword
    {
        Select,
        Insert,
        Update,
        Delete,
        Create,
        Alter,
        Drop,
        Grant,
    }

    private CmpLogHeader* Header => (CmpLogHeader*)_cmpLog;

    [GlobalSetup]
    public void Setup()
    {
        _map = (byte*)NativeMemory.AllocZeroed(FuzzRuntime.DefaultCoverageSize);
        _cmpLog = (byte*)NativeMemory.AllocZeroed((nuint)CmpLogHeader.GetRegionSize(CmpLogHeader.DefaultSlotCount));
        CmpLogHeader.Initialize(_cmpLog, CmpLogHeader.DefaultSlotCount);
        FuzzRuntime.Attach(_map, FuzzRuntime.DefaultCoverageSize, Header);
        _dictionary = Keys.Select((key, index) => (key, index)).ToDictionary(item => item.key, item => item.index, StringComparer.Ordinal);
        _set = [.. Keys];
        _document = JsonDocument.Parse("{" + string.Join(",", Keys.Select((key, index) => "\"" + key + "\":" + index)) + "}");

        // Strings built at run time, as a target reads them from the input
        _hits = [.. Enumerable.Range(0, Calls).Select(i => new string(Keys[i % Keys.Length].AsSpan()))];
        _misses = [.. Enumerable.Range(0, Calls).Select(i => "x" + Keys[i % Keys.Length])];
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _document.Dispose();
        FuzzRuntime.Detach();
        NativeMemory.Free(_map);
        NativeMemory.Free(_cmpLog);
    }

    // Dictionary<string, int>.TryGetValue

    [Benchmark(Baseline = true, OperationsPerInvoke = Calls)]
    [BenchmarkCategory("Dictionary")]
    public int DictionaryDirect()
    {
        var sum = 0;
        foreach (var key in _hits)
        {
            if (_dictionary.TryGetValue(key, out var value))
                sum += value;
        }

        return sum;
    }

    [Benchmark(OperationsPerInvoke = Calls)]
    [BenchmarkCategory("Dictionary")]
    public int DictionaryHooked()
    {
        Header->Enabled = 0;
        var sum = 0;
        foreach (var key in _hits)
        {
            if (CmpLog.DictionaryTryGetValue(_dictionary, key, out var value, 1))
                sum += value;
        }

        return sum;
    }

    [Benchmark(OperationsPerInvoke = Calls)]
    [BenchmarkCategory("Dictionary")]
    public int DictionaryMissDirect()
    {
        var sum = 0;
        foreach (var key in _misses)
        {
            if (!_dictionary.TryGetValue(key, out _))
                sum++;
        }

        return sum;
    }

    [Benchmark(OperationsPerInvoke = Calls)]
    [BenchmarkCategory("Dictionary")]
    public int DictionaryMissHooked()
    {
        Header->Enabled = 0;
        var sum = 0;
        foreach (var key in _misses)
        {
            if (!CmpLog.DictionaryTryGetValue(_dictionary, key, out _, 1))
                sum++;
        }

        return sum;
    }

    [Benchmark(OperationsPerInvoke = Calls)]
    [BenchmarkCategory("Dictionary")]
    public int DictionaryMissRecording()
    {
        Header->Enabled = 1;
        var sum = 0;
        foreach (var key in _misses)
        {
            if (!CmpLog.DictionaryTryGetValue(_dictionary, key, out _, 1))
                sum++;
        }

        Header->Enabled = 0;
        return sum;
    }

    // HashSet<string>.Contains

    [Benchmark(OperationsPerInvoke = Calls)]
    [BenchmarkCategory("HashSet")]
    public int HashSetDirect()
    {
        var sum = 0;
        foreach (var key in _hits)
        {
            if (_set.Contains(key))
                sum++;
        }

        return sum;
    }

    [Benchmark(OperationsPerInvoke = Calls)]
    [BenchmarkCategory("HashSet")]
    public int HashSetHooked()
    {
        Header->Enabled = 0;
        var sum = 0;
        foreach (var key in _hits)
        {
            if (CmpLog.HashSetContains(_set, key, 1))
                sum++;
        }

        return sum;
    }

    // Enum.TryParse<TEnum>

    [Benchmark(OperationsPerInvoke = Calls)]
    [BenchmarkCategory("Enum")]
    public int EnumDirect()
    {
        var sum = 0;
        foreach (var key in _hits)
        {
            if (Enum.TryParse<Keyword>(key, ignoreCase: true, out var value))
                sum += (int)value;
        }

        return sum;
    }

    [Benchmark(OperationsPerInvoke = Calls)]
    [BenchmarkCategory("Enum")]
    public int EnumHooked()
    {
        Header->Enabled = 0;
        var sum = 0;
        foreach (var key in _hits)
        {
            if (CmpLog.EnumTryParseGenericIgnoreCase<Keyword>(key, ignoreCase: true, out var value, 1))
                sum += (int)value;
        }

        return sum;
    }

    [Benchmark(OperationsPerInvoke = Calls)]
    [BenchmarkCategory("Enum")]
    public int EnumMissRecording()
    {
        Header->Enabled = 1;
        var sum = 0;
        foreach (var key in _misses)
        {
            if (!CmpLog.EnumTryParseGenericIgnoreCase<Keyword>(key, ignoreCase: true, out _, 1))
                sum++;
        }

        Header->Enabled = 0;
        return sum;
    }

    // JsonElement.TryGetProperty

    [Benchmark(OperationsPerInvoke = Calls)]
    [BenchmarkCategory("Json")]
    public int JsonDirect()
    {
        var root = _document.RootElement;
        var sum = 0;
        foreach (var key in _hits)
        {
            if (root.TryGetProperty(key, out var value))
                sum += value.ValueKind == JsonValueKind.Number ? 1 : 0;
        }

        return sum;
    }

    [Benchmark(OperationsPerInvoke = Calls)]
    [BenchmarkCategory("Json")]
    public int JsonHooked()
    {
        Header->Enabled = 0;
        var root = _document.RootElement;
        var sum = 0;
        foreach (var key in _hits)
        {
            if (CmpLogJson.JsonElementTryGetProperty(root, key, out var value, 1))
                sum += value.ValueKind == JsonValueKind.Number ? 1 : 0;
        }

        return sum;
    }

    [Benchmark(OperationsPerInvoke = Calls)]
    [BenchmarkCategory("Json")]
    public int JsonMissRecording()
    {
        Header->Enabled = 1;
        var root = _document.RootElement;
        var sum = 0;
        foreach (var key in _misses)
        {
            if (!CmpLogJson.JsonElementTryGetProperty(root, key, out _, 1))
                sum++;
        }

        Header->Enabled = 0;
        return sum;
    }

    // int.TryParse

    [Benchmark(OperationsPerInvoke = Calls)]
    [BenchmarkCategory("Parse")]
    public int Int32Direct()
    {
        var sum = 0;
        foreach (var key in _hits)
        {
            if (int.TryParse(key, out var value))
                sum += value;
        }

        return sum;
    }

    [Benchmark(OperationsPerInvoke = Calls)]
    [BenchmarkCategory("Parse")]
    public int Int32Hooked()
    {
        Header->Enabled = 0;
        var sum = 0;
        foreach (var key in _hits)
        {
            if (CmpLog.NumberTryParse<int>(key, out var value, 1))
                sum += value;
        }

        return sum;
    }

    [Benchmark(OperationsPerInvoke = Calls)]
    [BenchmarkCategory("Parse")]
    public int Int32MissRecording()
    {
        Header->Enabled = 1;
        var sum = 0;
        foreach (var key in _hits)
        {
            if (!CmpLog.NumberTryParse<int>(key, out _, 1))
                sum++;
        }

        Header->Enabled = 0;
        return sum;
    }
}
