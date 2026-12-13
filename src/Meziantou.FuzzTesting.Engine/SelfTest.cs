using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace Meziantou.FuzzTesting.Engine;

/// <summary>A crash the self-test checks: the target crashes on every input.</summary>
public sealed record SelfTestCase(string Name, string Target, CrashKind ExpectedKind, int Executions);

public sealed class SelfTestCaseResult
{
    public required SelfTestCase Case { get; init; }

    public CrashKind? ActualKind { get; set; }

    /// <summary>The crash was detected.</summary>
    public bool Caught { get; set; }

    /// <summary>The crash has the expected kind.</summary>
    public bool Classified { get; set; }

    /// <summary>Several crashing executions gave a single unique crash.</summary>
    public bool Deduplicated { get; set; }

    /// <summary>The crashing input and its report were written.</summary>
    public bool Saved { get; set; }

    /// <summary>Running the saved input again gives the same crash (kind and hash).</summary>
    public bool Reproduced { get; set; }

    /// <summary>The fuzzer kept running after the crashes, until the execution budget.</summary>
    public bool Continued { get; set; }

    public TimeSpan Duration { get; set; }

    public string? Error { get; set; }

    public bool Passed => Error is null && Caught && Classified && Deduplicated && Saved && Reproduced && Continued;
}

/// <summary>Checks that crashes (stack overflow, out of memory, hang...) are handled on the current machine.</summary>
public static class SelfTest
{
    public const string AssemblyFileName = "Meziantou.FuzzTesting.SelfTest.dll";

    public static IReadOnlyList<SelfTestCase> Cases { get; } =
    [
        new("exception", "Exception", CrashKind.Exception, 20),
        new("stack-overflow", "StackOverflow", CrashKind.StackOverflow, 3),
        new("managed-oom", "ManagedOutOfMemory", CrashKind.OutOfMemory, 3),
        new("unmanaged-oom", "UnmanagedOutOfMemory", CrashKind.OutOfMemory, 3),
        new("large-alloc", "LargeAllocation", CrashKind.LargeAllocation, 5),
        new("hang", "Hang", CrashKind.Timeout, 3),
        new("failfast", "FailFast", CrashKind.FailFast, 3),
        new("access-violation", "AccessViolation", CrashKind.AccessViolation, 3),
    ];

    /// <summary>The assembly containing the self-test targets, shipped with the agent.</summary>
    public static string GetTargetAssemblyPath(string? agentPath = null)
    {
        var directory = Path.GetDirectoryName(agentPath ?? AgentLocator.GetDefaultAgentPath())!;
        var path = Path.Combine(directory, AssemblyFileName);
        if (!File.Exists(path))
            throw new FileNotFoundException("The self-test targets were not found next to the agent", path);

        return path;
    }

    public static string GetEnvironmentDescription()
    {
        return string.Create(CultureInfo.InvariantCulture, $"{RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture}), {RuntimeInformation.FrameworkDescription}");
    }

    /// <summary>Runs the cases, sequentially.</summary>
    public static IReadOnlyList<SelfTestCaseResult> Run(IEnumerable<SelfTestCase>? cases = null, string? agentPath = null, Action<string>? log = null, CancellationToken cancellationToken = default)
    {
        var workDirectory = Directory.CreateTempSubdirectory("mzfz-selftest-").FullName;
        try
        {
            var results = new List<SelfTestCaseResult>();
            foreach (var testCase in cases ?? Cases)
            {
                cancellationToken.ThrowIfCancellationRequested();
                results.Add(RunCase(testCase, Path.Combine(workDirectory, testCase.Name), agentPath, log, cancellationToken));
            }

            return results;
        }
        finally
        {
            try
            {
                Directory.Delete(workDirectory, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    public static SelfTestCaseResult RunCase(SelfTestCase testCase, string workDirectory, string? agentPath = null, Action<string>? log = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(testCase);
        var result = new SelfTestCaseResult { Case = testCase };
        var stopwatch = Stopwatch.StartNew();
        try
        {
            var assemblyPath = GetTargetAssemblyPath(agentPath);
            var targetName = "SelfTestTargets." + testCase.Target;
            var fuzzerResult = Fuzzer.Run(new FuzzerOptions
            {
                TargetAssemblyPath = assemblyPath,
                TargetName = targetName,
                OutputDirectory = workDirectory,
                Instrument = false,
                MaxExecutions = testCase.Executions,
                Seed = 1,
                StopOnFirstCrash = false,
                AgentPath = agentPath,
                Log = log is null ? null : line => log($"[{testCase.Name}] {line}"),
            }, cancellationToken);

            var crash = fuzzerResult.Crashes.Count > 0 ? fuzzerResult.Crashes[0] : null;
            result.Caught = crash is not null;
            result.ActualKind = crash?.Crash.Kind;
            result.Classified = crash?.Crash.Kind == testCase.ExpectedKind;
            result.Deduplicated = fuzzerResult.Crashes.Count == 1 && fuzzerResult.Stats.TotalCrashes >= 2;
            result.Saved = crash is not null && File.Exists(crash.InputPath) && File.Exists(crash.ReportPath);
            result.Continued = fuzzerResult.StopReason == FuzzerStopReason.MaxExecutions && fuzzerResult.Stats.Executions >= testCase.Executions;

            if (crash is not null)
            {
                using var agent = AgentProcess.Start(new AgentProcessOptions
                {
                    TargetAssemblyPath = assemblyPath,
                    TargetName = targetName,
                    AgentPath = agentPath,
                    WorkDirectory = Path.Combine(workDirectory, ".repro"),
                });

                var repro = agent.Run(File.ReadAllBytes(crash.InputPath));
                result.Reproduced = repro.IsCrash && repro.Crash!.Kind == crash.Crash.Kind && repro.Crash.Hash == crash.Crash.Hash;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            result.Error = ex.Message;
        }

        result.Duration = stopwatch.Elapsed;
        return result;
    }

    /// <summary>Formats the results as a text table.</summary>
    public static string FormatTable(IEnumerable<SelfTestCaseResult> results)
    {
        string[] headers = ["Case", "Expected", "Actual", "Caught", "Kind", "Dedup", "Saved", "Repro", "Continues", "Time", "Result"];
        var rows = results.Select(r => new[]
        {
            r.Case.Name,
            r.Case.ExpectedKind.ToFileName(),
            r.ActualKind?.ToFileName() ?? "-",
            YesNo(r.Caught),
            YesNo(r.Classified),
            YesNo(r.Deduplicated),
            YesNo(r.Saved),
            YesNo(r.Reproduced),
            YesNo(r.Continued),
            r.Duration.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture) + "s",
            r.Passed ? "PASS" : "FAIL",
        }).ToList();

        var widths = headers.Select((h, i) => Math.Max(h.Length, rows.Count == 0 ? 0 : rows.Max(r => r[i].Length))).ToArray();
        var sb = new StringBuilder();
        AppendRow(headers);
        sb.AppendLine(string.Join("  ", widths.Select(w => new string('-', w))));
        foreach (var row in rows)
        {
            AppendRow(row);
        }

        foreach (var result in results.Where(r => r.Error is not null))
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"{result.Case.Name}: {result.Error}");
        }

        return sb.ToString();

        void AppendRow(string[] values)
        {
            sb.AppendLine(string.Join("  ", values.Select((v, i) => v.PadRight(widths[i]))).TrimEnd());
        }

        static string YesNo(bool value) => value ? "yes" : "no";
    }
}
