using System.Globalization;
using System.Text.Json;
using Meziantou.FuzzTesting.Engine.Fuzzing;

namespace Meziantou.FuzzTesting.Engine;

/// <summary>
/// Runs <see cref="FuzzerOptions.Jobs"/> fuzzers in parallel, each with its own agent, sharing the corpus and crash
/// directories. Each worker periodically loads the inputs the others added to the corpus directory.
/// </summary>
internal static class ParallelFuzzer
{
    public static FuzzerResult Run(FuzzerOptions options, CancellationToken cancellationToken)
    {
        var jobs = options.Jobs;
        var seed = options.Seed ?? Random.Shared.Next();
        long? maxExecutions = options.MaxExecutions is { } max ? (max + jobs - 1) / jobs : null;
        var log = options.Log;
        var logLock = new Lock();

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var fuzzers = new List<Fuzzer>(jobs);
        try
        {
            // Created one after the other: the first one instruments the target, the next ones use the cache
            for (var i = 0; i < jobs; i++)
            {
                var prefix = "[" + i.ToString(CultureInfo.InvariantCulture) + "] ";
                Action<string>? workerLog = log is null ? null : line =>
                {
                    lock (logLock)
                    {
                        log(prefix + line);
                    }
                };

                fuzzers.Add(Fuzzer.Create(options.CreateWorkerOptions(i, unchecked(seed + i), maxExecutions, workerLog)));
            }

            var results = new FuzzerResult[jobs];
            var tasks = new Task[jobs];
            for (var i = 0; i < jobs; i++)
            {
                var index = i;
                tasks[i] = Task.Factory.StartNew(() =>
                {
                    try
                    {
                        results[index] = fuzzers[index].Run(cancellation.Token);
                        if (results[index].StopReason == FuzzerStopReason.Crash)
                        {
                            cancellation.Cancel();
                        }
                    }
                    catch
                    {
                        cancellation.Cancel();
                        throw;
                    }
                }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            }

            Task.WaitAll(tasks, CancellationToken.None);
            var result = Merge(results, seed, cancellationToken.IsCancellationRequested);
            WriteStats(result);
            Fuzzer.SaveState(FuzzerState.Merge([.. fuzzers.Select(f => f.GetState())]), Path.Combine(result.OutputDirectory, FuzzerState.FileName), log ?? (_ => { }));
            log?.Invoke(string.Create(CultureInfo.InvariantCulture, $"INFO: {jobs} workers: {result.Stats.Executions} executions, {result.Stats.CorpusCount} corpus inputs, {result.Crashes.Count} unique crash(es){(result.Stats.KnownCrashes > 0 ? $" ({result.Stats.KnownCrashes} known, from Regressions/)" : "")}"));
            return result;
        }
        finally
        {
            foreach (var fuzzer in fuzzers)
            {
                fuzzer.Dispose();
            }
        }
    }

    private static FuzzerResult Merge(FuzzerResult[] results, int seed, bool canceled)
    {
        var first = results[0];
        var stopReason = results.Any(r => r.StopReason == FuzzerStopReason.Crash) ? FuzzerStopReason.Crash
            : canceled ? FuzzerStopReason.Canceled
            : results.Select(r => r.StopReason).FirstOrDefault(r => r != FuzzerStopReason.Canceled, first.StopReason);

        // A crash found by several workers is reported once, as known when a worker ran the seed of Regressions/
        var crashes = results.SelectMany(r => r.Crashes)
            .GroupBy(c => CrashStore.GetName(c.Crash), StringComparer.Ordinal)
            .Select(g => g.FirstOrDefault(c => c.IsKnown) ?? g.First())
            .ToList();
        var corpusFiles = Directory.Exists(first.CorpusDirectory) ? Directory.GetFiles(first.CorpusDirectory).Where(f => !Path.GetFileName(f).StartsWith('.')).Select(f => new FileInfo(f)).ToList() : [];
        var stats = results.Select(r => r.Stats).ToList();
        var merged = new FuzzerStats
        {
            Target = first.Stats.Target,
            Seed = seed,
            StartTime = stats.Min(s => s.StartTime),
            ElapsedSeconds = stats.Max(s => s.ElapsedSeconds),
            Executions = stats.Sum(s => s.Executions),
            ExecutionsPerSecond = stats.Sum(s => s.ExecutionsPerSecond),
            CorpusCount = corpusFiles.Count,
            CorpusSize = corpusFiles.Sum(f => f.Length),
            Edges = stats.Max(s => s.Edges),
            Features = stats.Max(s => s.Features),
            ExtraFeatures = stats.Max(s => s.ExtraFeatures),
            UniqueCrashes = crashes.Count,
            KnownCrashes = crashes.Count(c => c.IsKnown),
            TotalCrashes = stats.Sum(s => s.TotalCrashes),
            MaxLength = first.Stats.MaxLength,
            CurrentMaxLength = stats.Max(s => s.CurrentMaxLength),
            AgentStarts = stats.Sum(s => s.AgentStarts),
            AgentRecycles = stats.Sum(s => s.AgentRecycles),
            PeakAgentMemoryMB = stats.Max(s => s.PeakAgentMemoryMB),
            SecondsSinceLastNewCoverage = stats.Min(s => s.SecondsSinceLastNewCoverage),
            ExecutionsSinceLastNewCoverage = stats.Min(s => s.ExecutionsSinceLastNewCoverage),
            ManualDictionarySize = stats.Max(s => s.ManualDictionarySize),
            LiteralDictionarySize = stats.Max(s => s.LiteralDictionarySize),
            CmpDictionarySize = stats.Max(s => s.CmpDictionarySize),
            PersistentAutoDictionarySize = stats.Max(s => s.PersistentAutoDictionarySize),
            InputToStateExecutions = stats.Sum(s => s.InputToStateExecutions),
            InputToStateNewInputs = stats.Sum(s => s.InputToStateNewInputs),
            SpliceExecutions = stats.Sum(s => s.SpliceExecutions),
            SolverAnalyses = stats.Sum(s => s.SolverAnalyses),
            SolverAttempts = stats.Sum(s => s.SolverAttempts),
            SolverSuccesses = stats.Sum(s => s.SolverSuccesses),
            ConcolicTraces = stats.Sum(s => s.ConcolicTraces),
            ConcolicTargets = stats.Sum(s => s.ConcolicTargets),
            ConcolicSolved = stats.Sum(s => s.ConcolicSolved),
            ConcolicNewInputs = stats.Sum(s => s.ConcolicNewInputs),
            ConcolicAutoStarted = stats.Any(s => s.ConcolicAutoStarted),
            Workers = results.Length,
        };

        return new FuzzerResult
        {
            StopReason = stopReason,
            Stats = merged,
            Crashes = crashes,
            OutputDirectory = first.OutputDirectory,
            CorpusDirectory = first.CorpusDirectory,
            CrashDirectory = first.CrashDirectory,
        };
    }

    private static void WriteStats(FuzzerResult result)
    {
        try
        {
            File.WriteAllText(Path.Combine(result.OutputDirectory, "fuzzer-stats.json"), JsonSerializer.Serialize(result.Stats, FuzzerJsonContext.Default.FuzzerStats));
        }
        catch (IOException)
        {
        }
    }
}
