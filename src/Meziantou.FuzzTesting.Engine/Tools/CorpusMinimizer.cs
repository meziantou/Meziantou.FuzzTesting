using System.Diagnostics;
using System.Globalization;
using Meziantou.FuzzTesting.Engine.Fuzzing;
using Meziantou.FuzzTesting.Instrumentation;

namespace Meziantou.FuzzTesting.Engine.Tools;

public sealed class CorpusMinimizerOptions : TargetToolOptions
{
    /// <summary>Input files or directories.</summary>
    public required IReadOnlyList<string> Inputs { get; init; }

    /// <summary>The directory where the selected inputs are written.</summary>
    public required string OutputDirectory { get; init; }

    /// <summary>Directory for the agent (and the instrumented assemblies without <see cref="TargetToolOptions.InstrumentationCacheDirectory"/>). Defaults to a temporary directory.</summary>
    public string? WorkDirectory { get; init; }

    public InstrumentationOptions Instrumentation { get; init; } = new() { InstrumentComparisons = false };

    /// <summary>Number of agents that run the inputs in parallel. The selected inputs don't depend on it when the coverage only depends on the input.</summary>
    public int Jobs { get; init; } = 1;
}

public sealed class CorpusMinimizerResult
{
    public required int InputCount { get; init; }

    public required IReadOnlyList<string> SelectedFiles { get; init; }

    public required int FeatureCount { get; init; }

    public required int CrashCount { get; init; }

    public required long InputSize { get; init; }

    public required long SelectedSize { get; init; }
}

/// <summary>
/// Selects a minimal set of inputs with the same coverage (features) as all the inputs, like libFuzzer's
/// <c>-merge=1</c>: the inputs are run, then taken from the smallest to the largest when they add a feature.
/// Inputs that crash are not selected.
/// </summary>
public static class CorpusMinimizer
{
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromSeconds(10);

    public static CorpusMinimizerResult Run(CorpusMinimizerOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.Jobs, 1);
        var log = CreateSynchronizedLog(options.Log);
        var targetPath = options.GetTargetAssemblyPath();
        var files = InputFiles.Enumerate(options.Inputs);
        var outputDirectory = Path.GetFullPath(options.OutputDirectory);
        Directory.CreateDirectory(outputDirectory);

        FuzzTargetLister.Resolve(targetPath, options.TargetName, options.AgentPath);
        var ownWorkDirectory = options.WorkDirectory is null;
        var workDirectory = options.WorkDirectory ?? Directory.CreateTempSubdirectory("mzfz-cmin-").FullName;
        try
        {
            using var instrumented = TargetInstrumentation.Instrument(targetPath, options.InstrumentationCacheDirectory ?? Path.Combine(workDirectory, "instrumented"), options.Instrumentation, options.Verbose, log, options.AgentPath);
            var maxLength = files.Count == 0 ? 0 : (int)Math.Min(files.Max(f => new FileInfo(f).Length), int.MaxValue / 2);

            // Run each distinct input once
            var inputs = new List<(string File, byte[] Data)>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            long inputSize = 0;
            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var data = File.ReadAllBytes(file);
                inputSize += data.Length;
                if (seen.Add(CorpusEntry.ComputeId(data)))
                {
                    inputs.Add((file, data));
                }
            }

            var jobs = Math.Clamp(inputs.Count, 1, options.Jobs);
            var agents = new AgentProcess[jobs];
            List<(string File, byte[] Data, List<int> Features)> runs;
            CoverageFeedback feedback;
            try
            {
                // The first agent is started alone, so an invalid target is reported once
                agents[0] = StartAgent(0);
                feedback = new CoverageFeedback(agents[0].Memory.Coverage.Length, agents[0].Memory.EdgeMapSize);
                runs = RunInputs(inputs, agents, StartAgent, log, cancellationToken);
            }
            finally
            {
                foreach (var agent in agents)
                {
                    agent?.Dispose();
                }
            }

            var crashes = inputs.Count - runs.Count;

            // Smallest inputs first; among equal sizes, the ones with the most features
            var selected = new List<string>();
            long selectedSize = 0;
            foreach (var run in runs.OrderBy(r => r.Data.Length).ThenByDescending(r => r.Features.Count).ThenBy(r => r.File, StringComparer.Ordinal))
            {
                if (!feedback.HasNewFeatures(run.Features))
                    continue;

                feedback.Add(run.Features);
                var path = Path.Combine(outputDirectory, CorpusEntry.ComputeId(run.Data));
                if (!File.Exists(path))
                {
                    File.WriteAllBytes(path, run.Data);
                }

                selected.Add(path);
                selectedSize += run.Data.Length;
            }

            log(string.Create(CultureInfo.InvariantCulture, $"INFO: Selected {selected.Count}/{files.Count} inputs ({selectedSize}/{inputSize} bytes), {feedback.FeatureCount} features, {crashes} crash(es)"));
            return new CorpusMinimizerResult
            {
                InputCount = files.Count,
                SelectedFiles = selected,
                FeatureCount = feedback.FeatureCount,
                CrashCount = crashes,
                InputSize = inputSize,
                SelectedSize = selectedSize,
            };

            AgentProcess StartAgent(int index)
            {
                var agentOptions = options.CreateAgentOptions(instrumented.TargetPath, Path.Combine(workDirectory, "agent" + (index == 0 ? "" : index.ToString(CultureInfo.InvariantCulture))), maxLength, agentCount: jobs, log: log);

                // Each agent runs each input at most once: the instrumented code of the dynamic PGO costs more than it saves
                if (Environment.GetEnvironmentVariable("DOTNET_TieredPGO") is null)
                {
                    agentOptions.EnvironmentVariables["DOTNET_TieredPGO"] = "0";
                }

                return AgentProcess.Start(agentOptions);
            }
        }
        finally
        {
            if (ownWorkDirectory)
            {
                TryDeleteDirectory(workDirectory);
            }
        }
    }

    /// <summary>
    /// Runs the inputs, one agent per thread, and returns the ones that don't crash with their features, in the order of
    /// <paramref name="inputs"/>.
    /// </summary>
    private static List<(string File, byte[] Data, List<int> Features)> RunInputs(List<(string File, byte[] Data)> inputs, AgentProcess?[] agents, Func<int, AgentProcess> startAgent, Action<string> log, CancellationToken cancellationToken)
    {
        // The features of each input, or null when it crashes
        var features = new List<int>?[inputs.Count];
        var nextIndex = -1;
        var executed = 0;
        var lastProgress = Stopwatch.GetTimestamp();
        var failed = false;

        var tasks = new Task[agents.Length];
        for (var i = 0; i < tasks.Length; i++)
        {
            var worker = i;
            tasks[i] = Task.Factory.StartNew(() =>
            {
                try
                {
                    RunWorker(worker);
                }
                catch
                {
                    // Don't run the remaining inputs on the other agents
                    Volatile.Write(ref failed, true);
                    throw;
                }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        Task.WhenAll(tasks).GetAwaiter().GetResult();
        cancellationToken.ThrowIfCancellationRequested();

        var runs = new List<(string File, byte[] Data, List<int> Features)>(inputs.Count);
        for (var i = 0; i < inputs.Count; i++)
        {
            if (features[i] is { } inputFeatures)
            {
                runs.Add((inputs[i].File, inputs[i].Data, inputFeatures));
            }
        }

        return runs;

        void RunWorker(int worker)
        {
            CoverageFeedback? feedback = null;
            while (!Volatile.Read(ref failed) && !cancellationToken.IsCancellationRequested)
            {
                var index = Interlocked.Increment(ref nextIndex);
                if (index >= inputs.Count)
                    return;

                var agent = agents[worker] ??= startAgent(worker);
                feedback ??= new CoverageFeedback(agent.Memory.Coverage.Length, agent.Memory.EdgeMapSize);
                var (file, data) = inputs[index];
                var result = agent.Run(data);
                if (result.IsCrash)
                {
                    log($"INFO: Skipping {file}: {result.Crash}");
                }
                else
                {
                    features[index] = [.. agent.TakeCoverageFeatures(feedback)];
                }

                var count = Interlocked.Increment(ref executed);
                var last = Volatile.Read(ref lastProgress);
                if (Stopwatch.GetElapsedTime(last) >= ProgressInterval && Interlocked.CompareExchange(ref lastProgress, Stopwatch.GetTimestamp(), last) == last)
                {
                    log(string.Create(CultureInfo.InvariantCulture, $"INFO: Executed {count}/{inputs.Count} inputs"));
                }
            }
        }
    }

    // The agents log from several threads
    private static Action<string> CreateSynchronizedLog(Action<string>? log)
    {
        if (log is null)
            return _ => { };

        var logLock = new Lock();
        return line =>
        {
            lock (logLock)
            {
                log(line);
            }
        };
    }

    internal static void TryDeleteDirectory(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
