using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Meziantou.FuzzTesting.Engine.Fuzzing;

public sealed class CorpusEntry
{
    internal CorpusEntry(byte[] data, ReadOnlySpan<int> features)
    {
        Data = data;
        CompactFeatures = new CompactFeatures(features);
        Id = ComputeId(data);
    }

    /// <summary>SHA-1 of the data, used as file name.</summary>
    public string Id { get; }

    public byte[] Data { get; }

    /// <summary>Features (edge * 8 + bucket) hit by this input, sorted. Each call creates a new array.</summary>
    public int[] Features => CompactFeatures.ToArray();

    /// <summary>The features, without creating an array.</summary>
    internal CompactFeatures CompactFeatures { get; }

    public TimeSpan ExecutionTime { get; internal set; }

    /// <summary>The reads done by the target on this input (structure of the input), when recorded.</summary>
    public FuzzInputRead[]? ReadLog { get; internal set; }

    /// <summary>Number of features for which this is the smallest input.</summary>
    public int OwnedFeatureCount { get; internal set; }

    /// <summary>Number of times this entry was chosen for mutation.</summary>
    public int TimesChosen { get; internal set; }

    /// <summary>Number of new inputs found by mutating this entry.</summary>
    public int NewInputsFound { get; internal set; }

    /// <summary>The cmp log was already collected for this entry.</summary>
    public bool CmpLogCollected { get; internal set; }

    /// <summary>The solver already processed this entry.</summary>
    public bool Solved { get; internal set; }

    /// <summary>
    /// The number of executions that hit the rarest edge of this entry, when it was last computed (see
    /// <see cref="Corpus.UpdateRarity(ReadOnlySpan{uint})"/>). Entries reaching rarely executed code are mutated more.
    /// </summary>
    public uint RarestEdgeHits { get; internal set; }

    public bool IsFavored => OwnedFeatureCount > 0;

    [SuppressMessage("Security", "CA5350:Do Not Use Weak Cryptographic Algorithms", Justification = "The name of the file, as in libFuzzer")]
    public static string ComputeId(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(SHA1.HashData(data));
}

/// <summary>
/// The inputs that hit new features. For each feature, the smallest input hitting it "owns" it; inputs that own no
/// feature anymore are redundant: <see cref="Add"/> removes the entries the new one replaces, and <see cref="Reduce"/>
/// the remaining ones.
/// </summary>
public sealed class Corpus
{
    private readonly List<CorpusEntry> _entries = [];
    private readonly HashSet<string> _ids = new(StringComparer.Ordinal);
    private readonly Dictionary<int, CorpusEntry> _owners = [];
    private readonly string? _directory;
    private readonly CorpusWriter? _writer;
    private double[] _weights = [];
    private bool _weightsDirty = true;
    private double _medianRarestEdgeHits;

    internal static RarityMode Rarity { get; set; } = Environment.GetEnvironmentVariable("MEZIANTOU_FUZZ_RARITY") switch
    {
        "off" => RarityMode.Off,
        "log" => RarityMode.Log,
        _ => RarityMode.Sqrt,
    };

    /// <summary>The default of <see cref="UniformShare"/>.</summary>
    internal const double DefaultUniformShare = 0;

    // The environment variable MEZIANTOU_FUZZ_CORPUS_UNIFORM (between 0 and 1) replaces the default, to compare it with
    // the benchmark
    private static readonly double ConfiguredUniformShare = double.TryParse(Environment.GetEnvironmentVariable("MEZIANTOU_FUZZ_CORPUS_UNIFORM"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var share) ? Math.Clamp(share, 0, 1) : DefaultUniformShare;

    /// <summary>
    /// The share of the choices of <see cref="Choose"/> that ignores the weights, so the entries the weights neglect (the
    /// seeds, whose edges are common) are still mutated. 0 by default: on the fuzz targets of Meziantou.Framework, half
    /// of the choices made uniformly cut the executions per second by 28 % (uniform choices pick more large, slow
    /// entries) and found 20 bugs of 36 instead of 23.
    /// </summary>
    internal double UniformShare { get; set; } = ConfiguredUniformShare;

    public Corpus(string? directory)
        : this(directory, writeInBackground: false)
    {
    }

    /// <param name="directory">The directory of the corpus files, or <see langword="null"/> to keep the corpus in memory.</param>
    /// <param name="writeInBackground">
    /// Write and delete the files on a background thread, in order: a text target that finds a new input every few
    /// hundred executions spends a part of its time in file operations. Call <see cref="Flush"/> before reading the directory.
    /// </param>
    public Corpus(string? directory, bool writeInBackground)
    {
        _directory = directory;
        if (directory is not null)
        {
            Directory.CreateDirectory(directory);
            if (writeInBackground)
            {
                _writer = new CorpusWriter();
            }
        }
    }

    /// <summary>Waits until the files of the entries added and removed so far are written and deleted.</summary>
    public void Flush() => _writer?.Flush();

    public IReadOnlyList<CorpusEntry> Entries => _entries;

    public int Count => _entries.Count;

    public long TotalSize { get; private set; }

    public int MaxEntrySize { get; private set; }

    public bool Contains(ReadOnlySpan<byte> data) => _ids.Contains(CorpusEntry.ComputeId(data));

    /// <summary>Returns <see langword="true"/> if an input of <paramref name="size"/> bytes would own one of the features (it is smaller than the current owner).</summary>
    public bool IsSmallerThanOwner(List<int> features, int size)
    {
        foreach (var feature in features)
        {
            if (!_owners.TryGetValue(feature, out var owner) || owner.Data.Length > size)
                return true;
        }

        return false;
    }

    public CorpusEntry Add(byte[] data, List<int> features, TimeSpan executionTime, bool writeToDisk = true)
    {
        var entry = new CorpusEntry(data, CollectionsMarshal.AsSpan(features)) { ExecutionTime = executionTime };
        if (!_ids.Add(entry.Id))
            return _entries.First(e => e.Id == entry.Id);

        _entries.Add(entry);
        TotalSize += data.Length;
        MaxEntrySize = Math.Max(MaxEntrySize, data.Length);
        List<CorpusEntry>? replaced = null;
        foreach (var feature in features)
        {
            if (!_owners.TryGetValue(feature, out var owner))
            {
                _owners[feature] = entry;
                entry.OwnedFeatureCount++;
            }
            else if (owner.Data.Length > data.Length || (owner.Data.Length == data.Length && owner.ExecutionTime > executionTime))
            {
                owner.OwnedFeatureCount--;
                _owners[feature] = entry;
                entry.OwnedFeatureCount++;
                if (owner.OwnedFeatureCount == 0)
                {
                    (replaced ??= []).Add(owner);
                }
            }
        }

        if (writeToDisk && _directory is not null)
        {
            var directory = _directory;
            var id = entry.Id;
            if (_writer is not null)
            {
                _writer.Enqueue(() => WriteFile(directory, id, data));
            }
            else
            {
                WriteFile(directory, id, data);
            }
        }

        // Like libFuzzer's REDUCE, the new entry replaces the entries that own no feature anymore
        if (replaced is not null)
        {
            foreach (var owner in replaced)
            {
                Remove(owner);
            }

            MaxEntrySize = _entries.Max(e => e.Data.Length);
        }

        _weightsDirty = true;
        return entry;
    }

    /// <summary>Removes the entries that are not the smallest input for any feature. Returns the number of removed entries.</summary>
    public int Reduce()
    {
        var removed = _entries.RemoveAll(entry =>
        {
            if (entry.OwnedFeatureCount > 0)
                return false;

            ForgetEntry(entry);
            return true;
        });

        if (removed > 0)
        {
            MaxEntrySize = _entries.Count == 0 ? 0 : _entries.Max(e => e.Data.Length);
            _weightsDirty = true;
        }

        return removed;
    }

    private void Remove(CorpusEntry entry)
    {
        _entries.Remove(entry);
        ForgetEntry(entry);
    }

    private void ForgetEntry(CorpusEntry entry)
    {
        _ids.Remove(entry.Id);
        TotalSize -= entry.Data.Length;
        if (_directory is not null)
        {
            var path = Path.Combine(_directory, entry.Id);
            if (_writer is not null)
            {
                _writer.Enqueue(() => TryDelete(path));
            }
            else
            {
                TryDelete(path);
            }
        }
    }

    private static void WriteFile(string directory, string id, byte[] data)
    {
        var path = Path.Combine(directory, id);
        if (File.Exists(path))
            return;

        // The other workers of -j load the new files of the directory: write a hidden file (ignored by them), then
        // rename it, so they never read a partial file
        var temporaryPath = Path.Combine(directory, "." + id + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllBytes(temporaryPath, data);
            File.Move(temporaryPath, path, overwrite: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Written at the same time by another worker
            TryDelete(temporaryPath);
        }
    }

    /// <summary>
    /// Chooses an entry to mutate: uniformly for a share of the choices (<see cref="UniformShare"/>), otherwise favored and
    /// productive entries, and those that reach rare edges, are chosen more often.
    /// </summary>
    public CorpusEntry Choose(Random random)
    {
        if (_entries.Count == 0)
            throw new InvalidOperationException("The corpus is empty");

        if (_weightsDirty || _weights.Length != _entries.Count)
        {
            ComputeWeights();
        }

        int index;
        if (UniformShare > 0 && random.NextDouble() < UniformShare)
        {
            index = random.Next(_entries.Count);
        }
        else
        {
            var total = _weights[^1];
            var value = random.NextDouble() * total;
            index = Array.BinarySearch(_weights, value);
            if (index < 0)
                index = ~index;
        }

        var entry = _entries[Math.Min(index, _entries.Count - 1)];
        entry.TimesChosen++;
        if (entry.TimesChosen % 16 == 0)
        {
            _weightsDirty = true;
        }

        return entry;
    }

    internal void InvalidateWeights() => _weightsDirty = true;

    /// <summary>
    /// Computes <see cref="CorpusEntry.RarestEdgeHits"/> of each entry from the number of executions that hit each edge,
    /// like the rare-edge schedules of AFL++ and FairFuzz: the code that few executions reach is the frontier of the
    /// exploration, so the entries that reach it are mutated more.
    /// </summary>
    public void UpdateRarity(ReadOnlySpan<uint> edgeHits)
    {
        if (_entries.Count == 0 || edgeHits.IsEmpty)
            return;

        var values = new uint[_entries.Count];
        for (var i = 0; i < _entries.Count; i++)
        {
            UpdateRarity(_entries[i], edgeHits);
            values[i] = _entries[i].RarestEdgeHits;
        }

        Array.Sort(values);
        _medianRarestEdgeHits = values[values.Length / 2];
        _weightsDirty = true;
    }

    /// <summary>Computes <see cref="CorpusEntry.RarestEdgeHits"/> of one entry, e.g. a new one.</summary>
    public static void UpdateRarity(CorpusEntry entry, ReadOnlySpan<uint> edgeHits)
    {
        if (edgeHits.IsEmpty)
            return;

        var rarest = uint.MaxValue;
        foreach (var feature in entry.CompactFeatures)
        {
            var edge = feature >> 3;
            if ((uint)edge < (uint)edgeHits.Length && edgeHits[edge] < rarest)
                rarest = edgeHits[edge];
        }

        entry.RarestEdgeHits = rarest == uint.MaxValue ? 0 : rarest;
    }

    /// <summary>The weight factor of the rarity of an entry: more than 1 when its rarest edge is rarer than the median one.</summary>
    internal static double GetRarityFactor(uint rarestEdgeHits, double medianRarestEdgeHits)
    {
        if (medianRarestEdgeHits <= 0)
            return 1;

        return Rarity switch
        {
            RarityMode.Sqrt => Math.Clamp(Math.Sqrt((medianRarestEdgeHits + 1) / (rarestEdgeHits + 1d)), 0.25, 8),
            RarityMode.Log => Math.Clamp(Math.Log2(medianRarestEdgeHits + 2) / Math.Log2(rarestEdgeHits + 2d), 0.25, 4),
            _ => 1,
        };
    }

    private void ComputeWeights()
    {
        _weights = new double[_entries.Count];
        var cumulative = 0d;
        for (var i = 0; i < _entries.Count; i++)
        {
            var entry = _entries[i];
            var weight = entry.IsFavored ? 4d : 1d;
            weight *= 1 + Math.Log2(1 + entry.OwnedFeatureCount);
            weight *= 1 + entry.NewInputsFound;
            weight /= 1 + Math.Log2(1 + entry.TimesChosen);

            weight *= GetRarityFactor(entry.RarestEdgeHits, _medianRarestEdgeHits);

            // The size and the duration of the entries don't change their weights: preferring the small and fast ones
            // (up to 16 times) neglected the long entries, which have the most structure (see docs/how-it-works.md)

            cumulative += Math.Max(weight, 1e-6);
            _weights[i] = cumulative;
        }

        _weightsDirty = false;
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>Runs the file operations of the corpus on a background thread, in the order they are queued.</summary>
internal sealed class CorpusWriter
{
    private readonly Queue<Action> _operations = new();
    private readonly object _lock = new();
    private bool _running;

    public void Enqueue(Action operation)
    {
        lock (_lock)
        {
            _operations.Enqueue(operation);
            if (_running)
                return;

            _running = true;
        }

        ThreadPool.UnsafeQueueUserWorkItem(_ => Drain(), state: null);
    }

    public void Flush()
    {
        lock (_lock)
        {
            while (_running)
            {
                Monitor.Wait(_lock);
            }
        }
    }

    private void Drain()
    {
        while (true)
        {
            Action operation;
            lock (_lock)
            {
                if (!_operations.TryDequeue(out operation!))
                {
                    _running = false;
                    Monitor.PulseAll(_lock);
                    return;
                }
            }

            operation();
        }
    }
}

internal enum RarityMode
{
    Off,
    Sqrt,
    Log,
}
