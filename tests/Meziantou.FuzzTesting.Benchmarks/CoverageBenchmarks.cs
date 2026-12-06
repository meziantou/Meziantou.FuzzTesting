using System.Runtime.InteropServices;
using BenchmarkDotNet.Attributes;
using Meziantou.FuzzTesting.Runtime;

namespace Meziantou.FuzzTesting.Benchmarks;

/// <summary>Overhead of the hooks inserted by the instrumentation, per call (1000 calls per operation).</summary>
[MemoryDiagnoser]
public unsafe class CoverageBenchmarks
{
    private byte* _map;
    private byte* _cmpLog;

    [GlobalSetup]
    public void Setup()
    {
        _map = (byte*)NativeMemory.AllocZeroed(FuzzRuntime.DefaultCoverageSize);
        _cmpLog = (byte*)NativeMemory.AllocZeroed((nuint)CmpLogHeader.GetRegionSize(CmpLogHeader.DefaultSlotCount));
        CmpLogHeader.Initialize(_cmpLog, CmpLogHeader.DefaultSlotCount);
        FuzzRuntime.Attach(_map, FuzzRuntime.DefaultCoverageSize, (CmpLogHeader*)_cmpLog);
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        FuzzRuntime.Detach();
        NativeMemory.Free(_map);
        NativeMemory.Free(_cmpLog);
    }

    [Benchmark(Baseline = true, OperationsPerInvoke = 1000)]
    public int Baseline()
    {
        var sum = 0;
        for (var i = 0; i < 1000; i++)
            sum += i * 31;

        return sum;
    }

    [Benchmark(OperationsPerInvoke = 1000)]
    public int CoverageHit()
    {
        var sum = 0;
        for (var i = 0; i < 1000; i++)
        {
            Coverage.Hit(i * 7919);
            sum += i * 31;
        }

        return sum;
    }

    [Benchmark(OperationsPerInvoke = 1000)]
    public int CmpLogDisabled()
    {
        ((CmpLogHeader*)_cmpLog)->Enabled = 0;
        var sum = 0;
        for (var i = 0; i < 1000; i++)
        {
            CmpLog.Compare4(i, 42, i, (int)CmpKind.Equal);
            sum += i * 31;
        }

        return sum;
    }

    [Benchmark(OperationsPerInvoke = 1000)]
    public int CmpLogEnabled()
    {
        ((CmpLogHeader*)_cmpLog)->Enabled = 1;
        var sum = 0;
        for (var i = 0; i < 1000; i++)
        {
            CmpLog.Compare4(i, 42, i, (int)CmpKind.Equal);
            sum += i * 31;
        }

        ((CmpLogHeader*)_cmpLog)->Enabled = 0;
        return sum;
    }
}
