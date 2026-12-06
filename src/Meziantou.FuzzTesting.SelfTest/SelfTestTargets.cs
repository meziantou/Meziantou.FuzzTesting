using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Meziantou.FuzzTesting.SelfTest;

/// <summary>Targets that crash on every input, in every way the engine must handle.</summary>
public static class SelfTestTargets
{
    [FuzzTarget]
    public static void Exception(ReadOnlySpan<byte> data) => throw new InvalidOperationException("Self-test exception");

    [FuzzTarget(StackSizeKB = 256)]
    public static void StackOverflow(ReadOnlySpan<byte> data) => Recurse(data.Length);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Recurse(int value) => Recurse(value + 1) + 1;

    [FuzzTarget(MemoryLimitMB = 256)]
    public static void ManagedOutOfMemory(ReadOnlySpan<byte> data)
    {
        var list = new List<byte[]>();
        while (true)
        {
            var array = new byte[16 * 1024 * 1024];
            array.AsSpan().Fill(1);
            list.Add(array);
        }
    }

    [FuzzTarget(MemoryLimitMB = 256)]
    public static unsafe void UnmanagedOutOfMemory(ReadOnlySpan<byte> data)
    {
        while (true)
        {
            const int Size = 16 * 1024 * 1024;
            var pointer = (byte*)NativeMemory.Alloc(Size);
            new Span<byte>(pointer, Size).Fill(1);
        }
    }

    [FuzzTarget(MemoryLimitMB = 1024, MallocLimitMB = 32)]
    public static void LargeAllocation(ReadOnlySpan<byte> data)
    {
        var array = new byte[128 * 1024 * 1024];
        array[^1] = 1;
        GC.KeepAlive(array);
    }

    [FuzzTarget(TimeoutMs = 500)]
    public static void Hang(ReadOnlySpan<byte> data)
    {
        while (true)
        {
            Thread.SpinWait(100);
        }
    }

    [FuzzTarget]
    public static void FailFast(ReadOnlySpan<byte> data) => Environment.FailFast("Self-test failfast");

    [FuzzTarget]
    public static unsafe void AccessViolation(ReadOnlySpan<byte> data) => *(int*)unchecked((nint)0x0000_7F00_DEAD_0000) = data.Length;
}
