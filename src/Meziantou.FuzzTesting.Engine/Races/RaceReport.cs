using System.Security.Cryptography;
using System.Text;

namespace Meziantou.FuzzTesting.Engine.Races;

public enum RaceReportKind
{
    /// <summary>Two accesses to the same memory that nothing orders, when one of them is a write.</summary>
    Race,

    /// <summary>A reference shared with another thread without any order. .NET makes the object visible, so it is often harmless.</summary>
    Publication,

    /// <summary>Threads that take the same locks in different orders, so that they can block each other.</summary>
    PossibleDeadlock,

    /// <summary>Threads that wait for each other, and can't continue.</summary>
    Deadlock,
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

/// <summary>A lock, or some work, that a thread has or waits for.</summary>
/// <param name="Lock">The number of the lock in the report, or <see langword="null"/> for the end of a task or of a thread.</param>
/// <param name="Name">The field that has the lock, or an empty string when it is not certain.</param>
/// <param name="Stack">Where the thread took the lock, or waits. Empty for a task.</param>
public sealed record DeadlockResource(int? Lock, string Name, IReadOnlyList<RaceFrame> Stack)
{
    public override string ToString() => Lock is null ? "the end of a task or of a thread" : Name.Length > 0 ? Name : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"lock {Lock}");
}

/// <summary>A thread of a deadlock. It has what another one waits for.</summary>
/// <param name="Thread">The number of the thread in the process.</param>
/// <param name="Input">The number of the input (see <see cref="AgentProcess.InputNumber"/>), or <see langword="null"/>.</param>
/// <param name="Holds">What the thread has.</param>
/// <param name="Requests">What the thread waits for.</param>
public sealed record DeadlockSide(int Thread, long? Input, DeadlockResource Holds, DeadlockResource Requests);

/// <summary>A problem found by the race detector.</summary>
public sealed class RaceReport
{
    internal RaceReport(RaceReportKind kind, IReadOnlyList<RaceAccess> accesses, ulong? seed)
    {
        Kind = kind;
        Accesses = accesses;
        Seed = seed;
        Hash = ComputeHash(kind, accesses.Select(access => GetMethod(access.Stack) + "\n" + access.Member + "\n"));
    }

    internal RaceReport(RaceReportKind kind, IReadOnlyList<DeadlockSide> sides, ulong? seed)
    {
        Kind = kind;
        DeadlockSides = sides;
        Seed = seed;
        Hash = ComputeHash(kind, sides.Select(side => $"{GetMethod(side.Holds.Stack)}\n{side.Holds.Name}\n{GetMethod(side.Requests.Stack)}\n{side.Requests.Name}\n"));
    }

    public RaceReportKind Kind { get; }

    /// <summary>The two sides of a race, in the order in which they happened. Empty for a deadlock.</summary>
    public IReadOnlyList<RaceAccess> Accesses { get; } = [];

    /// <summary>The threads of a deadlock. Empty for a race.</summary>
    public IReadOnlyList<DeadlockSide> DeadlockSides { get; } = [];

    /// <summary>The numbers of the inputs that showed it.</summary>
    internal IEnumerable<long> Inputs => Accesses.Select(access => access.Input).Concat(DeadlockSides.Select(side => side.Input)).OfType<long>().Distinct();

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
        // The same bug can block the threads in an execution, and not in another one
        RaceReportKind.PossibleDeadlock or RaceReportKind.Deadlock => "deadlock-",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, message: null),
    };

    /// <summary>Whether the file is an input saved with a report of the detector.</summary>
    public static bool IsReportFile(string path)
    {
        var name = Path.GetFileName(path);
        return Enum.GetValues<RaceReportKind>().Any(kind => name.StartsWith(GetFileNamePrefix(kind), StringComparison.OrdinalIgnoreCase) && name.Length > GetFileNamePrefix(kind).Length);
    }

    private static string GetMethod(IReadOnlyList<RaceFrame> stack) => stack.Count > 0 ? stack[0].Method : "";

    private static string ComputeHash(RaceReportKind kind, IEnumerable<string> sides)
    {
        // The order of the sides depends on the schedule
        var text = GetFileNamePrefix(kind) + "\n" + string.Concat(sides.Order(StringComparer.Ordinal));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
    }
}
