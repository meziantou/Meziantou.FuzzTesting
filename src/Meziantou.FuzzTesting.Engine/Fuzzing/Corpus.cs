using System.Security.Cryptography;

namespace Meziantou.FuzzTesting.Engine.Fuzzing;

public sealed class CorpusEntry
{
    internal CorpusEntry(byte[] data, int[] features)
    {
        Data = data;
        Features = features;
        Id = ComputeId(data);
    }

    /// <summary>SHA-1 of the data, used as file name.</summary>
    public string Id { get; }

    public byte[] Data { get; }

    /// <summary>Features (edge * 8 + bucket) hit by this input, sorted.</summary>
    public int[] Features { get; }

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

    public bool IsFavored => OwnedFeatureCount > 0;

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
    private double[] _weights = [];
    private bool _weightsDirty = true;

    public Corpus(string? directory)
    {
        _directory = directory;
        if (directory is not null)
        {
            Directory.CreateDirectory(directory);
        }
    }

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
        var entry = new CorpusEntry(data, [.. features]) { ExecutionTime = executionTime };
        if (!_ids.Add(entry.Id))
            return _entries.First(e => e.Id == entry.Id);

        _entries.Add(entry);
        TotalSize += data.Length;
        MaxEntrySize = Math.Max(MaxEntrySize, data.Length);
        List<CorpusEntry>? replaced = null;
        foreach (var feature in entry.Features)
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
            var path = Path.Combine(_directory, entry.Id);
            if (!File.Exists(path))
            {
                // The other workers of -j load the new files of the directory: write a hidden file (ignored by them),
                // then rename it, so they never read a partial file
                var temporaryPath = Path.Combine(_directory, "." + entry.Id + "." + Guid.NewGuid().ToString("N") + ".tmp");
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
            TryDelete(Path.Combine(_directory, entry.Id));
        }
    }

    /// <summary>Chooses an entry to mutate. Favored, small, fast and productive entries are chosen more often.</summary>
    public CorpusEntry Choose(Random random)
    {
        if (_entries.Count == 0)
            throw new InvalidOperationException("The corpus is empty");

        if (_weightsDirty || _weights.Length != _entries.Count)
        {
            ComputeWeights();
        }

        var total = _weights[^1];
        var value = random.NextDouble() * total;
        var index = Array.BinarySearch(_weights, value);
        if (index < 0)
            index = ~index;

        var entry = _entries[Math.Min(index, _entries.Count - 1)];
        entry.TimesChosen++;
        if (entry.TimesChosen % 16 == 0)
        {
            _weightsDirty = true;
        }

        return entry;
    }

    internal void InvalidateWeights() => _weightsDirty = true;

    private void ComputeWeights()
    {
        _weights = new double[_entries.Count];
        var averageTime = _entries.Average(e => Math.Max(e.ExecutionTime.TotalMicroseconds, 1));
        var cumulative = 0d;
        for (var i = 0; i < _entries.Count; i++)
        {
            var entry = _entries[i];
            var weight = entry.IsFavored ? 4d : 1d;
            weight *= 1 + Math.Log2(1 + entry.OwnedFeatureCount);
            weight *= 1 + entry.NewInputsFound;
            weight /= 1 + Math.Log2(1 + entry.TimesChosen);

            // Prefer fast and small inputs
            var time = Math.Max(entry.ExecutionTime.TotalMicroseconds, 1);
            weight *= Math.Clamp(averageTime / time, 0.25, 4);
            weight /= 1 + Math.Log2(1 + (entry.Data.Length / 64d));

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
