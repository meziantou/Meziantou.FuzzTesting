using System.Diagnostics;
using System.Globalization;

namespace Meziantou.FuzzTesting.Engine.Tools;

public sealed class CrashMinimizerOptions : TargetToolOptions
{
    /// <summary>The input that makes the target crash.</summary>
    public required string InputPath { get; init; }

    /// <summary>Where to write the minimized input. Defaults to <c>&lt;input&gt;.min</c>.</summary>
    public string? OutputPath { get; init; }

    /// <summary>Maximum number of executions.</summary>
    public long MaxExecutions { get; init; } = 10_000;

    /// <summary>Maximum duration.</summary>
    public TimeSpan MaxTime { get; init; } = TimeSpan.FromMinutes(5);
}

public sealed class CrashMinimizerResult
{
    public required CrashInfo Crash { get; init; }

    public required byte[] Input { get; init; }

    public required int OriginalLength { get; init; }

    public required string OutputPath { get; init; }

    public required long Executions { get; init; }
}

/// <summary>
/// Shrinks an input while it still makes the target crash with the same crash (kind and hash): removes chunks of
/// decreasing size, then replaces bytes by simpler values (0, '0', ' '), until nothing changes (like afl-tmin).
/// </summary>
public static class CrashMinimizer
{
    public static CrashMinimizerResult Run(CrashMinimizerOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var log = options.Log ?? (_ => { });
        var targetPath = options.GetTargetAssemblyPath();
        var input = File.ReadAllBytes(options.InputPath);
        var outputPath = Path.GetFullPath(options.OutputPath ?? options.InputPath + ".min");

        var workDirectory = Directory.CreateTempSubdirectory("mzfz-min-").FullName;
        try
        {
            using var agent = AgentProcess.Start(options.CreateAgentOptions(targetPath, workDirectory, input.Length));
            var expected = agent.Run(input).Crash ?? throw new FuzzerException($"The input '{options.InputPath}' does not crash the target.");
            log($"INFO: Crash: {expected}");
            log($"INFO: Input: {input.Length} bytes");

            var minimizer = new Minimizer(agent, expected, options, cancellationToken);
            var current = minimizer.Minimize(input, log);
            File.WriteAllBytes(outputPath, current);
            log(string.Create(CultureInfo.InvariantCulture, $"INFO: Minimized from {input.Length} to {current.Length} bytes in {minimizer.Executions} executions: {outputPath}"));
            return new CrashMinimizerResult
            {
                Crash = expected,
                Input = current,
                OriginalLength = input.Length,
                OutputPath = outputPath,
                Executions = minimizer.Executions,
            };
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

    private sealed class Minimizer(AgentProcess agent, CrashInfo expected, CrashMinimizerOptions options, CancellationToken cancellationToken)
    {
        private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
        private readonly HashSet<string> _tried = new(StringComparer.Ordinal);

        public long Executions { get; private set; }

        private bool IsOverBudget => Executions >= options.MaxExecutions || _stopwatch.Elapsed >= options.MaxTime || cancellationToken.IsCancellationRequested;

        public byte[] Minimize(byte[] input, Action<string> log)
        {
            var current = input;
            bool progress;
            do
            {
                progress = false;

                // Remove chunks, from half the input to single bytes
                for (var chunk = Math.Max(1, current.Length / 2); chunk >= 1 && !IsOverBudget; chunk /= 2)
                {
                    for (var start = 0; start < current.Length && !IsOverBudget;)
                    {
                        var length = Math.Min(chunk, current.Length - start);
                        var candidate = new byte[current.Length - length];
                        current.AsSpan(0, start).CopyTo(candidate);
                        current.AsSpan(start + length).CopyTo(candidate.AsSpan(start));
                        if (IsSameCrash(candidate))
                        {
                            current = candidate;
                            progress = true;
                            log(string.Create(CultureInfo.InvariantCulture, $"#{Executions}\tREDUCE L: {current.Length}"));
                        }
                        else
                        {
                            start += chunk;
                        }
                    }

                    if (chunk == 1)
                        break;
                }

                // Simplify the bytes
                for (var i = 0; i < current.Length && !IsOverBudget; i++)
                {
                    foreach (var value in (ReadOnlySpan<byte>)[0, (byte)'0', (byte)' '])
                    {
                        if (current[i] == value || (current[i] is 0 or (byte)'0' or (byte)' ' && value != 0))
                            break;

                        var candidate = current.ToArray();
                        candidate[i] = value;
                        if (IsSameCrash(candidate))
                        {
                            current = candidate;
                            progress = true;
                            break;
                        }
                    }
                }
            }
            while (progress && !IsOverBudget);

            return current;
        }

        private bool IsSameCrash(byte[] candidate)
        {
            if (!_tried.Add(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(candidate))))
                return false;

            Executions++;
            var crash = agent.Run(candidate).Crash;
            return crash is not null && crash.Kind == expected.Kind && crash.Hash == expected.Hash;
        }
    }
}
