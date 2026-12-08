using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Meziantou.FuzzTesting.Bench;

internal static class ReportCommand
{
    public static int Run(string[] args)
    {
        if (args.Length == 0)
            throw new BenchException("Missing the path of results.json");

        // Several files: their runs are merged (e.g. a run interrupted then completed with --filter)
        BenchResults? merged = null;
        foreach (var path in args)
        {
            var file = Directory.Exists(path) ? Path.Combine(path, "results.json") : path;
            var results = JsonSerializer.Deserialize<BenchResults>(File.ReadAllText(file), BenchResults.JsonOptions) ?? throw new BenchException($"'{file}' is empty");
            if (merged is null)
            {
                merged = results;
            }
            else
            {
                foreach (var config in results.Configs.Where(c => !merged.Configs.Any(m => m.Name == c.Name)))
                    merged.Configs.Add(config);

                merged.Runs.AddRange(results.Runs);
            }
        }

        Console.WriteLine(Report.Format(merged!));
        return 0;
    }
}

internal static class Report
{
    /// <summary>A coverage difference smaller than this is counted as a tie.</summary>
    private const double TieThreshold = 0.02;

    public static string Format(BenchResults results)
    {
        var configs = results.Configs.Select(c => c.Name).ToList();
        var baseline = configs[0];
        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"# Fuzzing benchmark, {results.Date:yyyy-MM-dd HH:mm}");
        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture, $"{results.Machine}, {results.ProcessorCount} cores, {results.Parallel} runs at a time, load average {Format(results.LoadAverageAtStart)} at the start and {Format(results.LoadAverageAtEnd)} at the end.");
        sb.AppendLine();
        foreach (var config in results.Configs)
        {
            var arguments = string.Concat(config.Environment.Select(e => $" env:{e.Key}={e.Value}")) + (config.Arguments.Count > 0 ? " " + string.Join(' ', config.Arguments) : "");
            sb.AppendLine(CultureInfo.InvariantCulture, $"- `{config.Name}`: {config.Source}{(config.Commit is null ? "" : $" ({config.Commit})")}{arguments}");
        }

        var coverage = results.Runs.Where(r => r.Kind == "coverage" && r.Error is null).GroupBy(r => r.Target).ToList();
        if (coverage.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## Coverage: features in a fixed number of executions (median of the seeds, min–max)");
            sb.AppendLine();
            sb.Append("| Target |");
            foreach (var config in configs)
                sb.Append(CultureInfo.InvariantCulture, $" `{config}` |");
            foreach (var config in configs.Skip(1))
                sb.Append(CultureInfo.InvariantCulture, $" `{config}` / `{baseline}` |");
            sb.AppendLine();
            sb.Append("| --- |").Append(string.Concat(Enumerable.Repeat(" ---: |", (2 * configs.Count) - 1))).AppendLine();
            foreach (var group in coverage)
            {
                sb.Append(CultureInfo.InvariantCulture, $"| {group.Key} |");
                foreach (var config in configs)
                {
                    var features = group.Where(r => r.Config == config).Select(r => (double)r.Features).ToList();
                    sb.Append(features.Count == 0 ? " |" : $" {Median(features):N0} ({features.Min():N0}–{features.Max():N0}) |");
                }

                var baselineMedian = Median(group.Where(r => r.Config == baseline).Select(r => (double)r.Features).ToList());
                foreach (var config in configs.Skip(1))
                {
                    var median = Median(group.Where(r => r.Config == config).Select(r => (double)r.Features).ToList());
                    sb.Append(CultureInfo.InvariantCulture, $" {FormatRatio(median / baselineMedian)} |");
                }

                sb.AppendLine();
            }

            sb.AppendLine();
            sb.Append("Executions per second (median): ");
            sb.AppendLine(string.Join(", ", configs.Select(config => $"`{config}` {Median(coverage.SelectMany(g => g.Where(r => r.Config == config)).Select(r => r.ExecutionsPerSecond).ToList()):N0}")));
        }

        var bugs = results.Runs.Where(r => r.Kind == "bug").GroupBy(r => r.Target).ToList();
        if (bugs.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## Planted bugs: seeds that found the bug, and executions to find it (median, min–max; ∞: not found in the budget)");
            sb.AppendLine();
            sb.Append("| Target | Budget |");
            foreach (var config in configs)
                sb.Append(CultureInfo.InvariantCulture, $" `{config}` |");
            sb.AppendLine();
            sb.Append("| --- | ---: |").Append(string.Concat(Enumerable.Repeat(" ---: |", configs.Count))).AppendLine();
            foreach (var group in bugs)
            {
                sb.Append(CultureInfo.InvariantCulture, $"| {group.Key} | {group.Max(r => r.Budget):N0} |");
                foreach (var config in configs)
                {
                    var runs = group.Where(r => r.Config == config).ToList();
                    if (runs.Count == 0)
                    {
                        sb.Append(" |");
                        continue;
                    }

                    var executions = runs.Select(r => r.Found ? r.Executions : double.PositiveInfinity).ToList();
                    sb.Append(CultureInfo.InvariantCulture, $" {runs.Count(r => r.Found)}/{runs.Count}, {FormatExecutions(Median(executions))} ({FormatExecutions(executions.Min())}–{FormatExecutions(executions.Max())}) |");
                }

                sb.AppendLine();
            }
        }

        if (configs.Count > 1)
        {
            sb.AppendLine();
            sb.AppendLine("## Summary");
            sb.AppendLine();
            foreach (var config in configs.Skip(1))
            {
                var ratios = coverage
                    .Select(g => Median(g.Where(r => r.Config == config).Select(r => (double)r.Features).ToList()) / Median(g.Where(r => r.Config == baseline).Select(r => (double)r.Features).ToList()))
                    .Where(r => double.IsFinite(r) && r > 0)
                    .ToList();
                var foundBaseline = bugs.Sum(g => g.Count(r => r.Config == baseline && r.Found));
                var found = bugs.Sum(g => g.Count(r => r.Config == config && r.Found));
                var total = bugs.Sum(g => g.Count(r => r.Config == config));
                var faster = 0;
                var slower = 0;
                foreach (var group in bugs)
                {
                    var b = Median(group.Where(r => r.Config == baseline).Select(r => r.Found ? r.Executions : double.PositiveInfinity).ToList());
                    var c = Median(group.Where(r => r.Config == config).Select(r => r.Found ? r.Executions : double.PositiveInfinity).ToList());
                    if (c < b / 1.5 || (double.IsInfinity(b) && double.IsFinite(c)))
                        faster++;
                    else if (b < c / 1.5 || (double.IsInfinity(c) && double.IsFinite(b)))
                        slower++;
                }

                sb.Append(CultureInfo.InvariantCulture, $"- `{config}` vs `{baseline}`: ");
                if (ratios.Count > 0)
                {
                    var geometricMean = Math.Exp(ratios.Average(Math.Log));
                    sb.Append(CultureInfo.InvariantCulture, $"coverage {FormatRatio(geometricMean)} (geometric mean), better on {ratios.Count(r => r > 1 + TieThreshold)}, worse on {ratios.Count(r => r < 1 - TieThreshold)} of {ratios.Count} targets (±{TieThreshold:P0} is a tie)");
                }

                if (total > 0)
                {
                    sb.Append(ratios.Count > 0 ? "; " : "");
                    sb.Append(CultureInfo.InvariantCulture, $"planted bugs found {found}/{total} ({foundBaseline} for `{baseline}`), found faster on {faster} and slower on {slower} of {bugs.Count} targets (1.5× on the median)");
                }

                sb.AppendLine();
            }
        }

        var errors = results.Runs.Where(r => r.Error is not null).ToList();
        if (errors.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## Errors");
            sb.AppendLine();
            foreach (var error in errors)
                sb.AppendLine(CultureInfo.InvariantCulture, $"- `{error.Config}` {error.Target} seed {error.Seed}: {error.Error}");
        }

        return sb.ToString();
    }

    private static double Median(List<double> values)
    {
        if (values.Count == 0)
            return double.NaN;

        values.Sort();
        var middle = values.Count / 2;
        return values.Count % 2 == 1 ? values[middle] : (values[middle - 1] + values[middle]) / 2;
    }

    private static string FormatRatio(double ratio) => double.IsFinite(ratio) ? (ratio - 1).ToString("+0.0%;-0.0%;0.0%", CultureInfo.InvariantCulture) : "";

    private static string FormatExecutions(double value)
    {
        if (double.IsInfinity(value))
            return "∞";

        return value switch
        {
            >= 1_000_000 => (value / 1_000_000).ToString("0.##M", CultureInfo.InvariantCulture),
            >= 1_000 => (value / 1_000).ToString("0.#k", CultureInfo.InvariantCulture),
            _ => value.ToString("0", CultureInfo.InvariantCulture),
        };
    }

    private static string Format(double? value) => value?.ToString("0.0", CultureInfo.InvariantCulture) ?? "n/a";
}
