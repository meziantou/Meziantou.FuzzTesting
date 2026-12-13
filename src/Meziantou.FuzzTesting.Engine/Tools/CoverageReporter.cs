using System.Globalization;
using System.Net;
using System.Text;
using Meziantou.FuzzTesting.Instrumentation;

namespace Meziantou.FuzzTesting.Engine.Tools;

public sealed class CoverageReporterOptions : TargetToolOptions
{
    /// <summary>Input files or directories (e.g. the corpus).</summary>
    public required IReadOnlyList<string> Inputs { get; init; }

    /// <summary>The directory where <c>coverage.txt</c> and <c>coverage.html</c> are written. <see langword="null"/>: no files.</summary>
    public string? OutputDirectory { get; init; }

    /// <summary>Directory for the agent (and the instrumented assemblies without <see cref="TargetToolOptions.InstrumentationCacheDirectory"/>). Defaults to a temporary directory.</summary>
    public string? WorkDirectory { get; init; }

    /// <summary>The assemblies to instrument (<see cref="InstrumentationOptions.TraceBlocks"/> is always set).</summary>
    public InstrumentationOptions Instrumentation { get; init; } = new() { InstrumentComparisons = false };

    /// <summary>Size of the block bitmap in bytes; larger values reduce the collisions between block ids.</summary>
    public int BlockTraceSize { get; init; } = 1 << 17;
}

/// <summary>A basic block and whether an input ran it.</summary>
public sealed record BlockCoverage(string Assembly, string Method, int Id, int ILOffset, string? Document, int? Line, bool Covered);

/// <summary>The blocks of a method.</summary>
public sealed record MethodCoverage(string Assembly, string Method, string? Document, int? FirstLine, int BlockCount, int CoveredBlockCount)
{
    public double Ratio => BlockCount == 0 ? 0 : (double)CoveredBlockCount / BlockCount;
}

public sealed class CoverageReport
{
    public required int InputCount { get; init; }

    public required int CrashCount { get; init; }

    public required IReadOnlyList<BlockCoverage> Blocks { get; init; }

    public int BlockCount => Blocks.Count;

    public int CoveredBlockCount => Blocks.Count(b => b.Covered);

    public double Ratio => BlockCount == 0 ? 0 : (double)CoveredBlockCount / BlockCount;

    public IReadOnlyList<MethodCoverage> Methods => [.. Blocks
        .GroupBy(b => (b.Assembly, b.Method))
        .Select(g => new MethodCoverage(g.Key.Assembly, g.Key.Method, g.FirstOrDefault(b => b.Document is not null)?.Document, g.Where(b => b.Line is not null).Min(b => b.Line), g.Count(), g.Count(b => b.Covered)))
        .OrderBy(m => m.Assembly, StringComparer.Ordinal)
        .ThenBy(m => m.Method, StringComparer.Ordinal)];

    /// <summary>The status of the source lines that start a block: covered if all their blocks ran, partial if some did.</summary>
    public IReadOnlyDictionary<string, SortedDictionary<int, LineCoverage>> GetLines()
    {
        var result = new Dictionary<string, SortedDictionary<int, LineCoverage>>(StringComparer.Ordinal);
        foreach (var block in Blocks)
        {
            if (block.Document is null || block.Line is not { } line)
                continue;

            if (!result.TryGetValue(block.Document, out var lines))
            {
                lines = [];
                result.Add(block.Document, lines);
            }

            lines.TryGetValue(line, out var current);
            var status = block.Covered ? LineCoverage.Covered : LineCoverage.NotCovered;
            lines[line] = current == LineCoverage.None || current == status ? status : LineCoverage.Partial;
        }

        return result;
    }

    public string ToText()
    {
        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"Inputs: {InputCount} ({CrashCount} crash(es))");
        foreach (var assembly in Blocks.GroupBy(b => b.Assembly).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var covered = assembly.Count(b => b.Covered);
            sb.AppendLine(CultureInfo.InvariantCulture, $"{assembly.Key}: {FormatRatio(covered, assembly.Count())} blocks");
        }

        sb.AppendLine(CultureInfo.InvariantCulture, $"Total: {FormatRatio(CoveredBlockCount, BlockCount)} blocks");
        sb.AppendLine();
        foreach (var method in Methods)
        {
            var location = method.Document is null ? "" : $" ({Path.GetFileName(method.Document)}:{method.FirstLine})";
            sb.AppendLine(CultureInfo.InvariantCulture, $"{method.Ratio,7:P0}  {method.CoveredBlockCount,5}/{method.BlockCount,-5} {method.Method}{location}");
        }

        return sb.ToString();
    }

    public string ToHtml()
    {
        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE html>");
        sb.AppendLine("<html lang=\"en\"><head><meta charset=\"utf-8\"><title>Fuzzing coverage</title><style>");
        sb.AppendLine("body{font-family:system-ui,sans-serif;margin:2rem;color:#1f2328}table{border-collapse:collapse}td,th{padding:2px 8px;text-align:left}");
        sb.AppendLine("th{border-bottom:1px solid #ccc}.num{text-align:right;font-variant-numeric:tabular-nums}pre{margin:0;font-size:13px;line-height:1.4}");
        sb.AppendLine(".src{border:1px solid #ddd;margin-bottom:2rem;overflow-x:auto}.ln{color:#888;user-select:none;display:inline-block;width:4em;text-align:right;padding-right:1em}");
        sb.AppendLine(".covered{background:#dafbe1}.partial{background:#fff8c5}.notcovered{background:#ffebe9}.bar{display:inline-block;height:8px;background:#ffebe9;width:100px;vertical-align:middle}.bar span{display:block;height:8px;background:#2da44e}");
        sb.AppendLine("</style></head><body>");
        sb.AppendLine(CultureInfo.InvariantCulture, $"<h1>Fuzzing coverage</h1><p>{InputCount} inputs ({CrashCount} crashes), {Encode(FormatRatio(CoveredBlockCount, BlockCount))} blocks covered.</p>");

        sb.AppendLine("<h2>Methods</h2><table><tr><th>Coverage</th><th class=\"num\">Blocks</th><th>Method</th><th>Location</th></tr>");
        foreach (var method in Methods)
        {
            var location = method.Document is null ? "" : Path.GetFileName(method.Document) + ":" + method.FirstLine?.ToString(CultureInfo.InvariantCulture);
            sb.AppendLine(CultureInfo.InvariantCulture, $"<tr><td><span class=\"bar\"><span style=\"width:{Math.Round(method.Ratio * 100, MidpointRounding.ToEven)}px\"></span></span> {method.Ratio:P0}</td><td class=\"num\">{method.CoveredBlockCount}/{method.BlockCount}</td><td>{Encode(method.Method)}</td><td>{Encode(location)}</td></tr>");
        }

        sb.AppendLine("</table>");

        foreach (var (document, lines) in GetLines().OrderBy(d => d.Key, StringComparer.Ordinal))
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"<h2>{Encode(document)}</h2>");
            if (!File.Exists(document))
            {
                sb.AppendLine("<p>Source file not found.</p>");
                continue;
            }

            sb.AppendLine("<div class=\"src\"><pre>");
            var number = 0;
            foreach (var text in File.ReadLines(document))
            {
                number++;
                lines.TryGetValue(number, out var status);
                var css = status switch
                {
                    LineCoverage.Covered => " class=\"covered\"",
                    LineCoverage.Partial => " class=\"partial\"",
                    LineCoverage.NotCovered => " class=\"notcovered\"",
                    _ => "",
                };
                sb.AppendLine(CultureInfo.InvariantCulture, $"<div{css}><span class=\"ln\">{number}</span>{Encode(text)}</div>");
            }

            sb.AppendLine("</pre></div>");
        }

        sb.AppendLine("</body></html>");
        return sb.ToString();
    }

    private static string Encode(string value) => WebUtility.HtmlEncode(value);

    private static string FormatRatio(int covered, int total) => string.Create(CultureInfo.InvariantCulture, $"{covered}/{total} ({(total == 0 ? 0 : (double)covered / total):P1})");
}

public enum LineCoverage
{
    None,
    NotCovered,
    Partial,
    Covered,
}

/// <summary>
/// Runs inputs on the target instrumented with <see cref="InstrumentationOptions.TraceBlocks"/> and reports the
/// blocks they ran, using the <c>.fuzzmap.json</c> files of the instrumentation (methods, IL offsets, source lines).
/// Block ids are mapped to a bitmap, so two blocks may share a bit (rarely, with the default size).
/// </summary>
public static class CoverageReporter
{
    public static CoverageReport Run(CoverageReporterOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var log = options.Log ?? (_ => { });
        var targetPath = options.GetTargetAssemblyPath();
        var files = InputFiles.Enumerate(options.Inputs);

        FuzzTargetLister.Resolve(targetPath, options.TargetName, options.AgentPath);
        var ownWorkDirectory = options.WorkDirectory is null;
        var workDirectory = options.WorkDirectory ?? Directory.CreateTempSubdirectory("mzfz-cov-").FullName;
        try
        {
            var instrumentation = new InstrumentationOptions { InstrumentComparisons = options.Instrumentation.InstrumentComparisons, WriteMap = true, TraceBlocks = true };
            foreach (var include in options.Instrumentation.Include)
                instrumentation.Include.Add(include);

            foreach (var exclude in options.Instrumentation.Exclude)
                instrumentation.Exclude.Add(exclude);

            using var instrumented = TargetInstrumentation.Instrument(targetPath, options.InstrumentationCacheDirectory ?? Path.Combine(workDirectory, "instrumented"), instrumentation, options.Verbose, log, options.AgentPath);
            var maxLength = files.Count == 0 ? 0 : (int)Math.Min(files.Max(f => new FileInfo(f).Length), int.MaxValue / 2);
            using var agent = AgentProcess.Start(options.CreateAgentOptions(instrumented.TargetPath, Path.Combine(workDirectory, "agent"), maxLength, options.BlockTraceSize));
            agent.Memory.BlockTrace.Clear();

            var crashes = 0;
            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (agent.Run(File.ReadAllBytes(file)).IsCrash)
                {
                    crashes++;
                }
            }

            var report = new CoverageReport
            {
                InputCount = files.Count,
                CrashCount = crashes,
                Blocks = GetBlocks(instrumented.Directory, agent.Memory.BlockTrace),
            };

            if (options.OutputDirectory is not null)
            {
                Directory.CreateDirectory(options.OutputDirectory);
                File.WriteAllText(Path.Combine(options.OutputDirectory, "coverage.txt"), report.ToText());
                File.WriteAllText(Path.Combine(options.OutputDirectory, "coverage.html"), report.ToHtml());
                log("INFO: Report: " + Path.GetFullPath(Path.Combine(options.OutputDirectory, "coverage.html")));
            }

            return report;
        }
        finally
        {
            if (ownWorkDirectory)
            {
                CorpusMinimizer.TryDeleteDirectory(workDirectory);
            }
        }
    }

    internal static List<BlockCoverage> GetBlocks(string instrumentedDirectory, ReadOnlySpan<byte> bitmap)
    {
        var bitMask = (uint)((bitmap.Length * 8L) - 1);
        var result = new List<BlockCoverage>();
        foreach (var mapPath in Directory.EnumerateFiles(instrumentedDirectory, "*" + InstrumentationMap.FileExtension, SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            var map = InstrumentationMap.Load(mapPath);
            foreach (var block in map.Blocks)
            {
                var bit = (uint)block.Id & bitMask;
                var covered = bitmap.Length > 0 && (bitmap[(int)(bit >> 3)] & (1 << (int)(bit & 7))) != 0;
                result.Add(new BlockCoverage(map.AssemblyName, block.Method, block.Id, block.ILOffset, block.Document, block.Line, covered));
            }
        }

        return result;
    }
}
