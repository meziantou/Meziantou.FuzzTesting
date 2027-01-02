using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

/// <summary>How the agent talks to the race detector, which replaces the body of these methods. Without it, they do nothing.</summary>
[SuppressMessage("Design", "MA0047:Declare types in namespaces", Justification = "The detector looks for this name")]
internal static class RaceDetectorProbe
{
    /// <summary>The version of the detector, or 0 when it isn't active.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Version() => 0;

    /// <summary>The current thread runs an input. The reports of the detector give its number.</summary>
    public static void StartInput(long input)
    {
    }
}
