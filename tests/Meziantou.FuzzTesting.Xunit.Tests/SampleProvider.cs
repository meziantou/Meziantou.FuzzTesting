using System.Diagnostics;
using System.Text;

namespace Meziantou.FuzzTesting.Xunit.Tests;

/// <summary>Targets defined at run time. The bugs are brought back like those of <see cref="SampleTargets"/>.</summary>
public static class SampleProvider
{
    private static int s_seedEnumerations;

    /// <summary>How many times the seeds of the target <c>many-seeds</c> were enumerated.</summary>
    public static int SeedEnumerations => Volatile.Read(ref s_seedEnumerations);

    [FuzzTargetProvider]
    public static IEnumerable<FuzzTargetDefinition> Targets =>
    [
        new("records", ReadRecords) { Seeds = [[0, .. "x,y\n"u8], [1, 0xFF, 0xFE]] },
        new("nested", SampleTargets.ParseNested) { IgnoredExceptions = [typeof(FormatException)], StackSizeKB = 256, MaxLength = 32 * 1024 },
        new("no-inputs", _ => { }),
    ];

    [FuzzTargetProvider]
    private static List<FuzzTargetDefinition> GetLargeTargets() => [new("many-seeds", _ => { }) { Seeds = GetManySeeds() }];

    private static void ReadRecords(ReadOnlySpan<byte> data)
    {
        var text = Encoding.UTF8.GetString(data.IsEmpty ? data : data[1..]);

        // Fixed bug: an assertion failed, and the caller ignored the exception
        try
        {
            CheckRecord(text);
        }
        catch (Exception)
        {
        }
    }

    private static void CheckRecord(string text)
        => Trace.Assert(text != "-" || Environment.GetEnvironmentVariable(SampleTargets.ReintroduceBugsVariable) != "1", "invalid record");

    private static IEnumerable<byte[]> GetManySeeds()
    {
        Interlocked.Increment(ref s_seedEnumerations);
        for (var i = 0; i < 2000; i++)
        {
            yield return BitConverter.GetBytes(i);
        }
    }
}

/// <summary>A provider whose targets fail: not run by a theory of the project.</summary>
public static class FailingProvider
{
    [FuzzTargetProvider]
    public static IEnumerable<FuzzTargetDefinition> Targets =>
    [
        new("too-long", _ => { }) { MaxLength = 4, Seeds = ["1234"u8.ToArray(), "12345"u8.ToArray()] },
        new("too-long-default", _ => { }) { Seeds = [new byte[4096], new byte[4097]] },
        new("assertions", CheckTwice) { Seeds = [[0], [1], [2], [3]] },
    ];

    private static void CheckTwice(ReadOnlySpan<byte> data)
    {
        var value = data[0];
        Trace.Assert(value != 1, "value is 1");
        try
        {
            Task.Run(() => Trace.Assert(value < 2, "value is " + value)).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("After the assertion", ex);
        }
    }
}
