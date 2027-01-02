using System.Security.Cryptography;
using System.Text;

namespace Meziantou.FuzzTesting.Engine.Races;

public enum RaceReportKind
{
    /// <summary>Two accesses to the same memory that nothing orders, when one of them is a write.</summary>
    Race,

    /// <summary>A reference shared with another thread without any order. .NET makes the object visible, so it is often harmless.</summary>
    Publication,
}

/// <param name="Method">The method, as in the stack trace of an exception.</param>
/// <param name="File">The source file, or <see langword="null"/> without symbols.</param>
/// <param name="Line">The line, or 0 without symbols.</param>
public sealed record RaceFrame(string Method, string? File, int Line)
{
    public override string ToString() => File is null ? "at " + Method : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"at {Method} in {File}:line {Line}");
}

/// <summary>One side of a race.</summary>
/// <param name="Operation">Read, write or atomic update.</param>
/// <param name="Member">The field, the element, or the method of the collection.</param>
/// <param name="Thread">The number of the thread in the process.</param>
/// <param name="Input">The number of the input (see <see cref="AgentProcess.InputNumber"/>), or <see langword="null"/>.</param>
/// <param name="Stack">The calls, from the innermost one.</param>
public sealed record RaceAccess(string Operation, string Member, int Thread, long? Input, IReadOnlyList<RaceFrame> Stack);

/// <summary>A problem found by the race detector.</summary>
public sealed class RaceReport
{
    internal RaceReport(RaceReportKind kind, IReadOnlyList<RaceAccess> accesses, ulong? seed)
    {
        Kind = kind;
        Accesses = accesses;
        Seed = seed;
        Hash = ComputeHash(kind, accesses);
    }

    public RaceReportKind Kind { get; }

    /// <summary>The two sides, in the order in which they happened.</summary>
    public IReadOnlyList<RaceAccess> Accesses { get; }

    /// <summary>The seed of the delays, or <see langword="null"/> without delays.</summary>
    public ulong? Seed { get; }

    /// <summary>Identifies the reports with the same cause: same kind, methods and members. It doesn't depend on the execution.</summary>
    public string Hash { get; }

    /// <summary>The name of the files of the report.</summary>
    public string Name => GetFileNamePrefix(Kind) + Hash;

    internal static string GetFileNamePrefix(RaceReportKind kind) => kind switch
    {
        RaceReportKind.Race => "race-",
        RaceReportKind.Publication => "publication-",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, message: null),
    };

    /// <summary>Whether the file is an input saved with a report of the detector.</summary>
    public static bool IsReportFile(string path)
    {
        var name = Path.GetFileName(path);
        return Enum.GetValues<RaceReportKind>().Any(kind => name.StartsWith(GetFileNamePrefix(kind), StringComparison.OrdinalIgnoreCase) && name.Length > GetFileNamePrefix(kind).Length);
    }

    private static string ComputeHash(RaceReportKind kind, IReadOnlyList<RaceAccess> accesses)
    {
        // The order of the two sides depends on the schedule
        var sides = accesses.Select(access => (access.Stack.Count > 0 ? access.Stack[0].Method : "") + "\n" + access.Member + "\n").Order(StringComparer.Ordinal);
        var text = GetFileNamePrefix(kind) + "\n" + string.Concat(sides);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
    }
}
