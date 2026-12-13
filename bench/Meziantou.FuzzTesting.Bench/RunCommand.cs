using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Meziantou.FuzzTesting.Bench;

internal static partial class RunCommand
{
    public static async Task<int> RunAsync(string[] args)
    {
        var configs = new List<BenchConfig>();
        var filters = new List<string>();
        var seeds = 5;
        var parallel = Math.Max(1, Environment.ProcessorCount / 3);
        var scale = 1d;
        string? output = null;
        for (var i = 0; i < args.Length; i++)
        {
            string Value() => i + 1 < args.Length ? args[++i] : throw new BenchException($"Missing value of {args[i]}");
            switch (args[i])
            {
                case "--config": configs.Add(ParseConfig(Value())); break;
                case "--seeds": seeds = ParseInt(Value(), "--seeds"); break;
                case "--parallel": parallel = ParseInt(Value(), "--parallel"); break;
                case "--filter": filters.Add(Value()); break;
                case "--scale": scale = double.Parse(Value(), CultureInfo.InvariantCulture); break;
                case "--output": output = Path.GetFullPath(Value()); break;
                default: throw new BenchException($"Unknown option '{args[i]}'.\n\n{Usage.Text}");
            }
        }

        if (configs.Count == 0)
            configs.Add(ParseConfig("current=worktree"));

        if (configs.Select(c => c.Name).Distinct(StringComparer.Ordinal).Count() != configs.Count)
            throw new BenchException("The configurations must have different names");

        var root = FindRepositoryRoot();
        var manifest = JsonSerializer.Deserialize<BenchManifest>(File.ReadAllText(Path.Combine(root, "bench", "benchmark.json")), BenchResults.JsonOptions)
            ?? throw new BenchException("bench/benchmark.json is empty");
        var targets = manifest.Targets.Where(t => filters.Count == 0 || filters.Any(f => t.Name.Contains(f, StringComparison.OrdinalIgnoreCase))).ToList();
        if (targets.Count == 0)
            throw new BenchException("No target matches the filters");

        output ??= Path.Combine(root, "bench", "results", DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(output);

        foreach (var config in configs)
            await ResolveConfigAsync(root, output, config);

        var targetAssembly = await BuildTargetsAsync(root, output);

        var results = new BenchResults
        {
            Date = DateTimeOffset.UtcNow,
            Machine = $"{RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}",
            ProcessorCount = Environment.ProcessorCount,
            Parallel = parallel,
            LoadAverageAtStart = GetLoadAverage(),
            Configs = configs,
        };
        var resultsPath = Path.Combine(output, "results.json");

        // The configurations of a (target, seed) pair are started one after the other, so the load of the machine
        // affects them in the same way: the benchmark compares the configurations, not the absolute numbers.
        var jobs = (from target in targets from seed in Enumerable.Range(1, seeds) from config in configs select (target, seed, config)).ToList();
        Console.WriteLine($"{jobs.Count} runs ({targets.Count} targets × {seeds} seeds × {configs.Count} configurations), {parallel} at a time; results in {output}");
        var completed = 0;
        var stopwatch = Stopwatch.StartNew();
        var gate = new Lock();
        await Parallel.ForEachAsync(jobs, new ParallelOptions { MaxDegreeOfParallelism = parallel }, async (job, cancellationToken) =>
        {
            var budget = Math.Max(1000, (long)(job.target.Runs * scale));
            var result = await RunOneAsync(output, targetAssembly, job.target, job.seed, job.config, budget, cancellationToken);
            lock (gate)
            {
                results.Runs.Add(result);
                completed++;
                var summary = result.Error ?? (job.target.IsBug
                    ? (result.Found ? $"found after {result.Executions:N0} executions" : $"not found in {result.Executions:N0} executions")
                    : $"{result.Features:N0} features, {result.Edges:N0} edges, {result.ExecutionsPerSecond:N0} exec/s");
                Console.WriteLine($"[{completed}/{jobs.Count} {stopwatch.Elapsed:hh\\:mm\\:ss}] {job.config.Name} {job.target.Name} seed {job.seed}: {summary}");
                File.WriteAllText(resultsPath, JsonSerializer.Serialize(results, BenchResults.JsonOptions));
            }
        });

        results.LoadAverageAtEnd = GetLoadAverage();
        File.WriteAllText(resultsPath, JsonSerializer.Serialize(results, BenchResults.JsonOptions));
        var report = Report.Format(results);
        File.WriteAllText(Path.Combine(output, "report.md"), report);
        Console.WriteLine();
        Console.WriteLine(report);
        return results.Runs.Any(r => r.Error is not null) ? 1 : 0;
    }

    private static int ParseInt(string value, string option)
        => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var result) && result > 0 ? result : throw new BenchException($"Invalid value of {option}: {value}");

    private static BenchConfig ParseConfig(string value)
    {
        var equals = value.IndexOf('=', StringComparison.Ordinal);
        if (equals <= 0)
            throw new BenchException($"Invalid configuration '{value}': expected <name>=<source> [args]");

        var parts = value[(equals + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
            throw new BenchException($"Invalid configuration '{value}': the source is missing");

        var config = new BenchConfig { Name = value[..equals].Trim(), Source = parts[0] };
        foreach (var part in parts[1..])
        {
            if (part.StartsWith("env:", StringComparison.Ordinal) && part.IndexOf('=', StringComparison.Ordinal) is > 4 and var separator)
                config.Environment[part[4..separator]] = part[(separator + 1)..];
            else
                config.Arguments.Add(part);
        }

        return config;
    }

    private static string FindRepositoryRoot()
    {
        foreach (var start in new[] { Environment.CurrentDirectory, AppContext.BaseDirectory })
        {
            for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
            {
                if (File.Exists(Path.Combine(directory.FullName, "Meziantou.FuzzTesting.slnx")))
                    return directory.FullName;
            }
        }

        throw new BenchException("The repository root (Meziantou.FuzzTesting.slnx) was not found");
    }

    private static async Task ResolveConfigAsync(string root, string output, BenchConfig config)
    {
        if (config.Source == "worktree")
        {
            Console.WriteLine($"{config.Name}: building the CLI of {root}");
            var commit = (await ProcessRunner.RunAsync("git", ["rev-parse", "--short", "HEAD"], root)).Output.Trim();
            var dirty = (await ProcessRunner.RunAsync("git", ["status", "--porcelain", "--untracked-files=no"], root)).Output.Trim().Length > 0;
            config.Commit = dirty ? commit + "+dirty" : commit;
            await BuildCliAsync(root, Path.Combine(output, "builds", config.Name));
            config.CliPath = Path.Combine(output, "builds", config.Name, "dotnet-fuzz.dll");
        }
        else if (config.Source.StartsWith("git:", StringComparison.Ordinal))
        {
            var reference = config.Source["git:".Length..];
            var sha = (await ProcessRunner.RunAsync("git", ["rev-parse", "--verify", reference + "^{commit}"], root)).Output.Trim();
            if (sha.Length == 0)
                throw new BenchException($"{config.Name}: unknown git reference '{reference}'");

            config.Commit = sha[..7];
            var cache = Path.Combine(root, "bench", ".builds", sha);
            config.CliPath = Path.Combine(cache, "dotnet-fuzz.dll");
            if (!File.Exists(config.CliPath))
            {
                Console.WriteLine($"{config.Name}: building the CLI of {reference} ({sha[..7]})");
                // Without symbolic links (macOS: /var is a link to /private/var): the build of the CLI fails in a path that
                // contains one (the references of the CLI are not found)
                var checkout = Path.Combine(ResolveLinks(Path.GetTempPath()), "meziantou-fuzz-bench", sha);
                if (Directory.Exists(checkout))
                {
                    await ProcessRunner.RunAsync("git", ["worktree", "remove", "--force", checkout], root);
                    DeleteDirectory(checkout);
                }

                await ProcessRunner.RunCheckedAsync("git", ["worktree", "add", "--detach", checkout, sha], root);
                try
                {
                    await BuildCliAsync(checkout, cache);
                }
                finally
                {
                    await ProcessRunner.RunAsync("git", ["worktree", "remove", "--force", checkout], root);
                }
            }
            else
            {
                Console.WriteLine($"{config.Name}: CLI of {reference} ({sha[..7]}) from the cache");
            }
        }
        else
        {
            var path = Path.GetFullPath(config.Source);
            config.CliPath = Directory.Exists(path) ? Path.Combine(path, "dotnet-fuzz.dll") : path;
            if (!File.Exists(config.CliPath))
                throw new BenchException($"{config.Name}: '{config.CliPath}' doesn't exist");
        }
    }

    /// <summary>Returns the path with the symbolic links of its directories resolved.</summary>
    private static string ResolveLinks(string path)
    {
        var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
        var root = Path.GetPathRoot(full)!;
        var result = root;
        foreach (var segment in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            result = Path.Combine(result, segment);
            if (new DirectoryInfo(result).ResolveLinkTarget(returnFinalTarget: true) is { } target)
            {
                result = target.FullName;
            }
        }

        return result;
    }

    private static async Task BuildCliAsync(string root, string destination)
    {
        var project = Path.Combine(root, "src", "Meziantou.FuzzTesting.Cli", "Meziantou.FuzzTesting.Cli.csproj");
        // All the target frameworks: with -f, the references of the CLI are not built in a new checkout
        await ProcessRunner.RunCheckedAsync("dotnet", ["build", project, "-c", "Release", "-nologo", "-v", "q"], root);
        CopyDirectory(Path.Combine(root, "src", "Meziantou.FuzzTesting.Cli", "bin", "Release", "net10.0"), destination);
    }

    private static async Task<string> BuildTargetsAsync(string root, string output)
    {
        Console.WriteLine("Building the benchmark targets");
        var projectDirectory = Path.Combine(root, "bench", "FuzzBench.Targets");
        await ProcessRunner.RunCheckedAsync("dotnet", ["build", projectDirectory, "-c", "Release", "-nologo", "-v", "q"], root);
        var destination = Path.Combine(output, "targets");
        CopyDirectory(Path.Combine(projectDirectory, "bin", "Release", "net10.0"), destination);
        return Path.Combine(destination, "FuzzBench.Targets.dll");
    }

    private static async Task<RunResult> RunOneAsync(string output, string targetAssembly, BenchTarget target, int seed, BenchConfig config, long budget, CancellationToken cancellationToken)
    {
        var result = new RunResult { Config = config.Name, Target = target.Name, Kind = target.IsBug ? "bug" : "coverage", Seed = seed, Budget = budget };
        var directory = Path.Combine(output, "runs", config.Name, target.Name, seed.ToString(CultureInfo.InvariantCulture));
        DeleteDirectory(directory);
        Directory.CreateDirectory(directory);

        List<string> arguments =
        [
            config.CliPath, "run", "--assembly", targetAssembly, "-t", target.Name, "-o", directory,
            "--runs", budget.ToString(CultureInfo.InvariantCulture), "--seed", seed.ToString(CultureInfo.InvariantCulture), "--max-time", "20m",
        ];
        foreach (var include in target.Include)
            arguments.AddRange(["--include", include]);

        if (!target.IsBug)
            arguments.Add("--keep-going");

        arguments.AddRange(config.Arguments);

        var run = await ProcessRunner.RunAsync("dotnet", arguments, directory, Path.Combine(directory, "fuzz.log"), config.Environment, cancellationToken);
        result.ExitCode = run.ExitCode;
        var statsPath = Path.Combine(directory, "fuzzer-stats.json");
        if (run.ExitCode is not (0 or 1) || !File.Exists(statsPath))
        {
            result.Error = $"exit code {run.ExitCode}, see {Path.Combine(directory, "fuzz.log")}";
            return result;
        }

        using (var stats = JsonDocument.Parse(File.ReadAllText(statsPath)))
        {
            var element = stats.RootElement;
            long Long(string name) => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetInt64() : 0;
            double Double(string name) => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : 0;
            result.Executions = Long("executions");
            result.Features = (int)Long("features");
            result.Edges = (int)Long("edges");
            result.CorpusCount = (int)Long("corpusCount");
            result.ElapsedSeconds = Double("elapsedSeconds");
            result.ExecutionsPerSecond = Double("executionsPerSecond");
            result.InputToStateExecutions = Long("inputToStateExecutions");
            result.SolverSuccesses = Long("solverSuccesses");
            result.ConcolicNewInputs = Long("concolicNewInputs");
        }

        if (target.IsBug)
        {
            var crashes = Path.Combine(directory, "crashes");
            result.Found = run.ExitCode == 1 && Directory.Exists(crashes)
                && Directory.EnumerateFiles(crashes, "*.txt").Any(file => File.ReadAllText(file).Contains("Planted bug", StringComparison.Ordinal));
            if (run.ExitCode == 1 && !result.Found)
                result.Error = $"a crash that isn't the planted bug, see {crashes}";
        }

        // The instrumented assemblies and the shared memory are the biggest files: keep the corpus, the crashes and the log
        DeleteDirectory(Path.Combine(directory, ".instrumented"));
        foreach (var work in Directory.EnumerateDirectories(directory, ".work*"))
            DeleteDirectory(work);

        return result;
    }

    private static void CopyDirectory(string source, string destination)
    {
        if (!Directory.Exists(source))
            throw new BenchException($"'{source}' doesn't exist");

        DeleteDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(destination, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    private static void DeleteDirectory(string path)
    {
        if (Directory.Exists(path))
            Directory.Delete(path, recursive: true);
    }

    private static double? GetLoadAverage()
    {
        if (OperatingSystem.IsWindows())
            return null;

        var values = new double[1];
        return GetLoadAverage(values, 1) == 1 ? Math.Round(values[0], 2, MidpointRounding.ToEven) : null;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("libc", EntryPoint = "getloadavg")]
    private static partial int GetLoadAverage([Out] double[] loadavg, int nelem);
}

internal static class ProcessRunner
{
    public sealed record Result(int ExitCode, string Output);

    public static async Task<Result> RunCheckedAsync(string fileName, IEnumerable<string> arguments, string workingDirectory)
    {
        var result = await RunAsync(fileName, arguments, workingDirectory);
        if (result.ExitCode != 0)
            throw new BenchException($"'{fileName} {string.Join(' ', arguments)}' failed with exit code {result.ExitCode}:\n{result.Output}");

        return result;
    }

    public static async Task<Result> RunAsync(string fileName, IEnumerable<string> arguments, string workingDirectory, string? logPath = null, IReadOnlyDictionary<string, string>? environment = null, CancellationToken cancellationToken = default)
    {
        var startInfo = new ProcessStartInfo(fileName)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);

        foreach (var (name, value) in environment ?? new Dictionary<string, string>())
            startInfo.Environment[name] = value;

        using var process = Process.Start(startInfo) ?? throw new BenchException($"Cannot start '{fileName}'");
        var output = new System.Text.StringBuilder();
        var outputLock = new Lock();
        void OnData(object sender, DataReceivedEventArgs e)
        {
            if (e.Data is null)
                return;

            lock (outputLock)
                output.AppendLine(e.Data);
        }

        process.OutputDataReceived += OnData;
        process.ErrorDataReceived += OnData;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        await process.WaitForExitAsync(cancellationToken);
        process.WaitForExit();
        var text = output.ToString();
        if (logPath is not null)
            await File.WriteAllTextAsync(logPath, text, cancellationToken);

        return new Result(process.ExitCode, text);
    }
}
