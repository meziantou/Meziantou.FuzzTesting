using System.Globalization;
using System.Text;

namespace Meziantou.FuzzTesting.Engine.Races;

/// <summary>An input that the target ran with the race detector.</summary>
/// <param name="Name">The path of the file, or a description for a seed of the target.</param>
/// <param name="Data">The input.</param>
public sealed record RaceInput(string Name, byte[] Data);

/// <summary>A problem found by the race detector, with all the times that it was seen.</summary>
public sealed class RaceFinding
{
    private readonly List<LoggedRace> _races = [];
    private readonly HashSet<string> _places = new(StringComparer.Ordinal);

    internal RaceFinding(LoggedRace race)
    {
        Report = race.Report;
        Add(race);
    }

    /// <summary>The first report.</summary>
    public RaceReport Report { get; }

    /// <summary>How many times it was seen, in all the processes.</summary>
    public long Count => _races.Sum(race => race.Count);

    /// <summary>
    /// The smallest inputs that showed it, from the first one: usually one, or two when the work left running by an input races
    /// with another input. Empty when the program has no input.
    /// </summary>
    public IReadOnlyList<RaceInput> Inputs { get; private set; } = [];

    /// <summary>The file of the input, when it was saved.</summary>
    public string? InputPath { get; internal set; }

    /// <summary>The other pairs of lines of the same methods, when there are several.</summary>
    public IEnumerable<string> OtherPlaces => _places.Skip(1);

    internal void Add(LoggedRace race)
    {
        if (!_races.Contains(race))
        {
            _races.Add(race);
            _places.Add(DescribePlaces(race.Report));
        }
    }

    /// <summary>Keeps the inputs when they are smaller than the known ones.</summary>
    internal bool AddInputs(IReadOnlyList<RaceInput> inputs)
    {
        if (inputs.Count == 0 || (Inputs.Count > 0 && GetSize(inputs).CompareTo(GetSize(Inputs)) >= 0))
            return false;

        Inputs = inputs;
        return true;

        // A single input is easier to understand than two
        static (int, long) GetSize(IReadOnlyList<RaceInput> inputs) => (inputs.Count, inputs.Sum(input => (long)input.Data.Length));
    }

    /// <summary>The text of the report.</summary>
    public string Format()
    {
        var text = new StringBuilder();
        var report = Report;
        text.Append(CultureInfo.InvariantCulture, $"=={RaceReport.GetFileNamePrefix(report.Kind).TrimEnd('-')}== {report.Accesses[0].Member}").AppendLine();
        for (var i = 0; i < report.Accesses.Count; i++)
        {
            var access = report.Accesses[i];
            text.Append(i == 0 ? "First: " : "Then: ").Append(access.Operation);
            if (access.Member != report.Accesses[0].Member)
            {
                text.Append(" of ").Append(access.Member);
            }

            text.Append(CultureInfo.InvariantCulture, $" by thread {access.Thread}");
            if (Inputs.Count > 1)
            {
                // The first access comes from the oldest input, unless the work that this input left running was late
                var isOldest = access.Input == report.Accesses.Min(other => other.Input);
                text.Append(" for the input ").Append(Inputs[isOldest ? 0 : 1].Name);
            }

            text.AppendLine();
            foreach (var frame in access.Stack)
            {
                text.Append("   ").Append(frame).AppendLine();
            }
        }

        foreach (var place in OtherPlaces)
        {
            text.AppendLine("Also between:").AppendLine(place);
        }

        text.Append(CultureInfo.InvariantCulture, $"Seen: {Count} time(s)").AppendLine();
        if (report.Seed is not null)
        {
            text.Append(CultureInfo.InvariantCulture, $"{RaceReportFile.SeedLabel}{report.Seed}").AppendLine();
        }

        text.Append("Hash: ").AppendLine(report.Hash);
        return text.ToString();
    }

    private static string DescribePlaces(RaceReport report)
        => string.Join(Environment.NewLine, report.Accesses.Select(access => "   " + access.Operation + (access.Stack.Count > 0 ? " " + access.Stack[0] : "")));
}
