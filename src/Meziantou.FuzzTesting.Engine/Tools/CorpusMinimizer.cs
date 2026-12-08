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
    public static CorpusMinimizerResult Run(CorpusMinimizerOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var log = options.Log ?? (_ => { });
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
            using var agent = AgentProcess.Start(options.CreateAgentOptions(instrumented.TargetPath, Path.Combine(workDirectory, "agent"), maxLength));
            var feedback = new CoverageFeedback(agent.Memory.Coverage.Length, agent.Memory.EdgeMapSize);

            // Run each distinct input once
            var runs = new List<(string File, byte[] Data, List<int> Features)>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var crashes = 0;
            long inputSize = 0;
            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var data = File.ReadAllBytes(file);
                inputSize += data.Length;
                if (!seen.Add(CorpusEntry.ComputeId(data)))
                    continue;

                var result = agent.Run(data);
                if (result.IsCrash)
                {
                    crashes++;
                    log($"INFO: Skipping {file}: {result.Crash}");
                    continue;
                }

                runs.Add((file, data, [.. feedback.GetFeatures(agent.Memory.Coverage)]));
                if (runs.Count % 1000 == 0)
                {
                    log(string.Create(CultureInfo.InvariantCulture, $"INFO: Executed {runs.Count}/{files.Count} inputs"));
                }
            }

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
        }
        finally
        {
            if (ownWorkDirectory)
            {
                TryDeleteDirectory(workDirectory);
            }
        }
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
