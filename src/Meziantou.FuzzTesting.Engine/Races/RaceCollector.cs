using System.Globalization;

namespace Meziantou.FuzzTesting.Engine.Races;

/// <summary>What the race detector found.</summary>
public sealed class RaceResult
{
    /// <summary>The races, the deadlocks and the publications.</summary>
    public IReadOnlyList<RaceFinding> Findings { get; init; } = [];

    /// <summary>The number of findings hidden by the suppressions.</summary>
    public int SuppressedCount { get; init; }

    /// <summary>The number of inputs that crashed the target.</summary>
    public int CrashCount { get; init; }

    /// <summary>The exit code of the command, or <see langword="null"/> when a target ran, or when the command was stopped.</summary>
    public int? CommandExitCode { get; init; }

    /// <summary>Whether there is a race or a deadlock.</summary>
    public bool HasRaces => Findings.Any(finding => finding.Report.Kind != RaceReportKind.Publication);

    public bool HasPublications => Findings.Any(finding => finding.Report.Kind == RaceReportKind.Publication);
}

/// <summary>Merges the reports of all the processes and of all the inputs: each problem is reported once.</summary>
internal sealed class RaceCollector(RaceDetectorSession session, RaceSuppressions? suppressions, Action<string> log)
{
    private readonly Dictionary<string, RaceFinding> _findings = new(StringComparer.Ordinal);
    private readonly HashSet<string> _suppressed = new(StringComparer.Ordinal);

    public IReadOnlyCollection<RaceFinding> Findings => _findings.Values;

    public int SuppressedCount => _suppressed.Count;

    /// <summary>Reads the new reports. Returns the findings that are new, or that have a smaller input.</summary>
    /// <param name="getInput">Gives the input that has a number.</param>
    public List<RaceFinding> Read(Func<long, RaceInput>? getInput)
    {
        var changed = new List<RaceFinding>();
        foreach (var (race, inputs) in session.Read())
        {
            var report = race.Report;
            if (suppressions?.Contains(report) is true)
            {
                _suppressed.Add(report.Name);
                continue;
            }

            if (_findings.TryGetValue(report.Name, out var finding))
            {
                finding.Add(race);
            }
            else
            {
                finding = new RaceFinding(race);
                _findings.Add(report.Name, finding);
                changed.Add(finding);
            }

            if (getInput is not null && finding.AddInputs([.. inputs.Order().Select(getInput)]) && !changed.Contains(finding))
            {
                changed.Add(finding);
            }
        }

        return changed;
    }

    /// <summary>Writes the findings, and why some may be missing. A quiet run must mean something.</summary>
    public void WriteSummary()
    {
        foreach (var finding in Findings.OrderBy(finding => finding.Report.Kind))
        {
            log("");
            log(finding.Format().TrimEnd());
            if (finding.Inputs.Count > 0)
            {
                log("Input: " + string.Join(", then ", finding.Inputs.Select(input => string.Create(CultureInfo.InvariantCulture, $"{input.Name} ({input.Data.Length} bytes)"))));
            }

            if (finding.InputPath is not null)
            {
                log("Saved: " + finding.InputPath);
            }
        }

        log("");
        foreach (var warning in session.Processes.SelectMany(process => process.Warnings).Distinct(StringComparer.Ordinal))
        {
            log("WARNING: " + warning);
        }

        var skipped = session.Processes.SelectMany(process => process.SkippedMethods).Distinct(StringComparer.Ordinal).ToList();
        if (skipped.Count > 0)
        {
            log(string.Create(CultureInfo.InvariantCulture, $"WARNING: {skipped.Count} method(s) can't be checked, races may be missed. The first one is {skipped[0]}"));
        }

        var races = Findings.Count(finding => finding.Report.Kind == RaceReportKind.Race);
        var publications = Findings.Count(finding => finding.Report.Kind == RaceReportKind.Publication);
        log(string.Create(CultureInfo.InvariantCulture, $"{races} race(s), {publications} publication(s), {Findings.Count - races - publications} deadlock(s)") + (SuppressedCount > 0 ? string.Create(CultureInfo.InvariantCulture, $", {SuppressedCount} suppressed") : ""));
    }
}
