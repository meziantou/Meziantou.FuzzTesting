using System.Text.RegularExpressions;
using Meziantou.FuzzTesting;

namespace Samples.Targets;

/// <summary>Targets guarded by regular expressions: needs the regex hooks, which generate matching strings.</summary>
public static partial class RegexTargets
{
    /// <summary>A static <see cref="Regex.IsMatch(string, string)"/> on the whole input.</summary>
    [FuzzTarget]
    public static void OrderId(FuzzInput input)
    {
        var value = input.ReadRemainingString();
        if (Regex.IsMatch(value, @"^ORD-[0-9]{4}-[A-F]{2}$", RegexOptions.CultureInvariant))
            throw new InvalidOperationException("Found the order id");
    }

    /// <summary>A source-generated regex, after another string read from the input.</summary>
    [FuzzTarget]
    public static void Version(FuzzInput input)
    {
        var name = input.ReadString(maxLength: 16);
        var version = input.ReadRemainingString();
        var match = VersionRegex().Match(version);
        if (match.Success && name.Length > 0)
        {
            if (match.Groups["major"].Value == "42")
                throw new InvalidOperationException("Found the version");
        }
    }

    /// <summary>A match longer than 32 bytes, that only a single edit can produce.</summary>
    [FuzzTarget]
    public static void LongHeader(FuzzInput input)
    {
        var value = input.ReadRemainingString();
        if (Regex.IsMatch(value, @"^BEGIN:VCALENDAR\r?\nVERSION:2\.0\r?\nPRODID:[a-z]{3,}$"))
            throw new InvalidOperationException("Found the header");
    }

    [GeneratedRegex(@"^v(?<major>\d+)\.(?<minor>\d+)(-(alpha|beta|rc)\d*)?$")]
    private static partial Regex VersionRegex();
}
