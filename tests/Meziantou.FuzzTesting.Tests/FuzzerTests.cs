using System.Globalization;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using Meziantou.FuzzTesting.Core;
using Meziantou.FuzzTesting.Engine;
using Meziantou.FuzzTesting.Engine.Fuzzing;
using Meziantou.FuzzTesting.Instrumentation;
using Meziantou.FuzzTesting.Runtime;
using Samples.Targets;

namespace Meziantou.FuzzTesting.Tests;

public sealed class FuzzerTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("fuzz-fuzzer-").FullName;
    private readonly string _targetPath;
    private readonly List<string> _log = [];

    public FuzzerTests()
    {
        // Copy the samples alone, so only them are instrumented
        var source = typeof(FuzzingTargets).Assembly.Location;
        var targetDirectory = Path.Combine(_directory, "target");
        Directory.CreateDirectory(targetDirectory);
        _targetPath = Path.Combine(targetDirectory, Path.GetFileName(source));
        File.Copy(source, _targetPath);
        File.Copy(Path.ChangeExtension(source, ".pdb"), Path.ChangeExtension(_targetPath, ".pdb"));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private FuzzerOptions CreateOptions(string target, long? maxExecutions = 2_000_000, int seed = 1, bool stopOnFirstCrash = true, string? output = null, bool deterministic = false) => new()
    {
        TargetAssemblyPath = _targetPath,
        TargetName = target,
        OutputDirectory = output ?? Path.Combine(_directory, "output"),
        MaxExecutions = maxExecutions,
        MaxTime = TimeSpan.FromMinutes(3),
        Seed = seed,
        StopOnFirstCrash = stopOnFirstCrash,
        Deterministic = deterministic,
        Log = line =>
        {
            lock (_log)
            {
                _log.Add(line);
                TestContext.Current.TestOutputHelper?.WriteLine(line);
            }
        },
    };

    [Fact]
    public void MagicBytes_IsFound()
    {
        var result = Fuzzer.Run(CreateOptions("FuzzingTargets.MagicBytes"), TestContext.Current.CancellationToken);

        Assert.Equal(FuzzerStopReason.Crash, result.StopReason);
        var crash = Assert.Single(result.Crashes);
        Assert.Equal(CrashKind.Exception, crash.Crash.Kind);
        Assert.Equal("Found FUZZ", crash.Crash.Message);
        Assert.Equal("FUZZ"u8.ToArray(), crash.Input[..4]);
        Assert.True(File.Exists(crash.InputPath));
        Assert.True(File.Exists(crash.ReportPath));
        Assert.True(result.Stats.Edges > 0);
        Assert.True(result.Stats.CorpusCount >= 4, "The corpus must contain the inputs matching F, FU, FUZ");
        Assert.True(File.Exists(Path.Combine(result.OutputDirectory, "fuzzer-stats.json")));
        Assert.Contains(_log, line => line.Contains("NEW", StringComparison.Ordinal) && line.Contains("cov:", StringComparison.Ordinal));
        Assert.Contains(_log, line => line.Contains("INITED", StringComparison.Ordinal));
    }

    [Fact]
    public void ProviderTarget_IsFound_WithItsSeedsAndDictionary()
    {
        var result = Fuzzer.Run(CreateOptions("provided-header"), TestContext.Current.CancellationToken);

        Assert.Equal(FuzzerStopReason.Crash, result.StopReason);
        var crash = Assert.Single(result.Crashes);
        Assert.Equal("Found the admin header", crash.Crash.Message);
        Assert.Equal(1, result.Stats.ManualDictionarySize);
        Assert.Contains(_log, line => line.Contains("INFO: Seeds: seeds of the target", StringComparison.Ordinal) && line.Contains("1 input(s)", StringComparison.Ordinal));

        // The folders are named after the type of the provider and the name of the target
        Assert.Equal("ProviderTargets.provided-header", FuzzProjectLayout.GetTargetFolderName("Samples.Targets.ProviderTargets.provided-header"));
    }

    [Fact]
    public void SeedSourceAndDictionary_AreLoaded()
    {
        var result = Fuzzer.Run(CreateOptions("typed-record"), TestContext.Current.CancellationToken);

        Assert.Equal(FuzzerStopReason.Crash, result.StopReason);
        var crash = Assert.Single(result.Crashes).Crash;
        Assert.Equal("Unpaired surrogate", crash.Message);
        Assert.Equal("Samples.Targets.TypedTargets.ReadRecord", crash.Frames[0]);
        Assert.Contains(_log, line => line.Contains("Max length: 256", StringComparison.Ordinal));
        Assert.Contains(_log, line => line.Contains("INFO: Seeds: seeds of the target", StringComparison.Ordinal) && line.Contains("2 input(s)", StringComparison.Ordinal));
        Assert.Equal(2, result.Stats.ManualDictionarySize);
    }

    [Fact]
    public void SeedSource_OfAnotherType_IsNamedInTheLog()
    {
        var dictionary = Path.Combine(_directory, "tokens.dict");
        File.WriteAllText(dictionary, "\"\\xFF\\xFE\"\n\"from the file\"\n");
        var options = CreateOptions("seed-source");
        options.DictionaryFiles.Add(dictionary);
        var result = Fuzzer.Run(options, TestContext.Current.CancellationToken);

        Assert.Equal("Found the computed seed", Assert.Single(result.Crashes).Crash.Message);
        Assert.Contains(_log, line => line.Contains("the seed Seeds[1] the bug", StringComparison.Ordinal));

        // FF FE, "," and U+D800 from two [FuzzDictionary], and the new token of the file
        Assert.Equal(4, result.Stats.ManualDictionarySize);
    }

    [Fact]
    public void TypedStringParameter_Equations_AreFound_WithConcolicExecution()
    {
        // The byte and the characters of the string parameter are symbolic.
        var result = Fuzzer.Run(CreateConcolicOptions(concolic: true, "typed-equations", maxExecutions: 100_000), TestContext.Current.CancellationToken);
        Assert.Equal(FuzzerStopReason.Crash, result.StopReason);
        Assert.Equal("Solved the equations", Assert.Single(result.Crashes).Crash.Message);
        Assert.True(result.Stats.ConcolicNewInputs >= 1, $"{result.Stats.ConcolicNewInputs} new inputs");
    }

    [Fact]
    public void Equations_AreFound_WhenTwoEdgesShareAnEntryOfTheCoverageMap()
    {
        // The ids of the blocks depend on the MVID of the assembly, so each build has other collisions: search for some
        var original = File.ReadAllBytes(_targetPath);
        var createId = typeof(BranchOutcomeMap).Assembly.GetType("Meziantou.FuzzTesting.Instrumentation.InstrumentationIds", throwOnError: true)!
            .GetMethod("Create", [typeof(Guid), typeof(int), typeof(int), typeof(uint)])!
            .CreateDelegate<Func<Guid, int, int, uint, int>>();
        const uint BlockSalt = 0x9E3779B9;

        Guid mvid;
        int token;
        int codeSize;
        using (var pe = new PEReader(new MemoryStream(original)))
        {
            var reader = pe.GetMetadataReader();
            mvid = reader.GetGuid(reader.GetModuleDefinition().Mvid);
            var method = reader.MethodDefinitions.Single(handle => reader.StringComparer.Equals(reader.GetMethodDefinition(handle).Name, "SolveEquations"));
            token = MetadataTokens.GetToken(method);
            codeSize = pe.GetMethodBody(reader.GetMethodDefinition(method).RelativeVirtualAddress).GetILReader().Length;
        }

        var offsets = Enumerable.Range(0, codeSize).ToDictionary(offset => createId(mvid, token, offset, BlockSalt));
        var branches = new Dictionary<int, BranchBlocks>();
        using (var instrumented = InstrumentationCache.Acquire(Path.Combine(_directory, "instrumented"), _targetPath, new InstrumentationOptions { WriteMap = false, Symbolic = true }, _ => { }))
        {
            foreach (var file in Directory.EnumerateFiles(instrumented.Directory, "*" + BranchOutcomeMap.FileExtension, SearchOption.AllDirectories))
            {
                BranchOutcomeMap.Load(file, branches);
            }
        }

        var edges = branches.Values
            .Where(branch => branch.Blocks.All(offsets.ContainsKey))
            .SelectMany(branch => branch.Blocks.Skip(1).Select(block => (From: offsets[branch.Blocks[0]], To: offsets[block])))
            .Distinct()
            .ToList();
        Assert.NotEmpty(edges);

        // Not every collision hides an outcome: it depends on which of the two edges is covered first
        var random = new Random(1);
        var bytes = new byte[16];
        var hidden = false;
        for (var i = 0; i < 20 && !hidden; i++)
        {
            Guid id;
            do
            {
                random.NextBytes(bytes);
                id = new Guid(bytes);
            }
            while (edges.DistinctBy(edge => (createId(id, token, edge.To, BlockSalt) ^ (createId(id, token, edge.From, BlockSalt) >> 1)) & (FuzzRuntime.DefaultCoverageSize - 1)).Count() == edges.Count);

            var copy = (byte[])original.Clone();
            bytes.CopyTo(copy, copy.AsSpan().IndexOf(mvid.ToByteArray()));
            File.WriteAllBytes(_targetPath, copy);
            _log.Clear();
            var options = CreateConcolicOptions(concolic: true, "typed-equations", maxExecutions: 100_000, output: "output" + i.ToString(CultureInfo.InvariantCulture));
            var result = Fuzzer.Run(options, TestContext.Current.CancellationToken);
            Assert.Equal(FuzzerStopReason.Crash, result.StopReason);
            hidden = _log.Exists(line => line.Contains("INFO: Concolic: ", StringComparison.Ordinal) && !line.Contains(" 0 covered outcome(s) skipped", StringComparison.Ordinal));
        }

        Assert.True(hidden, "No collision hid an outcome");
    }

    [Fact]
    public void ProviderTarget_IgnoredExceptions_AreNotCrashes()
    {
        var result = Fuzzer.Run(CreateOptions("provided-ignored", maxExecutions: 5_000), TestContext.Current.CancellationToken);

        Assert.Equal(FuzzerStopReason.MaxExecutions, result.StopReason);
        Assert.Empty(result.Crashes);
    }

    [Fact]
    public void MagicBytes_IsFound_WithoutBatches()
    {
        var options = CreateOptions("FuzzingTargets.MagicBytes");
        var result = Fuzzer.Run(new FuzzerOptions
        {
            TargetAssemblyPath = options.TargetAssemblyPath,
            TargetName = options.TargetName,
            OutputDirectory = options.OutputDirectory,
            MaxExecutions = options.MaxExecutions,
            MaxTime = options.MaxTime,
            Seed = options.Seed,
            StopOnFirstCrash = true,
            BatchSize = 1,
            Log = options.Log,
        }, TestContext.Current.CancellationToken);

        Assert.Equal(FuzzerStopReason.Crash, result.StopReason);
        Assert.Equal("Found FUZZ", Assert.Single(result.Crashes).Crash.Message);
        Assert.Contains("INFO: Execution: agent process", _log);
    }

    [Fact]
    public void Batches_AreUsedByDefault()
    {
        var result = Fuzzer.Run(CreateOptions("FuzzingTargets.MagicBytes"), TestContext.Current.CancellationToken);
        Assert.Equal(FuzzerStopReason.Crash, result.StopReason);
        Assert.Contains("INFO: Execution: agent process, batches of up to " + Fuzzer.DefaultMaxBatchSize.ToString(System.Globalization.CultureInfo.InvariantCulture) + " inputs", _log);
    }

    [Fact]
    public void MaxExecutions_Stops()
    {
        var result = Fuzzer.Run(CreateOptions("CrashTargets.Ok", maxExecutions: 2000), TestContext.Current.CancellationToken);
        Assert.Equal(FuzzerStopReason.MaxExecutions, result.StopReason);
        Assert.InRange(result.Stats.Executions, 2000, 2010);
        Assert.Empty(result.Crashes);
    }

    [Fact]
    public void Cancellation_Stops()
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(2));
        var result = Fuzzer.Run(CreateOptions("CrashTargets.Ok", maxExecutions: null), cts.Token);
        Assert.Equal(FuzzerStopReason.Canceled, result.StopReason);
    }

    [Fact]
    public void Corpus_IsReusedInNextSession()
    {
        var first = Fuzzer.Run(CreateOptions("FuzzingTargets.Switch", maxExecutions: 3000, stopOnFirstCrash: false), TestContext.Current.CancellationToken);
        Assert.True(first.Stats.CorpusCount > 1);
        var files = Directory.GetFiles(first.CorpusDirectory);
        Assert.Equal(first.Stats.CorpusCount, files.Length);

        _log.Clear();
        using var fuzzer = Fuzzer.Create(CreateOptions("FuzzingTargets.Switch", maxExecutions: files.Length + 10, stopOnFirstCrash: false, seed: 2));
        var second = fuzzer.Run(TestContext.Current.CancellationToken);
        Assert.True(second.Stats.Edges >= first.Stats.Edges, $"The seeds must restore the coverage ({second.Stats.Edges} < {first.Stats.Edges})");
        Assert.Contains(_log, line => line.Contains("Loading " + files.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + " seed", StringComparison.Ordinal));
    }

    [Fact]
    public void SeedDirectories_AreLoaded()
    {
        var seeds = Path.Combine(_directory, "seeds");
        Directory.CreateDirectory(seeds);
        File.WriteAllBytes(Path.Combine(seeds, "seed"), "FUZ!"u8.ToArray());

        var options = CreateOptions("FuzzingTargets.MagicBytes", maxExecutions: 200_000);
        options.SeedDirectories.Add(seeds);
        var result = Fuzzer.Run(options, TestContext.Current.CancellationToken);

        // Starting from "FUZ!", the crash is one byte away
        Assert.Equal(FuzzerStopReason.Crash, result.StopReason);
        Assert.True(result.Stats.Executions < 200_000);
    }

    [Fact]
    public void UnreadableSeeds_AreSkipped()
    {
        // A file locked by another process, like a corpus file being written by another worker of -j
        var seeds = Path.Combine(_directory, "seeds");
        Directory.CreateDirectory(seeds);
        File.WriteAllBytes(Path.Combine(seeds, "locked"), "abc"u8.ToArray());
        File.WriteAllBytes(Path.Combine(seeds, "seed"), "seed"u8.ToArray());
        var corpus = Path.Combine(_directory, "output", "corpus");
        Directory.CreateDirectory(corpus);
        File.WriteAllBytes(Path.Combine(corpus, "being-written"), "xyz"u8.ToArray());

        using var locked = new FileStream(Path.Combine(seeds, "locked"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using var beingWritten = new FileStream(Path.Combine(corpus, "being-written"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var options = CreateOptions("FuzzingTargets.MagicBytes", maxExecutions: 100);
        options.SeedDirectories.Add(seeds);
        var result = Fuzzer.Run(options, TestContext.Current.CancellationToken);

        Assert.True(result.Stats.Executions > 0);
        Assert.Contains(_log, line => line.Contains("INFO: Loading 3 seed input(s)", StringComparison.Ordinal));
        Assert.Single(_log, line => line.StartsWith("WARNING: Can't read the seed", StringComparison.Ordinal) && line.Contains("locked", StringComparison.Ordinal));
        Assert.DoesNotContain(_log, line => line.Contains("being-written", StringComparison.Ordinal));
    }

    [Fact]
    public void UnreadableCorpusFile_IsSkippedBySync()
    {
        // A file of the shared corpus that can't be opened (access denied, or deletion pending on Windows) must not
        // stop the worker
        if (OperatingSystem.IsWindows() || Environment.UserName == "root")
        {
            Assert.Skip("Needs Unix file permissions");
            return;
        }

        var corpus = Path.Combine(_directory, "output", "corpus");
        Directory.CreateDirectory(corpus);
        var path = Path.Combine(corpus, "unreadable");
        File.WriteAllBytes(path, [1, 2, 3]);
        File.SetUnixFileMode(path, UnixFileMode.None);

        var template = CreateOptions("CrashTargets.Ok");
        var options = new FuzzerOptions
        {
            TargetAssemblyPath = template.TargetAssemblyPath,
            TargetName = template.TargetName,
            OutputDirectory = template.OutputDirectory,
            MaxTime = TimeSpan.FromSeconds(1),
            UseCmpLog = false,
            UseSolver = false,
            Jobs = 2,
            CorpusSyncInterval = TimeSpan.FromMilliseconds(100),
            Log = template.Log,
        };

        using var fuzzer = Fuzzer.Create(options);
        var result = fuzzer.Run(TestContext.Current.CancellationToken);
        Assert.Equal(FuzzerStopReason.MaxTime, result.StopReason);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    [Fact]
    public async Task LockedCorpusFile_IsLoadedBySync()
    {
        // Another worker of -j is still writing a corpus file when this worker starts: the next SYNC loads it. The input
        // solves NestedInts, which random mutations don't find without the comparison log.
        var corpus = Path.Combine(_directory, "output", "corpus");
        Directory.CreateDirectory(corpus);
        var path = Path.Combine(corpus, "being-written");
        File.WriteAllBytes(path, [.. BitConverter.GetBytes(unchecked((int)0xDEADBEEF)), .. BitConverter.GetBytes(1337), .. BitConverter.GetBytes(-42L)]);

        var template = CreateOptions("FuzzingTargets.NestedInts");
        var options = new FuzzerOptions
        {
            TargetAssemblyPath = template.TargetAssemblyPath,
            TargetName = template.TargetName,
            OutputDirectory = template.OutputDirectory,
            MaxTime = TimeSpan.FromSeconds(30),
            StopOnFirstCrash = true,
            UseCmpLog = false,
            UseSolver = false,
            Jobs = 2,
            CorpusSyncInterval = TimeSpan.FromMilliseconds(100),
            Log = template.Log,
        };

        FuzzerResult result;
        using (var fuzzer = Fuzzer.Create(options))
        {
            Task<FuzzerResult> run;
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                run = Task.Factory.StartNew(() => fuzzer.Run(TestContext.Current.CancellationToken), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                // Release the file once the seeds are loaded
                var stopwatch = System.Diagnostics.Stopwatch.StartNew();
                while (!HasLogLine("\tINITED ") && !run.IsCompleted && stopwatch.Elapsed < TimeSpan.FromSeconds(30))
                {
                    await Task.Delay(20, TestContext.Current.CancellationToken);
                }

                Assert.True(HasLogLine("\tINITED "), "The seeds were not loaded while the file was locked");
                Assert.False(run.IsCompleted);
            }

            result = await run;
        }

        Assert.Equal(FuzzerStopReason.Crash, result.StopReason);

        bool HasLogLine(string value)
        {
            lock (_log)
            {
                return _log.Exists(line => line.Contains(value, StringComparison.Ordinal));
            }
        }
    }

    [Fact]
    public void Dictionary_IsUsed()
    {
        var dictionaryPath = Path.Combine(_directory, "fuzz.dict");
        File.WriteAllText(dictionaryPath, "# Magic value\nmagic=\"FUZZ\"\nother=\"\\x00\\x01\"\n");

        // Without the dictionary, the 4 bytes must be found one by one
        var options = CreateOptions("FuzzingTargets.MagicBytes", maxExecutions: 20_000);
        options.DictionaryFiles.Add(dictionaryPath);
        var result = Fuzzer.Run(options, TestContext.Current.CancellationToken);
        Assert.Equal(FuzzerStopReason.Crash, result.StopReason);
        Assert.Equal(2, result.Stats.ManualDictionarySize);
    }

    [Fact]
    public void Crashes_AreDeduplicated_AndFuzzingContinues()
    {
        var result = Fuzzer.Run(CreateOptions("CrashTargets.ThrowIfStartsWithX", maxExecutions: 20_000, stopOnFirstCrash: false), TestContext.Current.CancellationToken);
        Assert.Equal(FuzzerStopReason.MaxExecutions, result.StopReason);
        Assert.Single(result.Crashes);
        Assert.True(result.Stats.TotalCrashes > 1, "The crash should be hit several times");
        Assert.Single(Directory.GetFiles(result.CrashDirectory, "exception-*.txt"));
    }

    [Fact]
    public void Literals_OfTheInstrumentedAssemblies_AreInTheDictionary()
    {
        var options = CreateOptions("CrashTargets.Ok", maxExecutions: 10);
        options = new FuzzerOptions
        {
            TargetAssemblyPath = options.TargetAssemblyPath,
            TargetName = options.TargetName,
            OutputDirectory = options.OutputDirectory,
            MaxExecutions = options.MaxExecutions,
            UseLiteralDictionary = true,
            Log = options.Log,
        };

        var result = Fuzzer.Run(options, TestContext.Current.CancellationToken);
        Assert.True(result.Stats.LiteralDictionarySize > 0);
    }

    [Fact]
    public void Literals_AreOptIn()
    {
        var result = Fuzzer.Run(CreateOptions("CrashTargets.Ok", maxExecutions: 10), TestContext.Current.CancellationToken);
        Assert.Equal(0, result.Stats.LiteralDictionarySize);
    }

    [Fact]
    public void Crash_MissingAssembly_ExplainsTheOutputFolder()
    {
        var result = Fuzzer.Run(CreateOptions("CrashTargets.MissingDependency", maxExecutions: 10), TestContext.Current.CancellationToken);
        Assert.Single(result.Crashes);
        Assert.Contains(_log, line => line.Contains("can't load an assembly it depends on", StringComparison.Ordinal) && line.Contains("CopyLocalLockFileAssemblies", StringComparison.Ordinal));
    }

    [Fact]
    public void Crash_ProcessDeath_IsSavedAndFuzzingContinues()
    {
        var result = Fuzzer.Run(CreateOptions("CrashTargets.StackOverflow", maxExecutions: 5, stopOnFirstCrash: false), TestContext.Current.CancellationToken);
        var crash = Assert.Single(result.Crashes);
        Assert.Equal(CrashKind.StackOverflow, crash.Crash.Kind);
        Assert.True(result.Stats.TotalCrashes >= 2);
        Assert.True(result.Stats.AgentStarts >= 2);
    }

    [Fact]
    public void NotInstrumented_Warns()
    {
        var options = CreateOptions("CrashTargets.Ok", maxExecutions: 10);
        options = new FuzzerOptions
        {
            TargetAssemblyPath = options.TargetAssemblyPath,
            TargetName = options.TargetName,
            OutputDirectory = options.OutputDirectory,
            MaxExecutions = 10,
            Instrument = false,
            Log = options.Log,
        };

        Fuzzer.Run(options, TestContext.Current.CancellationToken);
        Assert.Contains(_log, line => line.Contains("no coverage", StringComparison.Ordinal));
    }

    [Fact]
    public void NestedInts_IsFound_WithInputToState()
    {
        var result = Fuzzer.Run(CreateOptions("FuzzingTargets.NestedInts", maxExecutions: 100_000), TestContext.Current.CancellationToken);
        Assert.Equal(FuzzerStopReason.Crash, result.StopReason);
        Assert.Equal("Found the magic integers", Assert.Single(result.Crashes).Crash.Message);
        Assert.True(result.Stats.InputToStateNewInputs >= 2);
        Assert.Contains(_log, line => line.Contains("MS: I2S", StringComparison.Ordinal));
    }

    [Fact]
    public void NestedInts_IsNotFound_WithoutCmpLog()
    {
        var options = CreateOptions("FuzzingTargets.NestedInts", maxExecutions: 50_000);
        options = new FuzzerOptions
        {
            TargetAssemblyPath = options.TargetAssemblyPath,
            TargetName = options.TargetName,
            OutputDirectory = options.OutputDirectory,
            MaxExecutions = options.MaxExecutions,
            Seed = 1,
            StopOnFirstCrash = true,
            UseCmpLog = false,
            Instrumentation = new Instrumentation.InstrumentationOptions { InstrumentComparisons = false },
            Log = options.Log,
        };

        var result = Fuzzer.Run(options, TestContext.Current.CancellationToken);
        Assert.Equal(FuzzerStopReason.MaxExecutions, result.StopReason);
        Assert.Equal(0, result.Stats.CmpDictionarySize);
    }

    [Fact]
    public void StringParser_IsFound_WithStringComparisons()
    {
        var result = Fuzzer.Run(CreateOptions("FuzzingTargets.StringParser", maxExecutions: 200_000), TestContext.Current.CancellationToken);
        Assert.Equal(FuzzerStopReason.Crash, result.StopReason);
        var crash = Assert.Single(result.Crashes);
        Assert.Equal("Found the admin command", crash.Crash.Message);
        Assert.True(result.Stats.CmpDictionarySize > 0);
    }

    [Theory]
    [InlineData("RegexTargets.OrderId", "Found the order id")]
    [InlineData("RegexTargets.Version", "Found the version")]
    [InlineData("RegexTargets.LongHeader", "Found the header")]
    public void RegexTarget_IsFound_WithRegexHooks(string target, string message)
    {
        var result = Fuzzer.Run(CreateOptions(target, maxExecutions: 200_000), TestContext.Current.CancellationToken);
        Assert.Equal(FuzzerStopReason.Crash, result.StopReason);
        Assert.Equal(message, Assert.Single(result.Crashes).Crash.Message);

        // Random mutations don't find it in 100,000 executions (RegexTarget_IsNotFound_WithoutCmpLog)
        Assert.True(result.Stats.Executions < 20_000, result.Stats.Executions.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("LookupTargets.Command", "Found the shutdown command")]
    [InlineData("LookupTargets.Date", "Found the date")]
    public void LookupTarget_IsFound_WithLookupHooks(string target, string message)
    {
        var result = Fuzzer.Run(CreateOptions(target, maxExecutions: 200_000), TestContext.Current.CancellationToken);
        Assert.Equal(FuzzerStopReason.Crash, result.StopReason);
        Assert.Equal(message, Assert.Single(result.Crashes).Crash.Message);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(Fuzzer.DefaultMaxBatchSize)]
    public void InputToState_IsFound_WithAndWithoutBatches(int batchSize)
    {
        // The input-to-state candidates run in batches when the agent supports them
        var options = CreateOptions("LookupTargets.Command", maxExecutions: 200_000);
        var result = Fuzzer.Run(new FuzzerOptions
        {
            TargetAssemblyPath = options.TargetAssemblyPath,
            TargetName = options.TargetName,
            OutputDirectory = options.OutputDirectory,
            MaxExecutions = options.MaxExecutions,
            Seed = 1,
            StopOnFirstCrash = true,
            BatchSize = batchSize,
            Log = options.Log,
        }, TestContext.Current.CancellationToken);

        Assert.Equal(FuzzerStopReason.Crash, result.StopReason);
        Assert.Equal("Found the shutdown command", Assert.Single(result.Crashes).Crash.Message);
        Assert.True(result.Stats.InputToStateExecutions > 0);
        Assert.True(result.Stats.InputToStateExecutions <= result.Stats.Executions);
    }

    [Fact]
    public void MaxExecutions_Stops_DuringInputToState()
    {
        var result = Fuzzer.Run(CreateOptions("LookupTargets.Command", maxExecutions: 5000, stopOnFirstCrash: false), TestContext.Current.CancellationToken);
        Assert.True(result.Stats.InputToStateExecutions > 0);
        Assert.InRange(result.Stats.Executions, 5000, 5010);
    }

    [Theory]
    [InlineData("LookupTargets.Command", false)]
    [InlineData("LookupTargets.Date", false)]
    [InlineData("LookupTargets.JsonProperty", true)]
    public void LookupTarget_IsNotFound_WithoutCmpLog(string target, bool jsonSeed)
    {
        var options = CreateOptions(target, maxExecutions: 100_000);
        options = new FuzzerOptions
        {
            TargetAssemblyPath = options.TargetAssemblyPath,
            TargetName = options.TargetName,
            OutputDirectory = options.OutputDirectory,
            MaxExecutions = options.MaxExecutions,
            Seed = 1,
            StopOnFirstCrash = true,
            UseCmpLog = false,
            Instrumentation = new Instrumentation.InstrumentationOptions { InstrumentComparisons = false },
            Log = options.Log,
        };

        if (jsonSeed)
        {
            options.SeedDirectories.Add(CreateJsonSeed());
        }

        var result = Fuzzer.Run(options, TestContext.Current.CancellationToken);
        Assert.Equal(FuzzerStopReason.MaxExecutions, result.StopReason);
    }

    [Fact]
    public void StateMachine_IsFound_WithTheStateTransitions()
    {
        // Every step of the session runs the same code: only the transitions of the enum state show the progress.
        // Deterministic: the run depends on the speed and the load of the machine otherwise. It still depends on the bytes of
        // the sample assembly (see SectionSettings_IsFound_ByJoiningEntries): 6 seeds found it in 60,000 to 240,000 executions.
        var options = CreateOptions("LookupTargets.Session", maxExecutions: 1_000_000);
        var result = Fuzzer.Run(new FuzzerOptions
        {
            TargetAssemblyPath = options.TargetAssemblyPath,
            TargetName = options.TargetName,
            OutputDirectory = options.OutputDirectory,
            MaxExecutions = options.MaxExecutions,
            Seed = options.Seed,
            StopOnFirstCrash = true,
            Deterministic = true,
            Log = options.Log,
        }, TestContext.Current.CancellationToken);
        Assert.Equal(FuzzerStopReason.Crash, result.StopReason);
        Assert.Equal("Found the session", Assert.Single(result.Crashes).Crash.Message);
        Assert.True(result.Stats.ExtraFeatures >= 6, $"{result.Stats.ExtraFeatures} extra features");
    }

    [Fact]
    public void StateMachine_IsNotFound_WithoutTheStateTransitions()
    {
        var options = CreateOptions("LookupTargets.Session", maxExecutions: 300_000);
        options = new FuzzerOptions
        {
            TargetAssemblyPath = options.TargetAssemblyPath,
            TargetName = options.TargetName,
            OutputDirectory = options.OutputDirectory,
            MaxExecutions = options.MaxExecutions,
            Seed = 1,
            StopOnFirstCrash = true,
            Instrumentation = new Instrumentation.InstrumentationOptions { InstrumentStates = false },

            // Without concolic execution: it is about the coverage of the mutations
            AutoConcolic = false,
            Log = options.Log,
        };

        var result = Fuzzer.Run(options, TestContext.Current.CancellationToken);
        Assert.Equal(FuzzerStopReason.MaxExecutions, result.StopReason);
        Assert.Equal(0, result.Stats.ExtraFeatures);
    }

    [Fact]
    public void LookupTarget_IsFound_WithTheLiteralsOnly()
    {
        // The keywords of the hash table are literals of the target assembly: the dictionary finds them without the comparison hooks
        var options = CreateOptions("LookupTargets.Command", maxExecutions: 100_000);
        options = new FuzzerOptions
        {
            TargetAssemblyPath = options.TargetAssemblyPath,
            TargetName = options.TargetName,
            OutputDirectory = options.OutputDirectory,
            MaxExecutions = options.MaxExecutions,
            Seed = 1,
            StopOnFirstCrash = true,
            UseCmpLog = false,
            UseLiteralDictionary = true,
            Instrumentation = new Instrumentation.InstrumentationOptions { InstrumentComparisons = false },
            Log = options.Log,
        };

        var result = Fuzzer.Run(options, TestContext.Current.CancellationToken);
        Assert.Equal(FuzzerStopReason.Crash, result.StopReason);
    }

    [Fact]
    public void JsonProperty_IsFound_FromAJsonSeed()
    {
        // The reader is not instrumented: coverage can't build a JSON document from nothing, a seed gives the structure
        var options = CreateOptions("LookupTargets.JsonProperty", maxExecutions: 200_000);
        options.SeedDirectories.Add(CreateJsonSeed());
        var result = Fuzzer.Run(options, TestContext.Current.CancellationToken);
        Assert.Equal(FuzzerStopReason.Crash, result.StopReason);
        Assert.Equal("Found the timeout property", Assert.Single(result.Crashes).Crash.Message);
    }

    private string CreateJsonSeed()
    {
        var seeds = Path.Combine(_directory, "json-seeds");
        Directory.CreateDirectory(seeds);
        File.WriteAllBytes(Path.Combine(seeds, "seed"), "{\"retries\":3}"u8.ToArray());
        return seeds;
    }

    [Fact]
    public void RegexTarget_IsNotFound_WithoutCmpLog()
    {
        var options = CreateOptions("RegexTargets.OrderId", maxExecutions: 100_000);
        options = new FuzzerOptions
        {
            TargetAssemblyPath = options.TargetAssemblyPath,
            TargetName = options.TargetName,
            OutputDirectory = options.OutputDirectory,
            MaxExecutions = options.MaxExecutions,
            Seed = 1,
            StopOnFirstCrash = true,
            UseCmpLog = false,
            Instrumentation = new Instrumentation.InstrumentationOptions { InstrumentComparisons = false },
            Log = options.Log,
        };

        var result = Fuzzer.Run(options, TestContext.Current.CancellationToken);
        Assert.Equal(FuzzerStopReason.MaxExecutions, result.StopReason);
    }

    [Fact]
    public void LengthControl_DoesNotResetTheExecutionsSinceLastNewCoverage()
    {
        // Ok has one block: no new coverage after the first inputs, while the maximum length keeps growing
        var result = Fuzzer.Run(CreateOptions("CrashTargets.Ok", maxExecutions: 5000), TestContext.Current.CancellationToken);
        Assert.Equal(FuzzerStopReason.MaxExecutions, result.StopReason);
        Assert.True(result.Stats.ExecutionsSinceLastNewCoverage > result.Stats.Executions / 2, $"{result.Stats.ExecutionsSinceLastNewCoverage} / {result.Stats.Executions}");
    }

    [Fact]
    public void CrashWhenANewInputRunsAgain_IsSaved()
    {
        // A new corpus input runs a second time to record its structure: a crash there (flaky, or a timeout because
        // the tracking is slower) is a crash of the input
        var seeds = Path.Combine(_directory, "seeds");
        Directory.CreateDirectory(seeds);
        File.WriteAllText(Path.Combine(seeds, "seed"), "abc");
        var options = CreateOptions("CrashTargets.CrashOnSecondRun", maxExecutions: 2);
        options.SeedDirectories.Add(seeds);

        var result = Fuzzer.Run(options, TestContext.Current.CancellationToken);
        Assert.Equal(FuzzerStopReason.Crash, result.StopReason);
        var crash = Assert.Single(result.Crashes);
        Assert.Equal("Second run of the same input", crash.Crash.Message);
        Assert.Equal("abc"u8.ToArray(), crash.Input);
        Assert.Equal("abc"u8.ToArray(), File.ReadAllBytes(crash.InputPath));
    }

    [Fact]
    public void CrashFromPreviousRun_IsReportedAndStops()
    {
        var first = Fuzzer.Run(CreateOptions("FuzzingTargets.MagicBytes", maxExecutions: 20_000), TestContext.Current.CancellationToken);
        var crash = Assert.Single(first.Crashes);
        Assert.False(crash.IsFromPreviousRun);

        // The bug is not fixed: the next run on the same output finds the crash again (here, from a seed)
        var options = CreateOptions("FuzzingTargets.MagicBytes", maxExecutions: 20_000);
        var seeds = Path.Combine(_directory, "seeds");
        Directory.CreateDirectory(seeds);
        File.WriteAllBytes(Path.Combine(seeds, "crash"), crash.Input);
        options.SeedDirectories.Add(seeds);
        var second = Fuzzer.Run(options, TestContext.Current.CancellationToken);

        Assert.Equal(FuzzerStopReason.Crash, second.StopReason);
        var again = Assert.Single(second.Crashes);
        Assert.True(again.IsFromPreviousRun);
        Assert.Equal(crash.InputPath, again.InputPath);
        Assert.Equal(crash.Input, File.ReadAllBytes(crash.InputPath));
        Assert.Contains(_log, line => line.Contains("INFO: Crash already saved by a previous run to " + crash.InputPath, StringComparison.Ordinal));
        Assert.Contains("INFO: The crashing input is the seed " + Path.Combine(seeds, "crash") + ". Fix the bug, remove the seed, or use --keep-going to keep fuzzing after a crash.", _log);
    }

    [Fact]
    public void MagicBytes_IsFoundFaster_WithCmpLog()
    {
        var result = Fuzzer.Run(CreateOptions("FuzzingTargets.MagicBytes", maxExecutions: 20_000), TestContext.Current.CancellationToken);
        Assert.Equal(FuzzerStopReason.Crash, result.StopReason);
    }

    [Fact]
    public void Arithmetic_IsFound_WithSolver()
    {
        // Deterministic: the fuzzer waits for the solver, which runs in the background otherwise
        var result = Fuzzer.Run(CreateOptions("FuzzingTargets.Arithmetic", maxExecutions: ArithmeticBudget, deterministic: true), TestContext.Current.CancellationToken);
        Assert.Equal(FuzzerStopReason.Crash, result.StopReason);
        Assert.Equal("Found the arithmetic solution", Assert.Single(result.Crashes).Crash.Message);
        Assert.True(result.Stats.SolverSuccesses >= 1);
        Assert.True(result.Stats.Executions < 10_000, $"Found in {result.Stats.Executions} executions");
        Assert.Contains(_log, line => line.Contains("MS: SOLVE", StringComparison.Ordinal));
        Assert.Contains(_log, line => line.Contains("INFO: Solver: ", StringComparison.Ordinal));
    }

    [Fact]
    public void AffineBytes_IsFound_WithSolver_OnSpanTarget()
    {
        // The comparisons of a ReadOnlySpan<byte> target are solved on the bytes of the span
        var result = Fuzzer.Run(CreateOptions("FuzzingTargets.AffineBytes", maxExecutions: 200_000, deterministic: true), TestContext.Current.CancellationToken);
        Assert.Equal(FuzzerStopReason.Crash, result.StopReason);
        Assert.Equal("Found the affine bytes", Assert.Single(result.Crashes).Crash.Message);
        Assert.True(result.Stats.SolverSuccesses >= 1, $"{result.Stats.SolverSuccesses} solver successes");
        Assert.True(result.Stats.SolverAnalyses >= result.Stats.SolverAttempts);
        Assert.Contains(_log, line => line.StartsWith("INFO: Solver: ", StringComparison.Ordinal) && line.Contains(" stuck comparison(s) analyzed, ", StringComparison.Ordinal));
    }

    [Fact]
    public void Arithmetic_IsNotFound_WithoutSolver()
    {
        var options = CreateOptions("FuzzingTargets.Arithmetic", maxExecutions: ArithmeticBudget);
        options = new FuzzerOptions
        {
            TargetAssemblyPath = options.TargetAssemblyPath,
            TargetName = options.TargetName,
            OutputDirectory = options.OutputDirectory,
            MaxExecutions = options.MaxExecutions,
            Seed = 1,
            StopOnFirstCrash = true,
            UseSolver = false,
            Log = options.Log,
        };

        var result = Fuzzer.Run(options, TestContext.Current.CancellationToken);
        Assert.Equal(FuzzerStopReason.MaxExecutions, result.StopReason);
        Assert.Equal(0, result.Stats.SolverAttempts);
        Assert.Contains(_log, line => line.Contains("INFO: Solver: disabled", StringComparison.Ordinal));
    }

    [Fact]
    public void Z3Solver_Unavailable_Throws()
    {
        Assert.SkipWhen(Solver.Z3Solver.IsAvailable(out _), "Z3 is available on this machine");
        var options = new FuzzerOptions { TargetAssemblyPath = _targetPath, Solver = Solver.SolverKind.Z3 };
        var exception = Assert.Throws<Solver.SolverNotAvailableException>(() => Fuzzer.Create(options));
        Assert.StartsWith("Z3 is not available: ", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void LinearSystem_IsFound_WithSolverAndPathPrefix()
    {
        var result = Fuzzer.Run(CreateOptions("FuzzingTargets.LinearSystem", maxExecutions: ArithmeticBudget, deterministic: true), TestContext.Current.CancellationToken);
        Assert.Equal(FuzzerStopReason.Crash, result.StopReason);
        Assert.Equal("Found the linear system solution", Assert.Single(result.Crashes).Crash.Message);
        Assert.True(result.Stats.SolverSuccesses >= 2, $"Both comparisons are solved ({result.Stats.SolverSuccesses} successes)");
    }

    private const long ArithmeticBudget = 30_000;

    private const long ConcolicBudget = 20_000;

    private FuzzerOptions CreateConcolicOptions(bool concolic, string targetName = "FuzzingTargets.CoupledEquations", long maxExecutions = ConcolicBudget, string output = "output") => new()
    {
        TargetAssemblyPath = _targetPath,
        TargetName = targetName,
        OutputDirectory = Path.Combine(_directory, output),
        MaxExecutions = maxExecutions,
        MaxTime = TimeSpan.FromMinutes(3),
        Seed = 1,
        StopOnFirstCrash = true,
        Concolic = concolic,

        // Otherwise, the solvers run in the background: on a slow machine, the budget ends before their results arrive
        Deterministic = true,
        Log = line =>
        {
            lock (_log)
            {
                _log.Add(line);
                TestContext.Current.TestOutputHelper?.WriteLine(line);
            }
        },
    };

    [Fact]
    public void CoupledEquations_IsFound_WithConcolicExecution()
    {
        var result = Fuzzer.Run(CreateConcolicOptions(concolic: true), TestContext.Current.CancellationToken);
        Assert.Equal(FuzzerStopReason.Crash, result.StopReason);
        Assert.Equal("Found the coupled equations solution", Assert.Single(result.Crashes).Crash.Message);
        Assert.True(result.Stats.ConcolicTraces >= 1, $"{result.Stats.ConcolicTraces} traces");
        Assert.True(result.Stats.ConcolicSolved >= 1, $"{result.Stats.ConcolicSolved} solved");
        Assert.True(result.Stats.ConcolicNewInputs >= 1, $"{result.Stats.ConcolicNewInputs} new inputs");
        Assert.True(result.Stats.Executions < 5_000, $"Found in {result.Stats.Executions} executions");
        Assert.Contains(_log, line => line.Contains("INFO: Concolic execution: enabled", StringComparison.Ordinal));

        // The coverage and concolic instrumentations are two snapshots of the cache
        var snapshots = Directory.GetDirectories(Path.Combine(_directory, "output", ".instrumented"));
        Assert.Equal(2, snapshots.Length);
        Assert.All(snapshots, snapshot => Assert.True(File.Exists(Path.Combine(snapshot, Path.GetFileName(_targetPath)))));
    }

    [Fact]
    public void Checksum_IsFound_ByRepairingTheChecksum()
    {
        // Input-to-state writes "BUG" in the payload, then a second replacement writes the hash the target computed over it.
        // Deterministic: without it, the batches and the budgets of the stages depend on the speed of the machine. The
        // chains miss the bug on about 3 seeds in 10, and which ones depends on the build of the target (the ids of the
        // comparisons come from its MVID): any change of the samples can make a given seed miss it.
        const int MaxSeeds = 8;
        var options = CreateOptions("MutatorTargets.RepairableChecksum", maxExecutions: 200_000);
        FuzzerResult? result = null;
        for (var seed = 1; seed <= MaxSeeds && result?.StopReason != FuzzerStopReason.Crash; seed++)
        {
            result = Fuzzer.Run(
                new FuzzerOptions
                {
                    TargetAssemblyPath = options.TargetAssemblyPath,
                    TargetName = options.TargetName,
                    OutputDirectory = Path.Combine(_directory, "output", seed.ToString(CultureInfo.InvariantCulture)),
                    MaxExecutions = options.MaxExecutions,
                    Seed = seed,
                    StopOnFirstCrash = true,
                    AutoConcolic = false,
                    Deterministic = true,
                    Log = options.Log,
                },
                TestContext.Current.CancellationToken);
        }

        Assert.NotNull(result);
        Assert.Equal(FuzzerStopReason.Crash, result.StopReason);
        Assert.Equal("Found the bug behind the checksum", Assert.Single(result.Crashes).Crash.Message);
    }

    [Fact]
    public void Deterministic_RunsTheSameInputs()
    {
        // Input-to-state, its chained replacements, the joins of entries and the solver all run, budgeted in executions
        FuzzerResult Run(string output)
        {
            var options = CreateOptions("FuzzingTargets.SectionSettings", maxExecutions: 30_000, seed: 3, stopOnFirstCrash: false, output: output);
            return Fuzzer.Run(new FuzzerOptions
            {
                TargetAssemblyPath = options.TargetAssemblyPath,
                TargetName = options.TargetName,
                OutputDirectory = options.OutputDirectory,
                MaxExecutions = options.MaxExecutions,
                Seed = options.Seed,
                StopOnFirstCrash = false,
                Deterministic = true,
                Log = options.Log,
            }, TestContext.Current.CancellationToken);
        }

        var first = Run(Path.Combine(_directory, "first"));
        var second = Run(Path.Combine(_directory, "second"));
        Assert.Equal(GetCorpus("first"), GetCorpus("second"));
        Assert.Equal(first.Stats.InputToStateExecutions, second.Stats.InputToStateExecutions);
        Assert.Equal(first.Stats.SpliceExecutions, second.Stats.SpliceExecutions);
        Assert.Equal(first.Stats.CorpusSize, second.Stats.CorpusSize);

        string[] GetCorpus(string name) => [.. Directory.GetFiles(Path.Combine(_directory, name, "corpus")).Select(Path.GetFileName).Order(StringComparer.Ordinal)!];
    }

    [Fact]
    public void State_IsSaved_AndLoadedByTheNextRun()
    {
        // The comparisons of the target fill the comparison dictionary
        var first = Fuzzer.Run(CreateOptions("FuzzingTargets.SectionSettings", maxExecutions: 20_000, stopOnFirstCrash: false), TestContext.Current.CancellationToken);
        var statePath = Path.Combine(first.OutputDirectory, FuzzerState.FileName);
        var saved = FuzzerState.Load(statePath, "Samples.Targets.FuzzingTargets.SectionSettings", out _);
        Assert.NotNull(saved);
        Assert.Equal(first.Stats.CurrentMaxLength, saved.CurrentMaxLength);
        Assert.NotEmpty(saved.CmpDictionary);

        // A length larger than the corpus inputs, as after a long run on a slow target
        saved.CurrentMaxLength = 777;
        saved.Save(statePath);
        lock (_log)
        {
            _log.Clear();
        }

        var second = Fuzzer.Run(CreateOptions("FuzzingTargets.SectionSettings", maxExecutions: 1_000, stopOnFirstCrash: false), TestContext.Current.CancellationToken);

        Assert.Contains(string.Create(CultureInfo.InvariantCulture, $"INFO: State: {statePath} (lim: 777, {saved.CmpDictionary.Count} comparison word(s), {saved.AutoDictionary.Count} auto dictionary word(s))"), _log);
        Assert.Contains(_log, line => line.Contains("\tINITED ", StringComparison.Ordinal) && line.Contains(" lim: 777 ", StringComparison.Ordinal));
        Assert.True(second.Stats.CmpDictionarySize >= saved.CmpDictionary.Count);
        Assert.True(second.Stats.CurrentMaxLength >= 777);
    }

    [Fact]
    public void State_OfTheWorkers_IsMerged()
    {
        var template = CreateOptions("FuzzingTargets.SectionSettings");
        var result = Fuzzer.Run(new FuzzerOptions
        {
            TargetAssemblyPath = template.TargetAssemblyPath,
            TargetName = template.TargetName,
            OutputDirectory = template.OutputDirectory,
            MaxExecutions = 20_000,
            MaxTime = template.MaxTime,
            Seed = 1,
            StopOnFirstCrash = false,
            Jobs = 2,
            Log = template.Log,
        }, TestContext.Current.CancellationToken);

        var saved = FuzzerState.Load(Path.Combine(result.OutputDirectory, FuzzerState.FileName), "Samples.Targets.FuzzingTargets.SectionSettings", out _);
        Assert.NotNull(saved);
        Assert.Equal(result.Stats.CurrentMaxLength, saved.CurrentMaxLength);
        Assert.NotEmpty(saved.CmpDictionary);

        // Both workers loaded the state of no previous run
        Assert.Equal(2, _log.Count(line => line.EndsWith(FuzzerState.FileName + " (not found)", StringComparison.Ordinal)));
    }

    [Fact]
    public void Deterministic_IsNotSupportedWithJobs()
    {
        var options = CreateOptions("FuzzingTargets.MagicBytes");
        Assert.Throws<ArgumentException>(() => Fuzzer.Run(new FuzzerOptions
        {
            TargetAssemblyPath = options.TargetAssemblyPath,
            TargetName = options.TargetName,
            OutputDirectory = options.OutputDirectory,
            Jobs = 2,
            Deterministic = true,
        }, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void CoupledEquations_IsFound_WhenTheCoverageStalls()
    {
        // Concolic execution starts by itself once no new coverage was found for as many executions as it took to find the
        // last one (20,000 at least): long before 200,000 executions on this small target
        var options = CreateConcolicOptions(concolic: false);
        options = new FuzzerOptions
        {
            TargetAssemblyPath = options.TargetAssemblyPath,
            TargetName = options.TargetName,
            OutputDirectory = options.OutputDirectory,
            MaxExecutions = 150_000,
            MaxTime = options.MaxTime,
            Seed = 1,
            StopOnFirstCrash = true,
            Log = options.Log,
        };

        var result = Fuzzer.Run(options, TestContext.Current.CancellationToken);
        Assert.Equal(FuzzerStopReason.Crash, result.StopReason);
        Assert.True(result.Stats.ConcolicAutoStarted);
        Assert.True(result.Stats.ConcolicNewInputs >= 1, $"{result.Stats.ConcolicNewInputs} new inputs");
        Assert.Contains(_log, line => line.Contains("INFO: Concolic execution: started", StringComparison.Ordinal));
    }

    [Fact]
    public void FrameworkAssembly_IsInstrumented_WhenIncludedExplicitly()
    {
        // System.Text.Json comes from the shared framework: the instrumented copy is loaded instead, and its comparisons guide the fuzzer
        var options = CreateOptions("LookupTargets.JsonProperty", maxExecutions: 200_000);
        options.Instrumentation.Include.Add("System.Text.Json");

        var result = Fuzzer.Run(options, TestContext.Current.CancellationToken);
        Assert.Equal(FuzzerStopReason.Crash, result.StopReason);
        Assert.Equal("Found the timeout property", Assert.Single(result.Crashes).Crash.Message);
        Assert.True(result.Stats.Edges > 200, $"{result.Stats.Edges} edges");
        Assert.Contains(_log, line => line.Contains("System.Text.Json.dll", StringComparison.Ordinal));
    }

    [Fact]
    public void StringEquations_IsFound_WithConcolicExecution()
    {
        // The characters of the string and of the parts Split returns are symbolic
        var result = Fuzzer.Run(CreateConcolicOptions(concolic: true, "FuzzingTargets.StringEquations", maxExecutions: 100_000), TestContext.Current.CancellationToken);
        Assert.Equal(FuzzerStopReason.Crash, result.StopReason);
        Assert.Equal("Found the string equations solution", Assert.Single(result.Crashes).Crash.Message);
        Assert.True(result.Stats.ConcolicNewInputs >= 1, $"{result.Stats.ConcolicNewInputs} new inputs");
    }

    [Fact]
    public void SectionSettings_IsFound_ByJoiningEntries()
    {
        // The port is replaced by input-to-state; the mode is empty where it is compared: the entry is joined with the other
        // seed and "strict" inserted after "mode=". Deterministic: the joins have a share of the time otherwise, so the run
        // depends on the load of the machine. The run still depends on the bytes of the sample assembly, which contain the
        // path of the checkout and the commit: 1 seed in 60 doesn't find it in 400,000 executions, and which one changes
        // with each build.
        const int MaxSeeds = 4;
        var options = CreateOptions("FuzzingTargets.SectionSettings", maxExecutions: 400_000);
        FuzzerResult? result = null;
        for (var seed = 1; seed <= MaxSeeds && result?.StopReason != FuzzerStopReason.Crash; seed++)
        {
            result = Fuzzer.Run(new FuzzerOptions
            {
                TargetAssemblyPath = options.TargetAssemblyPath,
                TargetName = options.TargetName,
                OutputDirectory = Path.Combine(_directory, "output", seed.ToString(CultureInfo.InvariantCulture)),
                MaxExecutions = options.MaxExecutions,
                Seed = seed,
                StopOnFirstCrash = true,
                Deterministic = true,
                Log = options.Log,
            }, TestContext.Current.CancellationToken);
        }

        Assert.NotNull(result);
        Assert.Equal(FuzzerStopReason.Crash, result.StopReason);
        Assert.Equal("Found the section settings", Assert.Single(result.Crashes).Crash.Message);
    }

    [Fact]
    public void SpanEquations_IsFound_WithConcolicExecution()
    {
        // span[i] is a load through a pointer into the input
        var result = Fuzzer.Run(CreateConcolicOptions(concolic: true, "FuzzingTargets.SpanEquations", maxExecutions: 100_000), TestContext.Current.CancellationToken);
        Assert.Equal(FuzzerStopReason.Crash, result.StopReason);
        Assert.Equal("Found the span equations solution", Assert.Single(result.Crashes).Crash.Message);
        Assert.True(result.Stats.ConcolicNewInputs >= 1, $"{result.Stats.ConcolicNewInputs} new inputs");
    }

    [Fact]
    public void DecodedTextEquations_IsFound_WithConcolicExecution()
    {
        // The string is decoded from the bytes by code that isn't instrumented, and parsed with char predicates
        var result = Fuzzer.Run(CreateConcolicOptions(concolic: true, "FuzzingTargets.DecodedTextEquations", maxExecutions: 100_000), TestContext.Current.CancellationToken);
        Assert.Equal(FuzzerStopReason.Crash, result.StopReason);
        Assert.Equal("Found the decoded text equations solution", Assert.Single(result.Crashes).Crash.Message);
        Assert.True(result.Stats.ConcolicNewInputs >= 1, $"{result.Stats.ConcolicNewInputs} new inputs");
    }

    [Fact]
    public void DecodedTextEquations_IsNotFound_WithoutConcolicExecution()
    {
        var options = CreateConcolicOptions(concolic: false, "FuzzingTargets.DecodedTextEquations", maxExecutions: 100_000);
        options = new FuzzerOptions
        {
            TargetAssemblyPath = options.TargetAssemblyPath,
            TargetName = options.TargetName,
            OutputDirectory = options.OutputDirectory,
            MaxExecutions = options.MaxExecutions,
            Seed = 1,
            StopOnFirstCrash = true,
            AutoConcolic = false,
            Log = options.Log,
        };

        var result = Fuzzer.Run(options, TestContext.Current.CancellationToken);
        Assert.Equal(FuzzerStopReason.MaxExecutions, result.StopReason);
    }

    [Fact]
    public void StringEquations_IsNotFound_WithoutConcolicExecution()
    {
        var options = CreateConcolicOptions(concolic: false, "FuzzingTargets.StringEquations", maxExecutions: 100_000);
        options = new FuzzerOptions
        {
            TargetAssemblyPath = options.TargetAssemblyPath,
            TargetName = options.TargetName,
            OutputDirectory = options.OutputDirectory,
            MaxExecutions = options.MaxExecutions,
            Seed = 1,
            StopOnFirstCrash = true,
            AutoConcolic = false,
            Log = options.Log,
        };

        var result = Fuzzer.Run(options, TestContext.Current.CancellationToken);
        Assert.Equal(FuzzerStopReason.MaxExecutions, result.StopReason);
    }

    [Fact]
    public void ParsedEquations_IsFound_WithConcolicExecution()
    {
        // int.Parse and int.TryParse are modeled: the solver works on the digits
        var result = Fuzzer.Run(CreateConcolicOptions(concolic: true, "FuzzingTargets.ParsedEquations", maxExecutions: 100_000), TestContext.Current.CancellationToken);
        Assert.Equal(FuzzerStopReason.Crash, result.StopReason);
        Assert.Equal("Found the parsed equations solution", Assert.Single(result.Crashes).Crash.Message);
    }

    [Fact]
    public void ParsedEquations_IsNotFound_WithoutConcolicExecution()
    {
        var options = CreateConcolicOptions(concolic: false, "FuzzingTargets.ParsedEquations", maxExecutions: 100_000);
        options = new FuzzerOptions
        {
            TargetAssemblyPath = options.TargetAssemblyPath,
            TargetName = options.TargetName,
            OutputDirectory = options.OutputDirectory,
            MaxExecutions = options.MaxExecutions,
            Seed = 1,
            StopOnFirstCrash = true,
            AutoConcolic = false,
            Log = options.Log,
        };

        var result = Fuzzer.Run(options, TestContext.Current.CancellationToken);
        Assert.Equal(FuzzerStopReason.MaxExecutions, result.StopReason);
    }

    [Fact]
    public void CoupledEquations_IsNotFound_WithoutConcolicExecution()
    {
        var result = Fuzzer.Run(CreateConcolicOptions(concolic: false), TestContext.Current.CancellationToken);
        Assert.Equal(FuzzerStopReason.MaxExecutions, result.StopReason);
        Assert.Equal(0, result.Stats.ConcolicTraces);
        Assert.DoesNotContain(_log, line => line.Contains("Concolic", StringComparison.Ordinal));
    }

    [Fact]
    public void Concolic_WithoutSolver_Warns()
    {
        var options = CreateConcolicOptions(concolic: true);
        options = new FuzzerOptions
        {
            TargetAssemblyPath = options.TargetAssemblyPath,
            TargetName = options.TargetName,
            OutputDirectory = options.OutputDirectory,
            MaxExecutions = 200,
            Concolic = true,
            UseSolver = false,
            Log = options.Log,
        };

        var result = Fuzzer.Run(options, TestContext.Current.CancellationToken);
        Assert.Equal(0, result.Stats.ConcolicTraces);
        Assert.Contains(_log, line => line.Contains("WARNING: concolic execution is disabled: it requires the solver", StringComparison.Ordinal));
    }

    [Fact]
    public void FuzzSeeds_AreLoaded()
    {
        var options = CreateOptions("FuzzingTargets.Seeded", maxExecutions: 10);
        options = new FuzzerOptions
        {
            TargetAssemblyPath = options.TargetAssemblyPath,
            TargetName = options.TargetName,
            OutputDirectory = options.OutputDirectory,
            ProjectDirectory = _directory,
            MaxExecutions = 10,
            StopOnFirstCrash = true,
            UseCmpLog = false,
            Log = options.Log,
        };

        var result = Fuzzer.Run(options, TestContext.Current.CancellationToken);
        Assert.Equal("Found the seed", Assert.Single(result.Crashes).Crash.Message);
    }

    [Fact]
    public void ProjectRegressionsAndCorpus_AreLoaded()
    {
        var regressions = FuzzProjectLayout.GetRegressionsDirectory(_directory, "FuzzingTargets.MagicBytes");
        Directory.CreateDirectory(regressions);
        File.WriteAllText(Path.Combine(regressions, "exception-0123456789abcdef"), "FUZZ");
        File.WriteAllText(Path.Combine(regressions, "exception-0123456789abcdef.txt"), "The crash report is not an input");

        var corpus = FuzzProjectLayout.GetCorpusDirectory(_directory, "FuzzingTargets.MagicBytes");
        Directory.CreateDirectory(corpus);
        File.WriteAllText(Path.Combine(corpus, "sample"), "FUZ");

        var options = CreateOptions("MagicBytes", maxExecutions: 10);
        options = new FuzzerOptions
        {
            TargetAssemblyPath = options.TargetAssemblyPath,
            TargetName = options.TargetName,
            ProjectDirectory = _directory,
            MaxExecutions = 10,
            StopOnFirstCrash = true,
            UseCmpLog = false,
            Log = options.Log,
        };

        var result = Fuzzer.Run(options, TestContext.Current.CancellationToken);
        Assert.Contains(_log, line => line.Contains("INFO: Loading 2 seed input(s)", StringComparison.Ordinal));
        Assert.Contains("INFO: Seeds: " + Path.Combine("Corpus", "FuzzingTargets.MagicBytes") + " (1 input(s))", _log);
        Assert.Contains("INFO: Seeds: " + Path.Combine("Regressions", "FuzzingTargets.MagicBytes") + " (1 input(s))", _log);
        Assert.Contains("INFO: Seeds: " + Path.Combine(".fuzz", "FuzzingTargets.MagicBytes", "corpus") + " (working corpus, 0 input(s))", _log);

        // The regression is not fixed: it is a known crash, reported without stopping the run
        Assert.Equal(FuzzerStopReason.MaxExecutions, result.StopReason);
        var crash = Assert.Single(result.Crashes);
        Assert.Equal("FUZZ"u8.ToArray(), crash.Input);
        Assert.True(crash.IsKnown);
        Assert.False(result.HasNewCrashes);
        Assert.Equal(1, result.Stats.KnownCrashes);
        Assert.Contains("INFO: The crashing input is the seed " + Path.Combine("Regressions", "FuzzingTargets.MagicBytes", "exception-0123456789abcdef") + ": a known crash of Regressions/, not fixed yet (not saved to the crash directory). Fuzzing continues.", _log);
        Assert.Contains(_log, line => line.StartsWith("INFO: Stopped: MaxExecutions, 1 unique crash(es) (1 known, from Regressions/)", StringComparison.Ordinal));

        // The input of a known crash is the file of Regressions/: it is not copied to the crash directory
        Assert.Equal(Path.Combine(regressions, "exception-0123456789abcdef"), crash.InputPath);
        Assert.Empty(Directory.EnumerateFiles(result.CrashDirectory));

        // The length control starts after the seeds
        Assert.Contains(_log, line => line.Contains("\tCRASH ", StringComparison.Ordinal) && !line.Contains(" lim:", StringComparison.Ordinal));
        Assert.Contains(_log, line => line.Contains("\tINITED ", StringComparison.Ordinal) && line.Contains(" lim: ", StringComparison.Ordinal));
        Assert.DoesNotContain(_log, line => line.Contains(" lim: 0 ", StringComparison.Ordinal));

        // The working directory of the project is the default output
        Assert.Equal(FuzzProjectLayout.GetWorkingDirectory(_directory, "FuzzingTargets.MagicBytes"), result.OutputDirectory);
        Assert.Contains("*", File.ReadAllLines(Path.Combine(_directory, ".fuzz", ".gitignore")));
    }

    private FuzzerOptions CreateProjectOptions(string? target) => new()
    {
        TargetAssemblyPath = _targetPath,
        TargetName = target,
        ProjectDirectory = _directory,
        MaxExecutions = 10,
        UseCmpLog = false,
        Log = line =>
        {
            lock (_log)
            {
                _log.Add(line);
            }
        },
    };

    [Fact]
    public void TargetsOfProject_ShareInstrumentedAssemblies()
    {
        // Left by a previous version in the output of the target
        var legacy = Path.Combine(FuzzProjectLayout.GetWorkingDirectory(_directory, "FuzzingTargets.NestedInts"), ".instrumented");
        Directory.CreateDirectory(legacy);
        File.WriteAllText(Path.Combine(legacy, ".fuzz-instrumentation-cache.json"), "{}");

        Fuzzer.Run(CreateProjectOptions("MagicBytes"), TestContext.Current.CancellationToken);
        Assert.Contains(_log, line => line.StartsWith("INFO: Instrumented 1 assemblies (0 from cache,", StringComparison.Ordinal));
        _log.Clear();

        var result = Fuzzer.Run(CreateProjectOptions("NestedInts"), TestContext.Current.CancellationToken);
        Assert.Contains(_log, line => line.StartsWith("INFO: Instrumented 1 assemblies (1 from cache,", StringComparison.Ordinal));
        Assert.DoesNotContain(_log, line => line.StartsWith("INFO:   ", StringComparison.Ordinal));

        var snapshot = Assert.Single(Directory.GetDirectories(Path.Combine(_directory, ".fuzz", ".instrumented")));
        Assert.True(File.Exists(Path.Combine(snapshot, Path.GetFileName(_targetPath))));
        Assert.False(Directory.Exists(legacy));
        Assert.False(Directory.Exists(Path.Combine(result.OutputDirectory, ".instrumented")));
    }

    [Theory]
    [InlineData("Nope", "Fuzz target 'Nope' not found. Available targets: ")]
    [InlineData(null, "contains several fuzz targets, select one")]
    public void InvalidTargetName_FailsBeforeInstrumenting(string? target, string message)
    {
        var exception = Assert.Throws<FuzzTargetException>(() => Fuzzer.Create(CreateProjectOptions(target)));
        Assert.Contains(message, exception.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(_directory, ".fuzz")));
    }

    [Fact]
    public void ProjectFolders_MatchingNoTarget_Warn()
    {
        // The folders are named Type.Method: with the namespace, the seeds are ignored
        var wrong = Path.Combine(_directory, "Corpus", "Samples.Targets.FuzzingTargets.MagicBytes");
        Directory.CreateDirectory(wrong);
        File.WriteAllText(Path.Combine(wrong, "sample"), "FUZ");

        var options = CreateOptions("FuzzingTargets.MagicBytes", maxExecutions: 10);
        options = new FuzzerOptions
        {
            TargetAssemblyPath = options.TargetAssemblyPath,
            TargetName = options.TargetName,
            OutputDirectory = options.OutputDirectory,
            ProjectDirectory = _directory,
            MaxExecutions = 10,
            UseCmpLog = false,
            Log = options.Log,
        };

        Fuzzer.Run(options, TestContext.Current.CancellationToken);
        Assert.Contains("INFO: Seeds: " + Path.Combine("Corpus", "FuzzingTargets.MagicBytes") + " (not found)", _log);
        Assert.Contains("INFO: Seeds: " + Path.Combine("Regressions", "FuzzingTargets.MagicBytes") + " (not found)", _log);
        Assert.Contains(_log, line => line.Contains("INFO: Loading 0 seed input(s)", StringComparison.Ordinal));
        Assert.Contains(_log, line =>
            line.StartsWith("WARNING: " + Path.Combine("Corpus", "Samples.Targets.FuzzingTargets.MagicBytes") + " matches no fuzz target", StringComparison.Ordinal) &&
            line.EndsWith("(rename it to " + Path.Combine("Corpus", "FuzzingTargets.MagicBytes") + "?)", StringComparison.Ordinal));
    }

    [Fact]
    public void MissingTarget_Throws()
    {
        var options = new FuzzerOptions { TargetAssemblyPath = Path.Combine(_directory, "missing.dll") };
        Assert.Throws<FileNotFoundException>(() => Fuzzer.Create(options));
    }
}
