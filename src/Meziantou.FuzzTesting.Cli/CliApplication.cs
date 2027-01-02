using System.CommandLine;
using System.Globalization;
using Meziantou.FuzzTesting.Core;
using Meziantou.FuzzTesting.Engine;
using Meziantou.FuzzTesting.Engine.Races;
using Meziantou.FuzzTesting.Instrumentation;
using Meziantou.FuzzTesting.Solver;

namespace Meziantou.FuzzTesting.Cli;

/// <summary>The <c>dotnet fuzz</c> commands.</summary>
internal sealed class CliApplication
{
    public const int ExitSuccess = 0;
    public const int ExitCrash = 1;
    public const int ExitError = 2;

    private readonly TextWriter _output;
    private readonly TextWriter _error;

    private readonly Option<string?> _project = new("--project", "-p") { Description = "The project containing the fuzz targets (default: the project in the current directory)." };
    private readonly Option<string?> _assembly = new("--assembly", "-a") { Description = "A built assembly containing the fuzz targets, instead of a project." };
    private readonly Option<string> _configuration = new("--configuration", "-c") { Description = "The build configuration.", DefaultValueFactory = _ => "Release" };
    private readonly Option<string?> _framework = new("--framework", "-f") { Description = "The target framework to build (default: the first one of the project)." };
    private readonly Option<bool> _noBuild = new("--no-build") { Description = "Don't build the project." };
    private readonly Option<string?> _target = new("--target", "-t") { Description = "The fuzz target: method name, Type.Method or full name. Optional when there is one target." };
    private readonly Option<TimeSpan?> _timeout = new("--timeout") { Description = "Maximum duration of one execution (e.g. 500ms, 10s).", CustomParser = ValueParsers.ParseDuration };
    private readonly Option<int?> _memoryLimit = new("--memory-limit") { Description = "Memory limit of the agent process (e.g. 2GB, 512MB).", CustomParser = ValueParsers.ParseSizeMB };
    private readonly Option<int?> _mallocLimit = new("--malloc-limit") { Description = "Maximum memory allocated by one execution (e.g. 512MB).", CustomParser = ValueParsers.ParseSizeMB };
    private readonly Option<int?> _stackSize = new("--stack-size") { Description = "Stack size of the thread running the target (e.g. 256KB, 1MB).", CustomParser = ValueParsers.ParseSizeKB };
    private readonly Option<string[]> _include = new("--include") { Description = "Assemblies to instrument in addition to the user code, such as dependencies (glob on the assembly name). Framework assemblies must be named explicitly (System.Text.Json, Microsoft.Extensions.*)." };
    private readonly Option<string[]> _exclude = new("--exclude") { Description = "Assemblies not to instrument (glob on the assembly name)." };
    private readonly Option<bool> _verbose = new("--verbose", "-v") { Description = "Show more details, such as the list of the instrumented assemblies." };

    public CliApplication(TextWriter output, TextWriter error)
    {
        _output = TextWriter.Synchronized(output);
        _error = TextWriter.Synchronized(error);
    }

    public static Task<int> RunConsoleAsync(string[] args) => new CliApplication(Console.Out, Console.Error).RunAsync(args, CancellationToken.None);

    public async Task<int> RunAsync(string[] args, CancellationToken cancellationToken)
    {
        var root = new RootCommand("Coverage-guided fuzzing for .NET")
        {
            CreateListCommand(),
            CreateRunCommand(),
            CreateReproCommand(),
            CreateRaceCommand(),
            CreatePromoteCommand(),
            CreateMinimizeCommand(),
            CreateCorpusMinimizeCommand(),
            CreateCoverageCommand(),
            CreateSelfTestCommand(),
        };

        var parseResult = root.Parse(args);
        if (parseResult.Errors.Count > 0)
        {
            foreach (var error in parseResult.Errors)
            {
                _error.WriteLine("error: " + error.Message);
            }

            _error.WriteLine("Use --help to see the available commands and options.");
            return ExitError;
        }

        // After Ctrl+C, the default of 2 seconds can be too short to read and write what was found
        var configuration = new InvocationConfiguration { Output = _output, Error = _error, ProcessTerminationTimeout = TimeSpan.FromSeconds(30) };
        return await parseResult.InvokeAsync(configuration, cancellationToken);
    }

    private void AddTargetSourceOptions(Command command)
    {
        command.Options.Add(_project);
        command.Options.Add(_assembly);
        command.Options.Add(_configuration);
        command.Options.Add(_framework);
        command.Options.Add(_noBuild);
    }

    private void AddLimitOptions(Command command)
    {
        command.Options.Add(_timeout);
        command.Options.Add(_memoryLimit);
        command.Options.Add(_mallocLimit);
        command.Options.Add(_stackSize);
    }

    private Command CreateListCommand()
    {
        var command = new Command("list", "List the fuzz targets.");
        AddTargetSourceOptions(command);
        command.SetAction((parseResult, cancellationToken) => ExecuteAsync(async () =>
        {
            var assemblyPath = await GetAssemblyAsync(parseResult, cancellationToken);
            var targets = FuzzTargetLister.List(assemblyPath);
            if (targets.Count == 0)
            {
                _output.WriteLine("No fuzz target found in " + assemblyPath);
                return ExitSuccess;
            }

            foreach (var target in targets)
            {
                var line = target.FullName + target.Parameters;
                if (target.Name != target.FullName[(target.FullName.LastIndexOf('.') + 1)..])
                    line = target.Name + ": " + line;

                if (target.CustomMutator is not null)
                    line += "  [mutator: " + target.CustomMutator + "]";

                if (target.Error is not null)
                    line += "  [invalid: " + target.Error + "]";

                _output.WriteLine(line);
            }

            // Seed folders ignored because of their name, and targets sharing their folders (Type.Method)
            foreach (var warning in FuzzProjectLayout.GetLayoutWarnings(GetProjectDirectory(parseResult), targets))
            {
                _output.WriteLine("WARNING: " + warning);
            }

            return targets.Any(t => t.Error is not null) ? ExitError : ExitSuccess;
        }));

        return command;
    }

    private Command CreateRunCommand()
    {
        var output = new Option<string?>("--output", "-o") { Description = "Directory of the corpus, crashes and statistics (default: <project>/.fuzz/<target>)." };
        var corpus = new Option<string?>("--corpus") { Description = "Corpus directory (default: <output>/corpus). Existing inputs are used as seeds." };
        var crashes = new Option<string?>("--crashes") { Description = "Directory where crashes are saved (default: <output>/crashes)." };
        var seeds = new Option<string[]>("--seeds") { Description = "Directories of initial inputs (not modified)." };
        var dictionaries = new Option<string[]>("--dict") { Description = "Dictionary files (AFL/libFuzzer format)." };
        var maxLength = new Option<int?>("--max-len") { Description = "Maximum input length (default: the target's MaxLength, or 4096)." };
        var maxTime = new Option<TimeSpan?>("--max-time") { Description = "Stop after this duration (e.g. 30s, 10m, 2h).", CustomParser = ValueParsers.ParseDuration };
        var runs = new Option<long?>("--runs") { Description = "Stop after this number of executions." };
        var seed = new Option<int?>("--seed") { Description = "Seed of the random generator." };
        var keepGoing = new Option<bool>("--keep-going") { Description = "Keep fuzzing after a crash (each unique crash is saved)." };
        var ignoreKnownCrashes = new Option<bool>("--ignore-known-crashes") { Description = "Exit with 0 when the only crashes are known crashes: seeds of Regressions/ that still crash (e.g. a nightly run that should fail only on new crashes)." };
        var noCmpLog = new Option<bool>("--no-cmplog") { Description = "Don't instrument comparisons nor use their operands." };
        var literals = new Option<bool>("--literals") { Description = "Also use the string literals of the instrumented assemblies as a dictionary (helps when keywords are looked up where the comparison hooks don't see them, e.g. a custom hash table)." };
        var valueProfile = new Option<bool>("--value-profile") { Description = "Also keep the inputs that get closer to satisfying a comparison (more equal bits, a longer common prefix) or that match a new value at a comparison. Larger corpus, slower executions." };
        var noStates = new Option<bool>("--no-states") { Description = "Don't use the transitions of the state variables (fields and locals of an enum type) as coverage." };
        var noSolver = new Option<bool>("--no-solver") { Description = "Don't solve the comparisons that mutations don't flip." };
        var noAutoConcolic = new Option<bool>("--no-auto-concolic") { Description = "Don't start concolic execution when the coverage stalls (no new coverage in 200,000 executions or 2 minutes)." };
        var concolic = new Option<bool>("--concolic") { Description = "Also explore the paths of the corpus inputs with concolic execution (slower; requires the solver)." };
        var solver = new Option<SolverKind>("--solver") { Description = "Solver: Auto (built-in, then Z3 when available), BuiltIn or Z3. Set Z3_LIBRARY_PATH to use a libz3 not shipped for this platform.", DefaultValueFactory = _ => SolverKind.Auto };
        var jobs = new Option<int>("--jobs", "-j") { Description = "Number of workers fuzzing in parallel, sharing the corpus (0: one per core).", DefaultValueFactory = _ => 1 };
        var inProcess = new Option<bool>("--in-process") { Description = "Run the target in the fuzzer process: faster, but a crash that ends the process (stack overflow, FailFast) ends the fuzzer, and the memory limit is not enforced." };
        var deterministic = new Option<bool>("--deterministic") { Description = "Run the same inputs on every run with the same --seed and --runs, whatever the speed of the machine: the stages are budgeted in executions instead of time, and the solvers are waited for (slower)." };
        var batchSize = new Option<int?>("--batch-size") { Description = "Maximum number of inputs the agent runs per round trip (default: " + Fuzzer.DefaultMaxBatchSize.ToString(CultureInfo.InvariantCulture) + "; 1 disables batches)." };

        var command = new Command("run", "Fuzz a target.");
        AddTargetSourceOptions(command);
        command.Options.Add(_target);
        command.Options.Add(output);
        command.Options.Add(corpus);
        command.Options.Add(crashes);
        command.Options.Add(seeds);
        command.Options.Add(dictionaries);
        command.Options.Add(maxLength);
        command.Options.Add(maxTime);
        command.Options.Add(runs);
        command.Options.Add(seed);
        command.Options.Add(_include);
        command.Options.Add(_exclude);
        command.Options.Add(keepGoing);
        command.Options.Add(ignoreKnownCrashes);
        command.Options.Add(noCmpLog);
        command.Options.Add(literals);
        command.Options.Add(valueProfile);
        command.Options.Add(noStates);
        command.Options.Add(noSolver);
        command.Options.Add(concolic);
        command.Options.Add(noAutoConcolic);
        command.Options.Add(solver);
        command.Options.Add(jobs);
        command.Options.Add(inProcess);
        command.Options.Add(batchSize);
        command.Options.Add(deterministic);
        command.Options.Add(_verbose);
        AddLimitOptions(command);

        command.SetAction((parseResult, cancellationToken) => ExecuteAsync(async () =>
        {
            var jobCount = parseResult.GetValue(jobs);
            if (jobCount < 0)
                throw new CliException("--jobs must be 0 (one worker per core) or more.");

            if (parseResult.GetValue(inProcess) && jobCount != 1)
                throw new CliException("--in-process can't be used with --jobs: the coverage hooks are global to the process.");

            if (parseResult.GetValue(deterministic) && jobCount != 1)
                throw new CliException("--deterministic can't be used with --jobs: the workers share the corpus as they go.");

            if (parseResult.GetValue(batchSize) is < 1 or > Fuzzer.MaxBatchSize)
                throw new CliException("--batch-size must be between 1 and " + Fuzzer.MaxBatchSize.ToString(CultureInfo.InvariantCulture) + ".");

            var assemblyPath = await GetAssemblyAsync(parseResult, cancellationToken);
            var targetName = parseResult.GetValue(_target);

            var instrumentation = new InstrumentationOptions { InstrumentComparisons = !parseResult.GetValue(noCmpLog), InstrumentStates = !parseResult.GetValue(noStates) };
            foreach (var value in parseResult.GetValue(_include) ?? [])
            {
                instrumentation.Include.Add(value);
            }

            foreach (var value in parseResult.GetValue(_exclude) ?? [])
            {
                instrumentation.Exclude.Add(value);
            }

            var options = new FuzzerOptions
            {
                TargetAssemblyPath = assemblyPath,
                TargetName = targetName,
                ProjectDirectory = GetProjectDirectory(parseResult),
                OutputDirectory = parseResult.GetValue(output),
                InstrumentationCacheDirectory = GetInstrumentationCacheDirectory(parseResult, parseResult.GetValue(output)),
                CorpusDirectory = parseResult.GetValue(corpus),
                CrashDirectory = parseResult.GetValue(crashes),
                Instrumentation = instrumentation,
                MaxLength = parseResult.GetValue(maxLength),
                MaxTime = parseResult.GetValue(maxTime),
                MaxExecutions = parseResult.GetValue(runs),
                Seed = parseResult.GetValue(seed),
                Timeout = parseResult.GetValue(_timeout),
                MemoryLimitMB = parseResult.GetValue(_memoryLimit),
                MallocLimitMB = parseResult.GetValue(_mallocLimit),
                StackSizeKB = parseResult.GetValue(_stackSize),
                StopOnFirstCrash = !parseResult.GetValue(keepGoing),
                UseCmpLog = !parseResult.GetValue(noCmpLog),
                UseLiteralDictionary = parseResult.GetValue(literals),
                ValueProfile = parseResult.GetValue(valueProfile),
                UseSolver = !parseResult.GetValue(noSolver),
                Concolic = parseResult.GetValue(concolic),
                AutoConcolic = !parseResult.GetValue(noAutoConcolic),
                Solver = parseResult.GetValue(solver),
                Jobs = jobCount == 0 ? Environment.ProcessorCount : jobCount,
                InProcess = parseResult.GetValue(inProcess),
                BatchSize = parseResult.GetValue(batchSize),
                Deterministic = parseResult.GetValue(deterministic),
                Verbose = parseResult.GetValue(_verbose),
                Log = _output.WriteLine,
            };

            foreach (var value in parseResult.GetValue(seeds) ?? [])
            {
                options.SeedDirectories.Add(value);
            }

            foreach (var value in parseResult.GetValue(dictionaries) ?? [])
            {
                options.DictionaryFiles.Add(value);
            }

            var result = await Task.Run(() => Fuzzer.Run(options, cancellationToken), CancellationToken.None);
            foreach (var crash in result.Crashes)
            {
                _output.WriteLine("Crash: " + crash.InputPath + (crash.IsKnown ? " (known, from Regressions/)" : ""));
            }

            if (!result.HasCrashes)
                return ExitSuccess;

            // The first new crash is the one to look at
            var firstCrash = result.Crashes.FirstOrDefault(c => !c.IsKnown) ?? result.Crashes[0];
            _output.WriteLine("Reproduce with: dotnet fuzz repro " + GetReproArguments(parseResult, assemblyPath) + " \"" + firstCrash.InputPath + "\"");
            if (!result.HasNewCrashes && parseResult.GetValue(ignoreKnownCrashes))
            {
                _output.WriteLine("INFO: Only known crashes of Regressions/ (--ignore-known-crashes): exit code 0");
                return ExitSuccess;
            }

            return ExitCrash;
        }));

        return command;
    }

    private Command CreateReproCommand()
    {
        var inputs = new Argument<string[]>("inputs") { Description = "Input files or directories to run.", Arity = ArgumentArity.ZeroOrMore };
        var directories = new Option<string[]>("--dir") { Description = "Directories of inputs to run (e.g. Regressions/<target>). The command fails if any input crashes." };
        var include = new Option<string[]>("--include") { Description = "For a race or a deadlock: the same value as for the race command (glob on the assembly name)." };
        var exclude = new Option<string[]>("--exclude") { Description = "For a race or a deadlock: the same value as for the race command (glob on the assembly name)." };
        var command = new Command("repro", "Run inputs (e.g. a crash, or the regressions of a target) and print the result.");
        AddTargetSourceOptions(command);
        command.Options.Add(_target);
        command.Options.Add(directories);
        command.Options.Add(include);
        command.Options.Add(exclude);
        AddLimitOptions(command);
        command.Arguments.Add(inputs);

        command.SetAction((parseResult, cancellationToken) => ExecuteAsync(async () =>
        {
            var files = new List<string>();
            var directoryValues = parseResult.GetValue(directories) ?? [];
            var inputValues = parseResult.GetValue(inputs) ?? [];
            if (inputValues.Length == 0 && directoryValues.Length == 0)
                throw new CliException("Specify the inputs to run, or a directory with --dir.");

            foreach (var directory in directoryValues)
            {
                if (!Directory.Exists(directory))
                    throw new CliException($"Directory '{directory}' not found.");

                files.AddRange(FuzzProjectLayout.EnumerateInputFiles(directory));
            }

            files.AddRange(GetInputFiles(inputValues));
            var detector = new RaceDetectorOptions();
            AddPatterns(detector, parseResult.GetValue(include), parseResult.GetValue(exclude));
            var assemblyPath = await GetAssemblyAsync(parseResult, cancellationToken);
            using var agent = AgentProcess.Start(new AgentProcessOptions
            {
                TargetAssemblyPath = assemblyPath,
                TargetName = parseResult.GetValue(_target),
                Timeout = parseResult.GetValue(_timeout),
                MemoryLimitMB = parseResult.GetValue(_memoryLimit),
                MallocLimitMB = parseResult.GetValue(_mallocLimit),
                StackSizeKB = parseResult.GetValue(_stackSize),
                MaxInputLength = Math.Max(1024 * 1024, files.Count == 0 ? 0 : (int)Math.Min(files.Max(f => new FileInfo(f).Length), Array.MaxLength)),
                Log = _output.WriteLine,
            });

            _output.WriteLine("INFO: Target: " + agent.TargetInfo.FullName);
            var crashCount = 0;
            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (RaceReport.IsReportFile(file))
                {
                    // Only the race detector sees the problem of this input
                    crashCount += ReproduceRace(parseResult, detector, assemblyPath, file, cancellationToken) ? 1 : 0;
                    continue;
                }

                var data = File.ReadAllBytes(file);
                var result = agent.Run(data);
                var duration = result.Duration.TotalMilliseconds.ToString("F1", CultureInfo.InvariantCulture);
                if (!result.IsCrash)
                {
                    _output.WriteLine($"OK: {file} ({data.Length} bytes, {duration}ms{(result.IgnoredException ? ", ignored exception" : "")})");
                    continue;
                }

                crashCount++;
                var crash = result.Crash!;
                _output.WriteLine($"CRASH: {file} ({data.Length} bytes, {duration}ms)");
                _output.WriteLine($"=={crash.Kind.ToFileName()}== {crash.ExceptionType} {crash.Message}".TrimEnd());
                if (!string.IsNullOrEmpty(crash.StackTrace))
                {
                    _output.WriteLine(crash.StackTrace);
                }
                else if (!string.IsNullOrEmpty(crash.Output))
                {
                    _output.WriteLine(crash.Output);
                }

                _output.WriteLine("Hash: " + crash.Hash);
            }

            _output.WriteLine($"Executed {files.Count} input(s), {crashCount} crash(es)");
            return crashCount > 0 ? ExitCrash : ExitSuccess;
        }));

        return command;
    }

    private bool ReproduceRace(ParseResult parseResult, RaceDetectorOptions detector, string assemblyPath, string file, CancellationToken cancellationToken)
    {
        var attempts = RaceRunner.Reproduce(
            new RaceRunnerOptions
            {
                Detector = detector,
                TargetAssemblyPath = assemblyPath,
                TargetName = parseResult.GetValue(_target),
                Timeout = parseResult.GetValue(_timeout),
                MemoryLimitMB = parseResult.GetValue(_memoryLimit),
                MallocLimitMB = parseResult.GetValue(_mallocLimit),
                StackSizeKB = parseResult.GetValue(_stackSize),
                Log = _output.WriteLine,
            },
            file,
            cancellationToken: cancellationToken);
        var problem = Path.GetFileName(file).StartsWith("deadlock-", StringComparison.OrdinalIgnoreCase) ? "deadlock" : "race";
        _output.WriteLine(attempts is null
            ? string.Create(CultureInfo.InvariantCulture, $"OK: {file} (the {problem} was not seen again in {RaceRunner.ReproductionAttempts} attempts)")
            : string.Create(CultureInfo.InvariantCulture, $"{problem.ToUpperInvariant()}: {file} (seen again after {attempts} attempt(s))"));
        return attempts is not null;
    }

    private static void AddPatterns(RaceDetectorOptions detector, string[]? include, string[]? exclude)
    {
        foreach (var value in include ?? [])
        {
            detector.Include.Add(value);
        }

        foreach (var value in exclude ?? [])
        {
            detector.Exclude.Add(value);
        }
    }

    private Command CreateRaceCommand()
    {
        var inputs = new Argument<string[]>("inputs") { Description = "Input files or directories to run (default: the corpus and the regressions of the target), or -- and a command (e.g. -- dotnet test).", Arity = ArgumentArity.ZeroOrMore };
        var output = new Option<string?>("--output", "-o") { Description = "Directory of the corpus and crashes (default: <project>/.fuzz/<target>)." };
        var repeat = new Option<int>("--repeat") { Description = "Number of times each input runs.", DefaultValueFactory = _ => 1 };
        var delay = new Option<bool>("--delay") { Description = "Make the threads wait for a short random time around their synchronization, to show rare races (slower)." };
        var seed = new Option<ulong?>("--seed") { Description = "Seed of the delays (with --delay). It is in each report." };
        var suppress = new Option<string[]>("--suppress") { Description = "Files with the methods, fields, collections and locks whose reports are hidden: one per line, * is a wildcard, # starts a comment." };
        var noDeadlocks = new Option<bool>("--no-deadlocks") { Description = "Only look for races, and not for threads that block each other." };
        var publication = new Option<bool>("--publication") { Description = "Exit with 1 when an object is shared with another thread without synchronization, even if nothing else is wrong." };
        var detectorMemory = new Option<int?>("--detector-memory") { Description = "Memory that the detector can use in each process before it forgets the oldest accesses (default: 1GB).", CustomParser = ValueParsers.ParseSizeMB };
        var command = new Command("race", "Find data races and deadlocks while inputs, or any command that starts .NET, run.");
        AddTargetSourceOptions(command);
        command.Options.Add(_target);
        command.Options.Add(output);
        command.Options.Add(repeat);
        command.Options.Add(delay);
        command.Options.Add(seed);
        command.Options.Add(_include);
        command.Options.Add(_exclude);
        command.Options.Add(suppress);
        command.Options.Add(noDeadlocks);
        command.Options.Add(publication);
        command.Options.Add(detectorMemory);
        AddLimitOptions(command);
        command.Arguments.Add(inputs);

        command.SetAction((parseResult, cancellationToken) => ExecuteAsync(async () =>
        {
            if (parseResult.GetValue(seed) is not null && !parseResult.GetValue(delay))
                throw new CliException("--seed needs --delay: it is the seed of the delays.");

            if (parseResult.GetValue(repeat) < 1)
                throw new CliException("--repeat must be 1 or more.");

            if (parseResult.GetValue(detectorMemory) is <= 0)
                throw new CliException("--detector-memory must be at least 1MB.");

            var suppressions = new RaceSuppressions();
            foreach (var file in parseResult.GetValue(suppress) ?? [])
            {
                if (!File.Exists(file))
                    throw new CliException($"Suppression file '{file}' not found.");

                suppressions.AddFile(file);
            }

            var detector = new RaceDetectorOptions
            {
                Delay = parseResult.GetValue(delay),
                Seed = parseResult.GetValue(seed),
                Deadlocks = !parseResult.GetValue(noDeadlocks),
                MemoryLimitMB = parseResult.GetValue(detectorMemory) ?? RaceDetectorOptions.DefaultMemoryLimitMB,
            };
            AddPatterns(detector, parseResult.GetValue(_include), parseResult.GetValue(_exclude));
            var values = parseResult.GetValue(inputs) ?? [];
            RaceResult result;
            if (parseResult.Tokens.Any(token => token.Type == System.CommandLine.Parsing.TokenType.DoubleDash))
            {
                if (values.Length == 0)
                    throw new CliException("Specify the command to run after --.");

                if (parseResult.GetValue(_target) is not null || parseResult.GetValue(repeat) != 1)
                    throw new CliException("--target and --repeat can't be used with a command.");

                result = await RaceRunner.RunCommandAsync(new RaceRunnerOptions { Detector = detector, Suppressions = suppressions, Log = _output.WriteLine }, values, cancellationToken);
            }
            else
            {
                var assemblyPath = await GetAssemblyAsync(parseResult, cancellationToken);
                var target = FuzzTargetLister.Resolve(assemblyPath, parseResult.GetValue(_target));
                var folderName = FuzzProjectLayout.GetTargetFolderName(target.FullName);
                var projectDirectory = GetProjectDirectory(parseResult);
                var outputDirectory = Path.GetFullPath(parseResult.GetValue(output) ?? FuzzProjectLayout.GetWorkingDirectory(projectDirectory, folderName));
                if (parseResult.GetValue(output) is null)
                {
                    FuzzProjectLayout.IgnoreWorkingDirectory(Path.Combine(projectDirectory, FuzzProjectLayout.WorkingFolderName));
                }

                var files = values.Length > 0
                    ? GetInputFiles(values)
                    : [.. new[] { Path.Combine(outputDirectory, "corpus"), FuzzProjectLayout.GetCorpusDirectory(projectDirectory, folderName), FuzzProjectLayout.GetRegressionsDirectory(projectDirectory, folderName) }.SelectMany(FuzzProjectLayout.EnumerateInputFiles)];
                var options = new RaceRunnerOptions
                {
                    Detector = detector,
                    Suppressions = suppressions,
                    Log = _output.WriteLine,
                    TargetAssemblyPath = assemblyPath,
                    TargetName = target.FullName,
                    Timeout = parseResult.GetValue(_timeout),
                    MemoryLimitMB = parseResult.GetValue(_memoryLimit),
                    MallocLimitMB = parseResult.GetValue(_mallocLimit),
                    StackSizeKB = parseResult.GetValue(_stackSize),
                    RepeatCount = parseResult.GetValue(repeat),
                    UseTargetSeeds = values.Length == 0,
                    CrashDirectory = Path.Combine(outputDirectory, "crashes"),
                };
                result = await Task.Run(() => RaceRunner.RunInputs(options, [.. files.Select(file => new RaceInput(file, File.ReadAllBytes(file)))], cancellationToken), CancellationToken.None);
                if (result.Findings.FirstOrDefault(finding => finding.InputPath is not null) is { } saved)
                {
                    var patterns = string.Concat(detector.Include.Select(value => $" --include \"{value}\"").Concat(detector.Exclude.Select(value => $" --exclude \"{value}\"")));
                    _output.WriteLine("Reproduce with: dotnet fuzz repro " + GetReproArguments(parseResult, assemblyPath) + patterns + " \"" + saved.InputPath + "\"");
                }
            }

            if (result.HasRaces || result.CrashCount > 0 || (result.HasPublications && parseResult.GetValue(publication)))
                return ExitCrash;

            return result.CommandExitCode ?? ExitSuccess;
        }));

        return command;
    }

    /// <summary>The input files given on the command line, and those of the directories.</summary>
    private static List<string> GetInputFiles(IEnumerable<string> paths)
    {
        var files = new List<string>();
        foreach (var path in paths)
        {
            if (Directory.Exists(path))
            {
                files.AddRange(FuzzProjectLayout.EnumerateInputFiles(path));
            }
            else if (File.Exists(path))
            {
                files.Add(path);
            }
            else
            {
                throw new CliException($"Input '{path}' not found.");
            }
        }

        return files;
    }

    private Command CreatePromoteCommand()
    {
        var input = new Argument<string>("crash") { Description = "The crash input to keep as a regression test (e.g. .fuzz/<target>/crashes/exception-<hash>)." };
        var output = new Option<string?>("--output", "-o") { Description = "The directory of the regressions (default: <project>/Regressions/<target>)." };
        var minimize = new Option<bool>("--minimize") { Description = "Minimize the input first (builds the project, or uses --assembly)." };
        var runs = new Option<long>("--runs") { Description = "Maximum number of executions to minimize.", DefaultValueFactory = _ => 10_000 };
        var command = new Command("promote", "Copy a crash into the regressions of the target, to run it as a test once fixed.");
        AddTargetSourceOptions(command);
        command.Options.Add(_target);
        command.Options.Add(output);
        command.Options.Add(minimize);
        command.Options.Add(runs);
        AddLimitOptions(command);
        command.Arguments.Add(input);

        command.SetAction((parseResult, cancellationToken) => ExecuteAsync(async () =>
        {
            var inputPath = parseResult.GetValue(input)!;
            if (!File.Exists(inputPath))
                throw new CliException($"Input '{inputPath}' not found.");

            var targetName = parseResult.GetValue(_target);
            if (string.IsNullOrEmpty(targetName))
                throw new CliException("--target is required: the regressions are stored by target.");

            // The folder of the target is Type.Method: given by --target Type.Method or Namespace.Type.Method, otherwise
            // (method name, name of the target) the target is looked up in the assembly
            var outputDirectory = parseResult.GetValue(output);
            var shouldMinimize = parseResult.GetValue(minimize);
            string? folderName = null;
            var needsAssembly = shouldMinimize || (outputDirectory is null && (parseResult.GetValue(_assembly) is not null || !FuzzProjectLayout.TryGetTargetFolderName(targetName, out folderName)));
            var assemblyPath = needsAssembly ? await GetAssemblyAsync(parseResult, cancellationToken) : null;
            if (outputDirectory is null && assemblyPath is not null)
            {
                var targets = FuzzTargetLister.List(assemblyPath);
                var target = FuzzProjectLayout.FindTarget(targets, targetName) ?? throw new CliException($"Fuzz target '{targetName}' not found, or ambiguous. Available targets: {string.Join(", ", targets.Select(t => t.FullName))}.");
                folderName = FuzzProjectLayout.GetTargetFolderName(target.FullName);
            }

            var directory = Path.GetFullPath(outputDirectory ?? FuzzProjectLayout.GetRegressionsDirectory(GetProjectDirectory(parseResult), folderName!));
            Directory.CreateDirectory(directory);
            var destination = Path.Combine(directory, Path.GetFileName(inputPath));
            if (string.Equals(Path.GetFullPath(inputPath), destination, StringComparison.OrdinalIgnoreCase))
                throw new CliException("The input is already in the regressions directory.");

            if (shouldMinimize)
            {
                var options = new Engine.Tools.CrashMinimizerOptions
                {
                    TargetAssemblyPath = assemblyPath!,
                    TargetName = targetName,
                    InputPath = inputPath,
                    OutputPath = destination,
                    MaxExecutions = parseResult.GetValue(runs),
                    MaxTime = TimeSpan.FromMinutes(5),
                    Timeout = parseResult.GetValue(_timeout),
                    MemoryLimitMB = parseResult.GetValue(_memoryLimit),
                    MallocLimitMB = parseResult.GetValue(_mallocLimit),
                    StackSizeKB = parseResult.GetValue(_stackSize),
                    Log = _output.WriteLine,
                };

                var result = await Task.Run(() => Engine.Tools.CrashMinimizer.Run(options, cancellationToken), CancellationToken.None);
                _output.WriteLine($"Minimized input: {result.Input.Length} bytes, was {result.OriginalLength}");
            }
            else
            {
                File.Copy(inputPath, destination, overwrite: true);
                if (RaceReport.IsReportFile(inputPath) && File.Exists(inputPath + ".txt"))
                {
                    // It has the seed of the delays, and the other input of the race
                    File.Copy(inputPath + ".txt", destination + ".txt", overwrite: true);
                }
            }

            _output.WriteLine("Promoted: " + destination);
            _output.WriteLine($"Check the fix with: dotnet fuzz repro --target {targetName} --dir \"{directory}\"");
            return ExitSuccess;
        }));

        return command;
    }

    /// <summary>The directory of the fuzzing project: the directory of --project, or the current directory.</summary>
    private string GetProjectDirectory(ParseResult parseResult)
    {
        var project = parseResult.GetValue(_project);
        if (project is null)
            return Environment.CurrentDirectory;

        var path = Path.GetFullPath(project);
        return File.Exists(path) ? Path.GetDirectoryName(path)! : path;
    }

    /// <summary>
    /// The instrumented assemblies are shared by the targets and commands of a project, in its working folder. With
    /// --assembly, nothing is written out of the folders given on the command line: in the output of run (when set),
    /// otherwise in the default working folder for run, and in a temporary folder for the other commands (null).
    /// </summary>
    private string? GetInstrumentationCacheDirectory(ParseResult parseResult, string? outputDirectory)
    {
        if (parseResult.GetValue(_assembly) is null)
            return InstrumentationCache.GetProjectDirectory(GetProjectDirectory(parseResult));

        return outputDirectory is null ? null : Path.Combine(Path.GetFullPath(outputDirectory), InstrumentationCache.FolderName);
    }

    private Command CreateMinimizeCommand()
    {
        var input = new Argument<string>("input") { Description = "The input that makes the target crash." };
        var output = new Option<string?>("--output", "-o") { Description = "Where to write the minimized input (default: <input>.min)." };
        var runs = new Option<long>("--runs") { Description = "Maximum number of executions.", DefaultValueFactory = _ => 10_000 };
        var maxTime = new Option<TimeSpan?>("--max-time") { Description = "Maximum duration (default: 5m).", CustomParser = ValueParsers.ParseDuration };
        var command = new Command("minimize", "Shrink a crashing input while it still produces the same crash.");
        AddTargetSourceOptions(command);
        command.Options.Add(_target);
        command.Options.Add(output);
        command.Options.Add(runs);
        command.Options.Add(maxTime);
        AddLimitOptions(command);
        command.Arguments.Add(input);

        command.SetAction((parseResult, cancellationToken) => ExecuteAsync(async () =>
        {
            var inputPath = parseResult.GetValue(input);
            if (!File.Exists(inputPath))
                throw new CliException($"Input '{inputPath}' not found.");

            var assemblyPath = await GetAssemblyAsync(parseResult, cancellationToken);
            var options = new Engine.Tools.CrashMinimizerOptions
            {
                TargetAssemblyPath = assemblyPath,
                TargetName = parseResult.GetValue(_target),
                InputPath = inputPath,
                OutputPath = parseResult.GetValue(output),
                MaxExecutions = parseResult.GetValue(runs),
                MaxTime = parseResult.GetValue(maxTime) ?? TimeSpan.FromMinutes(5),
                Timeout = parseResult.GetValue(_timeout),
                MemoryLimitMB = parseResult.GetValue(_memoryLimit),
                MallocLimitMB = parseResult.GetValue(_mallocLimit),
                StackSizeKB = parseResult.GetValue(_stackSize),
                Log = _output.WriteLine,
            };

            var result = await Task.Run(() => Engine.Tools.CrashMinimizer.Run(options, cancellationToken), CancellationToken.None);
            _output.WriteLine($"Minimized input: {result.OutputPath} ({result.Input.Length} bytes, was {result.OriginalLength})");
            return ExitSuccess;
        }));

        return command;
    }

    private Command CreateCorpusMinimizeCommand()
    {
        var inputs = new Argument<string[]>("inputs") { Description = "Input files or directories (e.g. corpus directories to merge).", Arity = ArgumentArity.OneOrMore };
        var output = new Option<string>("--output", "-o") { Description = "The directory where the selected inputs are written. It must not be one of the inputs.", Required = true };
        var jobs = new Option<int>("--jobs", "-j") { Description = "Number of agents running the inputs in parallel (default: 0, one per core).", DefaultValueFactory = _ => 0 };
        var command = new Command("cmin", "Select a minimal set of inputs with the same coverage (corpus minimization or merge).");
        AddTargetSourceOptions(command);
        command.Options.Add(_target);
        command.Options.Add(output);
        command.Options.Add(jobs);
        command.Options.Add(_include);
        command.Options.Add(_exclude);
        command.Options.Add(_verbose);
        AddLimitOptions(command);
        command.Arguments.Add(inputs);

        command.SetAction((parseResult, cancellationToken) => ExecuteAsync(async () =>
        {
            var jobCount = parseResult.GetValue(jobs);
            if (jobCount < 0)
                throw new CliException("--jobs must be 0 (one agent per core) or more.");

            var outputDirectory = Path.GetFullPath(parseResult.GetValue(output)!);
            var inputPaths = parseResult.GetValue(inputs) ?? [];
            if (inputPaths.Any(i => string.Equals(Path.GetFullPath(i).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), outputDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)))
                throw new CliException("The output directory must not be one of the inputs.");

            var assemblyPath = await GetAssemblyAsync(parseResult, cancellationToken);
            var options = new Engine.Tools.CorpusMinimizerOptions
            {
                TargetAssemblyPath = assemblyPath,
                TargetName = parseResult.GetValue(_target),
                Inputs = inputPaths,
                OutputDirectory = outputDirectory,
                Jobs = jobCount == 0 ? Environment.ProcessorCount : jobCount,
                Instrumentation = CreateInstrumentationOptions(parseResult, instrumentComparisons: false),
                InstrumentationCacheDirectory = GetInstrumentationCacheDirectory(parseResult, outputDirectory: null),
                Verbose = parseResult.GetValue(_verbose),
                Timeout = parseResult.GetValue(_timeout),
                MemoryLimitMB = parseResult.GetValue(_memoryLimit),
                MallocLimitMB = parseResult.GetValue(_mallocLimit),
                StackSizeKB = parseResult.GetValue(_stackSize),
                Log = _output.WriteLine,
            };

            var result = await Task.Run(() => Engine.Tools.CorpusMinimizer.Run(options, cancellationToken), CancellationToken.None);
            _output.WriteLine($"Selected {result.SelectedFiles.Count} of {result.InputCount} inputs in {outputDirectory}");
            return ExitSuccess;
        }));

        return command;
    }

    private Command CreateCoverageCommand()
    {
        var inputs = new Argument<string[]>("inputs") { Description = "Input files or directories (e.g. the corpus).", Arity = ArgumentArity.OneOrMore };
        var output = new Option<string>("--output", "-o") { Description = "The directory of the report (coverage.txt and coverage.html).", DefaultValueFactory = _ => "fuzz-coverage" };
        var command = new Command("coverage", "Report the code covered by inputs (e.g. the corpus).");
        AddTargetSourceOptions(command);
        command.Options.Add(_target);
        command.Options.Add(output);
        command.Options.Add(_include);
        command.Options.Add(_exclude);
        command.Options.Add(_verbose);
        AddLimitOptions(command);
        command.Arguments.Add(inputs);

        command.SetAction((parseResult, cancellationToken) => ExecuteAsync(async () =>
        {
            var assemblyPath = await GetAssemblyAsync(parseResult, cancellationToken);
            var options = new Engine.Tools.CoverageReporterOptions
            {
                TargetAssemblyPath = assemblyPath,
                TargetName = parseResult.GetValue(_target),
                Inputs = parseResult.GetValue(inputs) ?? [],
                OutputDirectory = parseResult.GetValue(output),
                Instrumentation = CreateInstrumentationOptions(parseResult, instrumentComparisons: false),
                InstrumentationCacheDirectory = GetInstrumentationCacheDirectory(parseResult, outputDirectory: null),
                Verbose = parseResult.GetValue(_verbose),
                Timeout = parseResult.GetValue(_timeout),
                MemoryLimitMB = parseResult.GetValue(_memoryLimit),
                MallocLimitMB = parseResult.GetValue(_mallocLimit),
                StackSizeKB = parseResult.GetValue(_stackSize),
                Log = _output.WriteLine,
            };

            var report = await Task.Run(() => Engine.Tools.CoverageReporter.Run(options, cancellationToken), CancellationToken.None);
            _output.Write(report.ToText());
            return ExitSuccess;
        }));

        return command;
    }

    private InstrumentationOptions CreateInstrumentationOptions(ParseResult parseResult, bool instrumentComparisons)
    {
        var options = new InstrumentationOptions { InstrumentComparisons = instrumentComparisons };
        foreach (var value in parseResult.GetValue(_include) ?? [])
        {
            options.Include.Add(value);
        }

        foreach (var value in parseResult.GetValue(_exclude) ?? [])
        {
            options.Exclude.Add(value);
        }

        return options;
    }

    private Command CreateSelfTestCommand()
    {
        var cases = new Option<string[]>("--case") { Description = "Cases to run (default: all): " + string.Join(", ", SelfTest.Cases.Select(c => c.Name)) + "." };
        var verbose = new Option<bool>("--verbose", "-v") { Description = "Show the output of the fuzzer." };
        var command = new Command("selftest", "Check that crashes (stack overflow, out of memory, hang...) are detected on this machine.");
        command.Options.Add(cases);
        command.Options.Add(verbose);
        command.SetAction((parseResult, cancellationToken) => ExecuteAsync(async () =>
        {
            var selected = new List<SelfTestCase>();
            foreach (var name in parseResult.GetValue(cases) ?? [])
            {
                selected.Add(SelfTest.Cases.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase))
                    ?? throw new CliException($"Unknown case '{name}'. Available cases: {string.Join(", ", SelfTest.Cases.Select(c => c.Name))}."));
            }

            if (selected.Count == 0)
            {
                selected.AddRange(SelfTest.Cases);
            }

            _output.WriteLine("Self-test on " + SelfTest.GetEnvironmentDescription());
            Action<string>? log = parseResult.GetValue(verbose) ? _output.WriteLine : null;
            var results = await Task.Run(() => SelfTest.Run(selected, log: log, cancellationToken: cancellationToken), CancellationToken.None);
            _output.WriteLine();
            _output.Write(SelfTest.FormatTable(results));
            var passed = results.Count(r => r.Passed);
            _output.WriteLine();
            _output.WriteLine($"{passed}/{results.Count} passed");
            return passed == results.Count ? ExitSuccess : ExitCrash;
        }));

        return command;
    }

    private string GetReproArguments(ParseResult parseResult, string assemblyPath)
    {
        var arguments = new List<string>();
        if (parseResult.GetValue(_assembly) is not null)
        {
            arguments.Add("--assembly \"" + assemblyPath + "\"");
        }
        else
        {
            arguments.Add("--project \"" + ProjectBuilder.ResolveProjectFile(parseResult.GetValue(_project) ?? Environment.CurrentDirectory) + "\"");
            if (parseResult.GetValue(_framework) is { } framework)
                arguments.Add("--framework " + framework);
        }

        if (parseResult.GetValue(_target) is { } target)
            arguments.Add("--target " + target);

        return string.Join(' ', arguments);
    }

    private async Task<string> GetAssemblyAsync(ParseResult parseResult, CancellationToken cancellationToken)
    {
        var assembly = parseResult.GetValue(_assembly);
        var project = parseResult.GetValue(_project);
        if (assembly is not null)
        {
            if (project is not null)
                throw new CliException("--project and --assembly can't be used together.");

            var path = Path.GetFullPath(assembly);
            if (!File.Exists(path))
                throw new CliException($"Assembly '{path}' not found.");

            return path;
        }

        return await ProjectBuilder.BuildAsync(
            project ?? Environment.CurrentDirectory,
            parseResult.GetValue(_configuration) ?? "Release",
            parseResult.GetValue(_framework),
            build: !parseResult.GetValue(_noBuild),
            _output,
            cancellationToken);
    }

    private async Task<int> ExecuteAsync(Func<Task<int>> action)
    {
        try
        {
            return await action();
        }
        catch (Exception ex) when (ex is CliException or FuzzTargetException or FileNotFoundException or FormatException or SolverNotAvailableException or FuzzerException)
        {
            _error.WriteLine("error: " + ex.Message);
            return ExitError;
        }
        catch (OperationCanceledException)
        {
            _error.WriteLine("Canceled");
            return ExitError;
        }
        catch (Exception ex)
        {
            // An unexpected error (I/O, access denied...): the exit code must not say that a crash was found
            _error.WriteLine("error: " + ex);
            return ExitError;
        }
    }
}
