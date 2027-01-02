using System.Globalization;
using System.Text;

namespace Meziantou.FuzzTesting.Engine.Races;

/// <summary>
/// The files of a race: <c>race-&lt;hash&gt;</c> is the input, as for a crash, and <c>race-&lt;hash&gt;.txt</c> the report. The report
/// also has what is needed to run the input again: the seed of the delays, and the input that ran before when the race is between
/// two inputs.
/// </summary>
internal static class RaceReportFile
{
    public const string SeedLabel = "Seed of the delays: ";
    private const string PreviousInputLabel = "Previous input (base64): ";

    /// <summary>Saves the report, unless a previous run already did it.</summary>
    /// <param name="directory">The directory of the crashes.</param>
    /// <param name="finding">The race.</param>
    /// <param name="overwrite">The file was saved by this run.</param>
    public static void Save(string directory, RaceFinding finding, bool overwrite)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, finding.Report.Name);
        finding.InputPath = path;
        if (File.Exists(path) && !overwrite)
            return;

        var input = finding.Inputs[^1].Data;
        var text = new StringBuilder(finding.Format());
        text.Append(CultureInfo.InvariantCulture, $"Input length: {input.Length}").AppendLine();
        text.Append("Input (hex): ").Append(Convert.ToHexString(input.AsSpan(0, Math.Min(input.Length, 1024)))).AppendLine(input.Length > 1024 ? "..." : "");
        text.Append("Input (base64): ").AppendLine(Convert.ToBase64String(input));
        if (finding.Inputs.Count > 1)
        {
            text.Append(PreviousInputLabel).AppendLine(Convert.ToBase64String(finding.Inputs[0].Data));
        }

        File.WriteAllBytes(path, input);
        File.WriteAllText(path + ".txt", text.ToString());
    }

    /// <summary>Reads how to run the input again. The report can be missing: only the input is needed.</summary>
    /// <exception cref="FuzzerException">The report is not valid.</exception>
    public static (ulong? Seed, byte[]? PreviousInput) Read(string inputPath)
    {
        ulong? seed = null;
        byte[]? previous = null;
        var path = inputPath + ".txt";
        if (!File.Exists(path))
            return (seed, previous);

        try
        {
            foreach (var line in File.ReadLines(path))
            {
                if (line.StartsWith(SeedLabel, StringComparison.Ordinal))
                {
                    seed = ulong.Parse(line.AsSpan(SeedLabel.Length), CultureInfo.InvariantCulture);
                }
                else if (line.StartsWith(PreviousInputLabel, StringComparison.Ordinal))
                {
                    previous = Convert.FromBase64String(line[PreviousInputLabel.Length..]);
                }
            }
        }
        catch (Exception ex) when (ex is FormatException or OverflowException)
        {
            throw new FuzzerException($"The report '{path}' is not valid: {ex.Message}", ex);
        }

        return (seed, previous);
    }
}
