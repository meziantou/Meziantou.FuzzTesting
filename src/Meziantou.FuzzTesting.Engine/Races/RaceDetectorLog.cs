using System.Text;
using System.Text.Json;

namespace Meziantou.FuzzTesting.Engine.Races;

/// <summary>A report in the log of a process.</summary>
internal sealed class LoggedRace(RaceReport report)
{
    public RaceReport Report { get; } = report;

    /// <summary>How many times it was seen in the process.</summary>
    public long Count { get; set; } = 1;
}

/// <summary>An input (or two) that showed a race.</summary>
internal sealed record RaceOccurrence(LoggedRace Race, IReadOnlyList<long> Inputs);

/// <summary>Reads what the detector writes in a process, while the process runs.</summary>
internal sealed class RaceDetectorLog(string path, RaceSymbols symbols)
{
    private readonly Dictionary<int, LoggedRace> _races = [];
    private readonly List<byte> _partialLine = [];
    private long _position;

    /// <summary>The detector started. Otherwise, <see cref="Errors"/> says why.</summary>
    public bool IsReady { get; private set; }

    /// <summary>The process exited normally. Otherwise, the last counts can be missing.</summary>
    public bool IsComplete { get; private set; }

    public List<string> Errors { get; } = [];

    /// <summary>Why races may be missed.</summary>
    public List<string> Warnings { get; } = [];

    /// <summary>The methods without hooks.</summary>
    public List<string> SkippedMethods { get; } = [];

    /// <summary>The assemblies whose code is checked.</summary>
    public List<string> CheckedModules { get; } = [];

    public IReadOnlyCollection<LoggedRace> Races => _races.Values;

    /// <summary>Reads the new lines. Returns the races that were seen, once for each input.</summary>
    public List<RaceOccurrence> Read()
    {
        byte[] data;
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            if (stream.Length <= _position)
                return [];

            data = new byte[stream.Length - _position];
            stream.Position = _position;
            stream.ReadExactly(data);
            _position += data.Length;
        }

        var occurrences = new List<RaceOccurrence>();
        var start = 0;
        while (Array.IndexOf(data, (byte)'\n', start) is var end and >= 0)
        {
            _partialLine.AddRange(data.AsSpan(start, end - start));
            start = end + 1;
            ReadLine(Encoding.UTF8.GetString([.. _partialLine]), occurrences);
            _partialLine.Clear();
        }

        _partialLine.AddRange(data.AsSpan(start));
        return occurrences;
    }

    private void ReadLine(string text, List<RaceOccurrence> occurrences)
    {
        JsonElement line;
        try
        {
            line = JsonElement.Parse(text);
        }
        catch (JsonException ex)
        {
            throw new FuzzerException($"The log of the race detector is not valid: {ex.Message}", ex);
        }

        switch (GetString(line, "kind"))
        {
            case "ready":
                IsReady = true;
                break;

            case "end":
                IsComplete = true;
                break;

            case "error":
                Errors.Add(GetString(line, "message"));
                break;

            case "warning":
                Warnings.Add(GetString(line, "message"));
                break;

            case "skipped":
                SkippedMethods.Add(GetString(line, "method") + ": " + GetString(line, "reason"));
                break;

            case "checked":
                CheckedModules.Add(GetString(line, "module"));
                break;

            case "race":
                AddRace(RaceReportKind.Race, line, occurrences);
                break;

            case "publication":
                AddRace(RaceReportKind.Publication, line, occurrences);
                break;

            case "possible-deadlock":
                AddDeadlock(RaceReportKind.PossibleDeadlock, line, occurrences);
                break;

            case "deadlock":
                AddDeadlock(RaceReportKind.Deadlock, line, occurrences);
                break;

            case "again":
                if (_races.TryGetValue(line.GetProperty("report").GetInt32(), out var again))
                {
                    occurrences.Add(new RaceOccurrence(again, [.. line.GetProperty("inputs").EnumerateArray().Select(GetInput).OfType<long>().Distinct()]));
                }

                break;

            case "count":
                if (_races.TryGetValue(line.GetProperty("report").GetInt32(), out var counted))
                {
                    counted.Count = Math.Max(counted.Count, line.GetProperty("count").GetInt64());
                }

                break;
        }
    }

    private void AddRace(RaceReportKind kind, JsonElement line, List<RaceOccurrence> occurrences)
        => Add(new RaceReport(kind, [.. line.GetProperty("accesses").EnumerateArray().Select(ReadAccess)], GetSeed(line)), line, occurrences);

    private void AddDeadlock(RaceReportKind kind, JsonElement line, List<RaceOccurrence> occurrences)
        => Add(new RaceReport(kind, [.. line.GetProperty("sides").EnumerateArray().Select(ReadSide)], GetSeed(line)), line, occurrences);

    private void Add(RaceReport report, JsonElement line, List<RaceOccurrence> occurrences)
    {
        var race = new LoggedRace(report);
        _races[line.GetProperty("report").GetInt32()] = race;
        occurrences.Add(new RaceOccurrence(race, [.. report.Inputs]));
    }

    private static ulong? GetSeed(JsonElement line) => line.TryGetProperty("seed", out var value) ? value.GetUInt64() : null;

    private DeadlockSide ReadSide(JsonElement side) => new(
        side.GetProperty("thread").GetInt32(),
        GetInput(side),
        ReadResource(side.GetProperty("holds")[0]),
        ReadResource(side.GetProperty("requests")[0]));

    private DeadlockResource ReadResource(JsonElement resource)
    {
        var name = GetString(resource, "name");
        return new DeadlockResource(
            resource.TryGetProperty("number", out var number) ? number.GetInt32() : null,
            name.Length > 0 ? RaceNames.GetMember(name) : "",
            [.. resource.GetProperty("stack").EnumerateArray().Select(ReadFrame)]);
    }

    private RaceAccess ReadAccess(JsonElement access) => new(
        GetString(access, "operation"),
        RaceNames.GetMember(GetString(access, "field")),
        access.GetProperty("thread").GetInt32(),
        GetInput(access),
        [.. access.GetProperty("stack").EnumerateArray().Select(ReadFrame)]);

    private RaceFrame ReadFrame(JsonElement frame)
    {
        // A frame without a name is a method that the detector doesn't know
        if (!frame.TryGetProperty("method", out var method))
            return new RaceFrame("(unknown)", File: null, Line: 0);

        var (file, number) = symbols.Find(GetString(frame, "module"), frame.GetProperty("token").GetInt32(), frame.GetProperty("offset").GetInt32());
        return new RaceFrame(RaceNames.GetMethod(method.GetString()!), file, number);
    }

    private static long? GetInput(JsonElement element) => element.TryGetProperty("input", out var input) ? input.GetInt64() : null;

    private static string GetString(JsonElement element, string name) => element.TryGetProperty(name, out var value) ? value.GetString() ?? "" : "";
}
