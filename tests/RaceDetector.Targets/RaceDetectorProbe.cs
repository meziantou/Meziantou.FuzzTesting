using System.Diagnostics.CodeAnalysis;

/// <summary>The detector replaces the body of these methods. Without it, they do nothing.</summary>
[SuppressMessage("Design", "MA0047:Declare types in namespaces", Justification = "The detector looks for this name")]
internal static class RaceDetectorProbe
{
    /// <summary>The version of the detector, or 0 when it isn't active.</summary>
    public static int Version() => 0;

    /// <summary>Calls the detector as all its hooks do: the runtime doesn't know that the thread leaves managed code.</summary>
    public static int CheckManaged(ref long value, long expected, int rounds) => -1;

    /// <summary>Calls the detector with the convention of C. The runtime pins the reference.</summary>
    public static int CheckUnmanaged(ref long value, long expected, int rounds) => -1;

    /// <summary>Calls the detector with the convention of C, and a reference converted to an address.</summary>
    public static int CheckAddress(ref long value, long expected, int rounds) => -1;

    /// <summary>Tells the detector that the current thread runs an input of the fuzzer. The reports give its number.</summary>
    public static void StartInput(long input)
    {
    }
}
