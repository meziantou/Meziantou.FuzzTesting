using System.Globalization;
using System.Text;

namespace Meziantou.FuzzTesting.Engine.Fuzzing;

public sealed record CrashRecord(CrashInfo Crash, byte[] Input, string InputPath, string ReportPath)
{
    public string Name => Path.GetFileName(InputPath);

    /// <summary>The crash was already saved by a previous run: its files were kept, they contain the input of that run.</summary>
    public bool IsFromPreviousRun { get; init; }
}

/// <summary>Saves crashing inputs as <c>&lt;kind&gt;-&lt;hash&gt;</c> with a <c>.txt</c> report, one per unique crash.</summary>
public sealed class CrashStore
{
    private readonly HashSet<string> _previous = new(StringComparer.Ordinal);
    private readonly HashSet<string> _known = new(StringComparer.Ordinal);
    private readonly List<CrashRecord> _crashes = [];

    public CrashStore(string directory)
    {
        Directory = directory;
        System.IO.Directory.CreateDirectory(directory);
        foreach (var file in System.IO.Directory.EnumerateFiles(directory))
        {
            if (!file.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
            {
                _previous.Add(Path.GetFileName(file));
            }
        }
    }

    public string Directory { get; }

    /// <summary>The unique crashes found in this session, including the ones already saved by a previous run.</summary>
    public IReadOnlyList<CrashRecord> Crashes => _crashes;

    /// <summary>Number of crashing executions, including duplicates.</summary>
    public long TotalCount { get; private set; }

    public static string GetName(CrashInfo crash) => crash.Kind.ToFileName() + "-" + crash.Hash;

    /// <summary>
    /// Saves the crash if it is new in this session. Returns <see langword="null"/> for a duplicate. A crash saved by a
    /// previous run is returned (once) with <see cref="CrashRecord.IsFromPreviousRun"/>, and its files are not overwritten.
    /// </summary>
    public CrashRecord? Add(ReadOnlySpan<byte> input, CrashInfo crash)
    {
        TotalCount++;
        var name = GetName(crash);
        if (!_known.Add(name))
            return null;

        var inputPath = Path.Combine(Directory, name);
        var reportPath = inputPath + ".txt";
        if (_previous.Contains(name))
        {
            var previous = new CrashRecord(crash, input.ToArray(), inputPath, reportPath) { IsFromPreviousRun = true };
            _crashes.Add(previous);
            return previous;
        }

        try
        {
            File.WriteAllBytes(inputPath, input);
            File.WriteAllText(reportPath, FormatReport(crash, input));
        }
        catch (IOException) when (File.Exists(inputPath))
        {
            // Written at the same time by another worker
        }
        var record = new CrashRecord(crash, input.ToArray(), inputPath, reportPath);
        _crashes.Add(record);
        return record;
    }

    public static string FormatReport(CrashInfo crash, ReadOnlySpan<byte> input)
    {
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"Kind: {crash.Kind.ToFileName()}").AppendLine();
        sb.Append(CultureInfo.InvariantCulture, $"Hash: {crash.Hash}").AppendLine();
        if (crash.ExceptionType is not null)
            sb.Append(CultureInfo.InvariantCulture, $"Exception: {crash.ExceptionType}").AppendLine();

        if (crash.Message is not null)
            sb.Append(CultureInfo.InvariantCulture, $"Message: {crash.Message}").AppendLine();

        if (crash.ExitCode is not null)
            sb.Append(CultureInfo.InvariantCulture, $"Exit code: {crash.ExitCode} (0x{crash.ExitCode:X8})").AppendLine();

        sb.Append(CultureInfo.InvariantCulture, $"Input length: {input.Length}").AppendLine();
        sb.Append("Input (hex): ").AppendLine(Convert.ToHexString(input[..Math.Min(input.Length, 1024)]) + (input.Length > 1024 ? "..." : ""));
        sb.Append("Input (base64): ").AppendLine(Convert.ToBase64String(input));
        if (crash.Frames.Count > 0)
        {
            sb.AppendLine().AppendLine("Frames:");
            foreach (var frame in crash.Frames)
            {
                sb.Append("  ").AppendLine(frame);
            }
        }

        if (!string.IsNullOrEmpty(crash.StackTrace))
        {
            sb.AppendLine().AppendLine("Stack trace:").AppendLine(crash.StackTrace);
        }

        if (!string.IsNullOrEmpty(crash.Output) && crash.Output != crash.StackTrace)
        {
            var output = crash.Output.Length > 16384 ? crash.Output[..16384] + Environment.NewLine + "..." : crash.Output;
            sb.AppendLine().AppendLine("Output:").AppendLine(output);
        }

        return sb.ToString();
    }
}
