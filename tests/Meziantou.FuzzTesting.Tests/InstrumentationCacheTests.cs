using Meziantou.FuzzTesting.Engine;
using Meziantou.FuzzTesting.Engine.Tools;
using Meziantou.FuzzTesting.Instrumentation;

namespace Meziantou.FuzzTesting.Tests;

public sealed class InstrumentationCacheTests : IDisposable
{
    private readonly string _root;
    private readonly string _input;
    private readonly string _cache;
    private readonly string _targetPath;

    public InstrumentationCacheTests()
    {
        _root = Directory.CreateTempSubdirectory("fuzz-cache-").FullName;
        _input = Path.Combine(_root, "bin");
        _cache = Path.Combine(_root, ".fuzz", ".instrumented");
        Directory.CreateDirectory(_input);

        var samples = typeof(Samples.Targets.InstrumentationSamples).Assembly.Location;
        _targetPath = Path.Combine(_input, "Samples.Targets.dll");
        File.Copy(samples, _targetPath);
        File.Copy(Path.ChangeExtension(samples, ".pdb"), Path.Combine(_input, "Samples.Targets.pdb"));
        File.Copy(typeof(FuzzInput).Assembly.Location, Path.Combine(_input, "Meziantou.FuzzTesting.Abstractions.dll"));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private InstrumentedTarget Acquire(InstrumentationOptions? options = null) => InstrumentationCache.Acquire(_cache, _targetPath, options ?? new InstrumentationOptions(), _ => { });

    private string[] GetSnapshots() => [.. Directory.GetDirectories(_cache).Select(Path.GetFileName).Order(StringComparer.Ordinal)!];

    [Fact]
    public void SameBuildAndOptions_SharesSnapshot()
    {
        using var first = Acquire();
        using var second = Acquire();

        Assert.False(first.FromCache);
        Assert.True(first.AssemblySetChanged);
        Assert.True(second.FromCache);
        Assert.False(second.AssemblySetChanged);
        Assert.Equal(first.Directory, second.Directory);
        Assert.Equal(Path.Combine(first.Directory, "Samples.Targets.dll"), first.TargetPath);
        Assert.True(File.Exists(first.TargetPath));
        Assert.Equal(["Samples.Targets.dll"], second.Summary.InstrumentedAssemblies);
        Assert.Equal(first.Summary.BlockCount, second.Summary.BlockCount);
        Assert.True(second.Summary.BlockCount > 0);
        Assert.Single(GetSnapshots());
    }

    [Fact]
    public void DifferentOptions_UseDifferentSnapshots()
    {
        using var first = Acquire();
        using var second = Acquire(new InstrumentationOptions { InstrumentComparisons = false });

        Assert.False(second.FromCache);
        Assert.NotEqual(first.Directory, second.Directory);
        Assert.Equal(0, second.Summary.ComparisonCount);
        Assert.Equal(2, GetSnapshots().Length);
    }

    [Fact]
    public void Rebuild_CreatesSnapshotAndDeletesUnusedOne()
    {
        string firstDirectory;
        using (var first = Acquire())
        {
            firstDirectory = first.Directory;
        }

        File.SetLastWriteTimeUtc(_targetPath, DateTime.UtcNow.AddMinutes(1));
        using var second = Acquire();

        Assert.False(second.FromCache);
        Assert.False(second.AssemblySetChanged);
        Assert.NotEqual(firstDirectory, second.Directory);
        Assert.False(Directory.Exists(firstDirectory));
        Assert.Single(GetSnapshots());
    }

    [Fact]
    public void Rebuild_KeepsSnapshotInUse()
    {
        using var first = Acquire();
        File.SetLastWriteTimeUtc(_targetPath, DateTime.UtcNow.AddMinutes(1));
        using var second = Acquire();

        Assert.NotEqual(first.Directory, second.Directory);
        Assert.True(File.Exists(first.TargetPath));
        Assert.Equal(2, GetSnapshots().Length);

        // The lock of a snapshot in use can't be taken exclusively
        Assert.ThrowsAny<IOException>(() => new FileStream(Path.Combine(first.Directory, ".lock"), FileMode.Open, FileAccess.Read, FileShare.None).Dispose());
    }

    [Fact]
    public void ConcurrentAcquisitions_InstrumentOnce()
    {
        var results = new InstrumentedTarget[4];
        Parallel.For(0, results.Length, i => results[i] = Acquire());
        try
        {
            Assert.Single(results, r => !r.FromCache);
            Assert.Single(results.Select(r => r.Directory).Distinct(StringComparer.Ordinal));
            Assert.Single(GetSnapshots());
            Assert.Empty(Directory.GetDirectories(_cache, ".tmp-*"));
        }
        finally
        {
            foreach (var result in results)
            {
                result.Dispose();
            }
        }
    }

    [Fact]
    public void IncompleteSnapshot_IsReplaced()
    {
        string directory;
        using (var first = Acquire())
        {
            directory = first.Directory;
        }

        File.Delete(Path.Combine(directory, ".instrumentation.json"));
        using var second = Acquire();

        Assert.False(second.FromCache);
        Assert.Equal(directory, second.Directory);
        Assert.True(File.Exists(second.TargetPath));
    }

    [Fact]
    public void LeftoverTemporaryFolder_IsDeleted()
    {
        var leftover = Path.Combine(_cache, ".tmp-leftover");
        Directory.CreateDirectory(leftover);
        File.WriteAllText(Path.Combine(leftover, "Samples.Targets.dll"), "partial");

        using var result = Acquire();

        Assert.False(Directory.Exists(leftover));
    }

    [Fact]
    public void SnapshotOfDeletedBuildOutput_IsDeleted()
    {
        // A build output that no longer exists (e.g. another framework, a temporary folder)
        var otherInput = Path.Combine(_root, "other");
        Directory.CreateDirectory(otherInput);
        var otherTarget = Path.Combine(otherInput, "Samples.Targets.dll");
        File.Copy(_targetPath, otherTarget);
        string otherDirectory;
        using (var other = InstrumentationCache.Acquire(_cache, otherTarget, new InstrumentationOptions(), _ => { }))
        {
            otherDirectory = other.Directory;
        }

        Directory.Delete(otherInput, recursive: true);
        using var result = Acquire();

        Assert.False(Directory.Exists(otherDirectory));
        Assert.Equal([Path.GetFileName(result.Directory)], GetSnapshots());
    }

    [Fact]
    public void Instrument_LogsSummaryAndListOnlyWhenChangedOrVerbose()
    {
        var logs = new List<string>();
        using (TargetInstrumentation.Instrument(_targetPath, _cache, new InstrumentationOptions(), verbose: false, logs.Add))
        {
        }

        Assert.Matches(@"^INFO: Instrumented 1 assemblies \(0 from cache, \d+ blocks, \d+ comparisons\) in \d+ms$", logs[0]);
        Assert.Contains("INFO:   Samples.Targets.dll", logs);

        logs.Clear();
        using (TargetInstrumentation.Instrument(_targetPath, _cache, new InstrumentationOptions(), verbose: false, logs.Add))
        {
        }

        Assert.Matches(@"^INFO: Instrumented 1 assemblies \(1 from cache, \d+ blocks, \d+ comparisons\) in \d+ms$", logs[0]);
        Assert.DoesNotContain(logs, l => l.StartsWith("INFO:   ", StringComparison.Ordinal));

        logs.Clear();
        using (TargetInstrumentation.Instrument(_targetPath, _cache, new InstrumentationOptions(), verbose: true, logs.Add))
        {
        }

        Assert.Contains("INFO:   Samples.Targets.dll", logs);
        Assert.Contains(logs, l => l.StartsWith("INFO: Instrumented assemblies: ", StringComparison.Ordinal));
    }

    [Fact]
    public void DeleteLegacyDirectories_DeletesOnlyInstrumenterFolders()
    {
        var output = Path.Combine(_root, ".fuzz", "Type.Method");
        var legacy = Path.Combine(output, ".instrumented");
        var concolic = Path.Combine(output, ".concolic");
        Directory.CreateDirectory(legacy);
        File.WriteAllText(Path.Combine(legacy, ".fuzz-instrumentation-cache.json"), "{}");
        Directory.CreateDirectory(concolic);
        File.WriteAllText(Path.Combine(concolic, "user-file.txt"), "");

        InstrumentationCache.DeleteLegacyDirectories(output);

        Assert.False(Directory.Exists(legacy));
        Assert.True(Directory.Exists(concolic));
    }
}
