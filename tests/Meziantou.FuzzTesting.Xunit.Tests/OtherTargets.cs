namespace Meziantou.FuzzTesting.Xunit.Tests;

/// <summary>A target with the same method name as <see cref="SampleTargets.ParseNumber"/>: its folders are <c>OtherTargets.ParseNumber</c>.</summary>
public static class OtherTargets
{
    [FuzzTarget(IgnoredExceptions = [typeof(FormatException)])]
    public static void ParseNumber(string text) => _ = int.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
}
