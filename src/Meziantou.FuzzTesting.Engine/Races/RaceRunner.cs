using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using Meziantou.FuzzTesting.Core;
using Meziantou.FuzzTesting.Engine.Fuzzing;

namespace Meziantou.FuzzTesting.Engine.Races;

/// <summary>What to run with the race detector.</summary>
public sealed class RaceRunnerOptions
{
    public RaceDetectorOptions Detector { get; init; } = new();

    public RaceSuppressions? Suppressions { get; init; }

    /// <summary>Receives the findings and the information messages.</summary>
    public Action<string>? Log { get; init; }

    /// <summary>The assembly containing the fuzz target. It must not be instrumented: the coverage hooks are not synchronized.</summary>
    public string? TargetAssemblyPath { get; init; }

    public string? TargetName { get; init; }

    public string? AgentPath { get; init; }

    public TimeSpan? Timeout { get; init; }

    public int? MemoryLimitMB { get; init; }

    public int? MallocLimitMB { get; init; }

    public int? StackSizeKB { get; init; }

    /// <summary>Also runs the seeds that the code of the target gives.</summary>
    public bool UseTargetSeeds { get; init; }

    /// <summary>How many times each input runs.</summary>
    public int RepeatCount { get; init; } = 1;

    /// <summary>Where the races and the crashes are saved, or <see langword="null"/> not to save them.</summary>
    public string? CrashDirectory { get; init; }
}

/// <summary>Runs the inputs of a fuzz target, or a command, with the race detector.</summary>
public static class RaceRunner
{
    /// <summary>How many times an input runs before it is said not to show its race.</summary>
    public const int ReproductionAttempts = 20;

    /// <summary>How long a command can continue after some of its threads blocked each other.</summary>
    internal static readonly TimeSpan DeadlockGracePeriod = TimeSpan.FromSeconds(30);

    /// <summary>Runs the inputs one after the other.</summary>
    /// <exception cref="FuzzerException">The detector doesn't work.</exception>
    public static RaceResult RunInputs(RaceRunnerOptions options, IReadOnlyList<RaceInput> inputs, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.RepeatCount, 1);

        using var session = new RaceDetectorSession(options.Detector);
        return RunInputs(session, options, inputs, cancellationToken);
    }

    private static RaceResult RunInputs(RaceDetectorSession session, RaceRunnerOptions options, IReadOnlyList<RaceInput> inputs, CancellationToken cancellationToken)
    {
        var log = options.Log ?? (_ => { });
        var collector = new RaceCollector(session, options.Suppressions, log);
        var crashes = options.CrashDirectory is null ? null : new CrashStore(options.CrashDirectory);
        var crashCount = 0;
        var saved = new HashSet<RaceFinding>();
        using (var agent = StartAgent(session, options, inputs))
        {
            collector.Read(getInput: null);
            session.ThrowIfNotActive();
            log("INFO: Target: " + agent.TargetInfo.FullName);
            if (options.UseTargetSeeds)
            {
                // The smallest first, as the first one that shows a race is saved
                inputs = [.. inputs
                    .Concat(agent.TargetInfo.Seeds.Select((data, index) => new RaceInput("seed " + agent.TargetInfo.SeedNames[index], data)))
                    .DistinctBy(input => Convert.ToHexString(SHA256.HashData(input.Data)), StringComparer.Ordinal)
                    .OrderBy(input => input.Data.Length)];
                if (inputs.Count == 0)
                {
                    inputs = [new RaceInput("empty input", [])];
                }
            }

            log(string.Create(CultureInfo.InvariantCulture, $"INFO: Running {inputs.Count} input(s) with the race detector{(options.RepeatCount > 1 ? $", {options.RepeatCount} times each" : "")}"));
            for (var i = 0L; i < (long)inputs.Count * options.RepeatCount; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                // The repetitions of an input follow each other
                var input = GetInput(i);
                agent.InputNumber = i;
                var result = agent.Run(input.Data);
                if (result.IsCrash)
                {
                    crashCount++;
                    WriteCrash(input, result.Crash!, crashes?.Add(input.Data, result.Crash!), log);
                }

                Collect();
            }
        }

        // The agent writes the last counts when it exits
        Collect();
        session.ThrowIfNotActive();
        session.ThrowIfNothingChecked();
        foreach (var finding in saved)
        {
            RaceReportFile.Save(options.CrashDirectory!, finding, overwrite: true);
        }

        collector.WriteSummary();
        return new RaceResult { Findings = [.. collector.Findings], SuppressedCount = collector.SuppressedCount, CrashCount = crashCount };

        RaceInput GetInput(long number) => inputs[(int)(number / options.RepeatCount)];

        void Collect()
        {
            foreach (var finding in collector.Read(GetInput))
            {
                if (options.CrashDirectory is null || finding.Report.Kind == RaceReportKind.Publication || finding.Inputs.Count == 0)
                    continue;

                // Saved at once: the next input can take a long time, or the user can stop the command
                var exists = File.Exists(Path.Combine(options.CrashDirectory, finding.Report.Name));
                RaceReportFile.Save(options.CrashDirectory, finding, overwrite: saved.Contains(finding));
                if (!exists)
                {
                    saved.Add(finding);
                    log("NEW: " + finding.InputPath);
                }
            }
        }
    }

    private static AgentProcess StartAgent(RaceDetectorSession session, RaceRunnerOptions options, IReadOnlyList<RaceInput> inputs)
    {
        try
        {
            return AgentProcess.Start(new AgentProcessOptions
            {
                TargetAssemblyPath = options.TargetAssemblyPath ?? throw new ArgumentException("The assembly of the target is required", nameof(options)),
                TargetName = options.TargetName,
                AgentPath = options.AgentPath,
                Timeout = options.Timeout,
                MemoryLimitMB = options.MemoryLimitMB,
                MallocLimitMB = options.MallocLimitMB,
                StackSizeKB = options.StackSizeKB,
                MaxInputLength = Math.Max(1024 * 1024, inputs.Max(input => (int?)input.Data.Length) ?? 0),
                RaceDetector = session,
                Log = options.Log,
            });
        }
        catch (Exception ex) when (ex is FuzzTargetException or InvalidOperationException)
        {
            // What the detector says is more precise
            session.Read();
            if (session.Processes.SelectMany(process => process.Errors).FirstOrDefault() is { } error)
                throw new FuzzerException("The race detector failed: " + error, ex);

            throw;
        }
    }

    private static void WriteCrash(RaceInput input, CrashInfo crash, CrashRecord? record, Action<string> log)
    {
        log(string.Create(CultureInfo.InvariantCulture, $"CRASH: {input.Name} ({input.Data.Length} bytes)"));
        log($"=={crash.Kind.ToFileName()}== {crash.ExceptionType} {crash.Message}".TrimEnd());
        var details = string.IsNullOrEmpty(crash.StackTrace) ? crash.Output : crash.StackTrace;
        if (!string.IsNullOrEmpty(details))
        {
            log(details);
        }

        if (record is not null)
        {
            log("Saved: " + record.InputPath);
        }
    }

    /// <summary>
    /// Runs the input of a race again, with the seed of its report, until the same race is seen. Each attempt is a new process, as
    /// the delays depend on what the process did before.
    /// </summary>
    /// <returns>The number of attempts, or <see langword="null"/> when the race was not seen.</returns>
    public static int? Reproduce(RaceRunnerOptions options, string inputPath, int maxAttempts = ReproductionAttempts, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(inputPath);
        var log = options.Log ?? (_ => { });
        var (seed, previousInput) = RaceReportFile.Read(inputPath);
        var inputs = new List<RaceInput> { new(inputPath, File.ReadAllBytes(inputPath)) };
        if (previousInput is not null)
        {
            inputs.Insert(0, new RaceInput("previous input of the report", previousInput));
        }

        var detector = new RaceDetectorOptions
        {
            LibraryPath = options.Detector.LibraryPath,
            MemoryLimitMB = options.Detector.MemoryLimitMB,
            Delay = options.Detector.Delay || seed is not null,
            Seed = options.Detector.Seed ?? seed,
            Deadlocks = options.Detector.Deadlocks,
        };
        CopyTo(options.Detector.Include, detector.Include);
        CopyTo(options.Detector.Exclude, detector.Exclude);
        var name = Path.GetFileName(inputPath);
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            // Only the last messages are useful
            var messages = new List<string>();
            var attemptOptions = new RaceRunnerOptions
            {
                Detector = detector,
                Log = messages.Add,
                TargetAssemblyPath = options.TargetAssemblyPath,
                TargetName = options.TargetName,
                AgentPath = options.AgentPath,
                Timeout = options.Timeout,
                MemoryLimitMB = options.MemoryLimitMB,
                MallocLimitMB = options.MallocLimitMB,
                StackSizeKB = options.StackSizeKB,
            };
            var result = RunInputs(attemptOptions, inputs, cancellationToken);
            var isFound = result.Findings.Any(finding => string.Equals(finding.Report.Name, name, StringComparison.OrdinalIgnoreCase));
            if (isFound || attempt == maxAttempts)
            {
                messages.ForEach(log);
            }

            if (isFound)
                return attempt;
        }

        return null;

        static void CopyTo(IList<string> source, IList<string> destination)
        {
            foreach (var value in source)
            {
                destination.Add(value);
            }
        }
    }

    /// <summary>
    /// Runs a command, such as <c>dotnet test</c>. The processes that it starts are checked too. A server only ends when it is
    /// canceled: the result is then what was found until this moment.
    /// </summary>
    /// <exception cref="FuzzerException">The command can't start, or the detector doesn't work.</exception>
    /// <exception cref="OperationCanceledException">The command was canceled before anything was checked.</exception>
    public static async Task<RaceResult> RunCommandAsync(RaceRunnerOptions options, IReadOnlyList<string> command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(command);
        ArgumentOutOfRangeException.ThrowIfZero(command.Count);

        using var session = new RaceDetectorSession(options.Detector);
        var start = new ProcessStartInfo(command[0], command.Skip(1)) { UseShellExecute = false };
        session.AddVariables(start.Environment);

        // The processes of the SDK that stay after the command would keep the detector, and its log
        start.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        start.Environment["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0";
        start.Environment["UseSharedCompilation"] = "false";
        var log = options.Log ?? (_ => { });
        var collector = new RaceCollector(session, options.Suppressions, log);
        int? exitCode = null;
        try
        {
            using var process = Process.Start(start) ?? throw new FuzzerException($"Can't start '{command[0]}'.");
            try
            {
                await WaitForExitAsync(process, collector, log, cancellationToken).ConfigureAwait(false);
                exitCode = process.ExitCode;
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Win32Exception ex)
        {
            throw new FuzzerException($"Can't start '{command[0]}': {ex.Message}", ex);
        }

        collector.Read(getInput: null);
        if (exitCode is null && !session.Processes.Any(process => process.CheckedModules.Count > 0))
        {
            // It is too early to say that the detector doesn't work
            cancellationToken.ThrowIfCancellationRequested();
        }

        session.ThrowIfNotActive();
        session.ThrowIfNothingChecked();
        if (exitCode is null)
        {
            log("INFO: The command was stopped: only what ran until then was checked");
        }

        collector.WriteSummary();
        return new RaceResult { Findings = [.. collector.Findings], SuppressedCount = collector.SuppressedCount, CommandExitCode = exitCode };
    }

    /// <summary>Waits for the end of the command. Threads that block each other can prevent it from ending.</summary>
    private static async Task WaitForExitAsync(Process process, RaceCollector collector, Action<string> log, CancellationToken cancellationToken)
    {
        var exit = process.WaitForExitAsync(cancellationToken);
        long? blocked = null;
        while (await Task.WhenAny(exit, Task.Delay(TimeSpan.FromSeconds(1), cancellationToken)).ConfigureAwait(false) != exit && !cancellationToken.IsCancellationRequested)
        {
            collector.Read(getInput: null);
            if (blocked is null && collector.Findings.Any(finding => finding.Report.Kind == RaceReportKind.Deadlock))
            {
                blocked = Stopwatch.GetTimestamp();
            }
            else if (blocked is { } start && Stopwatch.GetElapsedTime(start) > DeadlockGracePeriod)
            {
                log(string.Create(CultureInfo.InvariantCulture, $"WARNING: the command was stopped: it was still running {DeadlockGracePeriod.TotalSeconds} seconds after some of its threads blocked each other"));
                process.Kill(entireProcessTree: true);
                blocked = null;
                break;
            }
        }

        await exit.ConfigureAwait(false);
    }
}
