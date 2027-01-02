using System.Globalization;
using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Meziantou.FuzzTesting.RaceDetector.Tests;

internal sealed record Frame(string Method, string? File, int Line)
{
    /// <summary>The text of the line, which doesn't change when another line is added above it.</summary>
    public string Text => File is null ? "" : System.IO.File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Sources", File)).ElementAt(Line - 1).Trim();

    public override string ToString() => $"{Method} ({File}:{Line})";
}

/// <param name="Input">The input of the fuzzer, or <see langword="null"/> when the program has no input</param>
internal sealed record Access(string Operation, string Field, int? Input, IReadOnlyList<Frame> Stack);

internal sealed record Race(IReadOnlyList<Access> Accesses)
{
    public override string ToString() => string.Join(" / ", Accesses.Select(access => $"{access.Operation} {access.Field} at {string.Join(" < ", access.Stack)}"));
}

/// <param name="Kind"><c>lock</c>, or <c>work</c> for a task or a thread</param>
/// <param name="Number">The number of the lock in the report</param>
internal sealed record LockUse(string Kind, int? Number, string Name, IReadOnlyList<Frame> Stack);

internal sealed record DeadlockSide(int Thread, LockUse Holds, LockUse Requests);

/// <summary>Threads that wait, or can wait, for each other.</summary>
internal sealed record Deadlock(IReadOnlyList<DeadlockSide> Sides);

/// <summary>The execution of a program of RaceDetector.Targets, in its own process.</summary>
internal sealed partial class Execution
{
    private const string ClassId = "{65CDE301-BC68-4514-BE29-81B5C6FCAED4}";
    private static readonly string TargetsPath = Path.Combine(AppContext.BaseDirectory, "RaceDetector.Targets.dll");

    public required int ExitCode { get; init; }
    public required string Output { get; init; }
    public required string Error { get; init; }

    /// <summary>The lines written by the detector.</summary>
    public required IReadOnlyList<JsonElement> Log { get; init; }

    public IReadOnlyList<Race> Races => ReadRaces("race");

    /// <summary>The references that were shared without any order, which is often harmless.</summary>
    public IReadOnlyList<Race> Publications => ReadRaces("publication");

    public IReadOnlyList<Deadlock> PossibleDeadlocks => ReadDeadlocks("possible-deadlock");

    public IReadOnlyList<Deadlock> Deadlocks => ReadDeadlocks("deadlock");

    /// <summary>What decided the delays.</summary>
    public ulong? Seed => Assert.Single(OfKind("ready")).TryGetProperty("seed", out var seed) ? seed.GetUInt64() : null;

    public IEnumerable<JsonElement> OfKind(string kind) => Log.Where(line => line.GetProperty("kind").GetString() == kind);

    private IReadOnlyList<Race> ReadRaces(string kind) => [.. OfKind(kind).Select(race => new Race([.. race.GetProperty("accesses").EnumerateArray().Select(ReadAccess)]))];

    private IReadOnlyList<Deadlock> ReadDeadlocks(string kind) => [.. OfKind(kind).Select(deadlock => new Deadlock([.. deadlock.GetProperty("sides").EnumerateArray().Select(ReadSide)]))];

    private static DeadlockSide ReadSide(JsonElement side) => new(side.GetProperty("thread").GetInt32(), ReadLockUse(side.GetProperty("holds")[0]), ReadLockUse(side.GetProperty("requests")[0]));

    private static LockUse ReadLockUse(JsonElement use) => new(
        use.GetProperty("kind").GetString()!,
        use.TryGetProperty("number", out var number) ? number.GetInt32() : null,
        use.TryGetProperty("name", out var name) ? name.GetString()! : "",
        [.. use.GetProperty("stack").EnumerateArray().Select(ReadFrame)]);

    public static Task<Execution> RunAsync(params string[] arguments) => RunWithAsync(variables: [], arguments);

    /// <summary>Runs the program with the detector, and checks that both worked until the end.</summary>
    public static Task<Execution> RunWithAsync(Dictionary<string, string> variables, params string[] arguments) => RunWithAsync(TargetsPath, variables, arguments);

    public static async Task<Execution> RunWithAsync(string path, Dictionary<string, string> variables, params string[] arguments)
    {
        var result = await StartProgramAsync(path, DetectorLibrary.GetPath(), variables, arguments);
        Assert.True(result.ExitCode == 0, $"Exit code {result.ExitCode}\n{result.Output}\n{result.Error}");
        Assert.Empty(result.OfKind("error"));
        Assert.Empty(result.OfKind("skipped"));
        Assert.Single(result.OfKind("ready"));
        Assert.Single(result.OfKind("end"));
        if (arguments is not ["LockOrder" or "RacyLocks" or "BlockedLocks", ..])
        {
            Assert.Empty(result.PossibleDeadlocks);
            Assert.Empty(result.Deadlocks);
        }

        if (!variables.ContainsKey("MEZIANTOU_RACE_MEMORY"))
        {
            Assert.Empty(result.OfKind("warning"));
        }

        return result;
    }

    /// <summary>Runs the program twice: as it is, and with random delays around its synchronization.</summary>
    public static Task<Execution[]> RunWithAndWithoutDelaysAsync(params string[] arguments)
        => Task.WhenAll(RunAsync(arguments), RunDelayedAsync(seed: null, arguments));

    /// <param name="seed">What decides the delays, or <see langword="null"/> for other ones each time</param>
    public static Task<Execution> RunDelayedAsync(ulong? seed, params string[] arguments)
    {
        var variables = new Dictionary<string, string> { ["MEZIANTOU_RACE_DELAY"] = "1", ["MEZIANTOU_RACE_TRACE"] = "1" };
        if (seed is not null)
        {
            variables["MEZIANTOU_RACE_SEED"] = seed.Value.ToString(CultureInfo.InvariantCulture);
        }

        return RunWithAsync(variables, arguments);
    }

    /// <summary>Runs the program many times, as a race depends on the scheduling of the threads.</summary>
    public static async Task<Execution[]> RunManyAsync(int count, params string[] arguments)
    {
        var results = new Execution[count];
        await Parallel.ForEachAsync(Enumerable.Range(0, count), TestContext.Current.CancellationToken, async (i, _) => results[i] = await RunAsync(arguments));
        return results;
    }

    /// <param name="library">The detector, or <see langword="null"/> to run without it</param>
    public static Task<Execution> StartAsync(string? library, Dictionary<string, string> variables, params string[] arguments)
        => StartProgramAsync(TargetsPath, library, variables, arguments);

    public static async Task<Execution> StartProgramAsync(string path, string? library, Dictionary<string, string> variables, params string[] arguments)
    {
        var log = Path.Combine(Path.GetTempPath(), $"race-{Guid.NewGuid():N}.jsonl");
        var host = Path.GetFileNameWithoutExtension(Environment.ProcessPath) == "dotnet" ? Environment.ProcessPath! : "dotnet";
        var start = new ProcessStartInfo(host, [path, .. arguments])
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        if (library is not null)
        {
            start.Environment["CORECLR_ENABLE_PROFILING"] = "1";
            start.Environment["CORECLR_PROFILER"] = ClassId;
            start.Environment[DetectorLibrary.RuntimeVariable] = library;
            start.Environment["MEZIANTOU_RACE_LOG"] = log;
        }

        foreach (var (name, value) in variables)
        {
            start.Environment[name] = value;
        }

        try
        {
            using var process = Process.Start(start)!;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(2));
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                throw;
            }

            return new Execution
            {
                ExitCode = process.ExitCode,
                Output = await output,
                Error = await error,
                Log = File.Exists(log) ? [.. File.ReadLines(log).Select(line => JsonElement.Parse(line))] : [],
            };
        }
        finally
        {
            File.Delete(log);
        }
    }

    private static Access ReadAccess(JsonElement access) => new(
        access.GetProperty("operation").GetString()!,
        access.GetProperty("field").GetString()!,
        access.TryGetProperty("input", out var input) ? input.GetInt32() : null,
        [.. access.GetProperty("stack").EnumerateArray().Select(ReadFrame)]);

    private static Frame ReadFrame(JsonElement frame)
    {
        var name = SimplifyName(frame.GetProperty("method").GetString()!);
        var module = frame.GetProperty("module").GetString()!;
        if (!string.Equals(Path.GetFileName(module), Path.GetFileName(TargetsPath), StringComparison.OrdinalIgnoreCase))
        {
            return new Frame(name, File: null, Line: 0);
        }

        using var symbols = File.OpenRead(Path.ChangeExtension(TargetsPath, ".pdb"));
        using var provider = MetadataReaderProvider.FromPortablePdbStream(symbols);
        var reader = provider.GetMetadataReader();
        var method = (MethodDefinitionHandle)MetadataTokens.EntityHandle(frame.GetProperty("token").GetInt32());
        var points = reader.GetMethodDebugInformation(method).GetSequencePoints()
            .Where(point => !point.IsHidden && point.Offset <= frame.GetProperty("offset").GetInt32())
            .ToArray();
        if (points.Length == 0)
        {
            return new Frame(name, File: null, Line: 0); // The method that starts an async method or an iterator has no line
        }

        var point = points[^1];
        var path = reader.GetString(reader.GetDocument(point.Document).Name);
        return new Frame(name, path[(path.LastIndexOfAny(['/', '\\']) + 1)..], point.StartLine);
    }

    /// <summary>
    /// The name written in the source: the compiler moves the body of iterators, lambdas, and async methods in .NET 10, to other methods.
    /// </summary>
    private static string SimplifyName(string name)
    {
        var generated = GeneratedName().Match(name);
        return generated.Success ? generated.Groups["name"].Value : name[(name.LastIndexOf('.') + 1)..];
    }

    [GeneratedRegex("<(?<name>[A-Za-z0-9]+)>[bd]_", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex GeneratedName();
}
