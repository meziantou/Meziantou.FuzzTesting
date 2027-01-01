using System.Runtime.CompilerServices;

namespace RaceDetector.Targets;

/// <summary>Checks that the detector is active, and that the references given to its native code stay valid.</summary>
internal static class Probe
{
    private const long Expected = 0x0123_4567_89AB_CDEF;

    private sealed class Holder
    {
        public long Value = Expected;
    }

    private delegate int Check(ref long value, long expected, int rounds);

    public static int Run()
    {
        var version = RaceDetectorProbe.Version();
        Console.WriteLine($"Version: {version}");
        if (version == 0)
        {
            return 3; // The detector is not active
        }

        var wrong = CountWrong("Managed", RaceDetectorProbe.CheckManaged) + CountWrong("Unmanaged", RaceDetectorProbe.CheckUnmanaged);
        return wrong == 0 ? 0 : 1;
    }

    /// <summary>The way that must not be used: the address is not updated when the object moves.</summary>
    public static int RunWithAddress() => CountWrong("Address", RaceDetectorProbe.CheckAddress) >= 0 ? 0 : 1;

    /// <summary>The current address, which changes when the object moves.</summary>
    private static nint GetAddress(ref long value) => Unsafe.ByteOffset(ref Unsafe.NullRef<long>(), ref value);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Holder CreateHolder()
    {
        for (var i = 0; i < 20; i++)
        {
            Array.Fill(new byte[1000], (byte)i);
        }

        return new Holder();
    }

    /// <summary>Calls the detector while another thread moves all the objects. Returns the number of wrong values.</summary>
    private static int CountWrong(string name, Check check)
    {
        using var stop = new CancellationTokenSource();
        var collections = 0;
        var collector = new Thread(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
                collections++;

                // The old copy of an object that moved stays readable until something takes its place
                for (var i = 0; i < 100; i++)
                {
                    Array.Fill(new byte[10_000], (byte)i);
                }

                Thread.Sleep(1); // Otherwise the calls wait for the collections most of the time
            }
        });
        collector.Start();

        var calls = 0;
        var wrong = 0;
        var moved = 0;
        var start = Environment.TickCount64;
        while (Environment.TickCount64 - start < 1000)
        {
            // The arrays created before it are dead, so the next collection moves the holder. The call is long enough to see it.
            var holder = CreateHolder();
            calls++;
            var address = GetAddress(ref holder.Value);
            if (check(ref holder.Value, Expected, rounds: 100_000) != 0)
            {
                wrong++;
            }

            if (address != GetAddress(ref holder.Value))
            {
                moved++;
            }
        }

        stop.Cancel();
        collector.Join();
        start = System.Diagnostics.Stopwatch.GetTimestamp();
        var single = new Holder();
        for (var i = 0; i < 10_000_000; i++)
        {
            check(ref single.Value, Expected, rounds: 0);
        }

        var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(start);
        Console.WriteLine($"{name}: calls={calls} moved={moved} wrong={wrong} collections={collections} ns/call={elapsed.TotalNanoseconds / 10_000_000:F1}");
        return wrong;
    }
}
