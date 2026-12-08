namespace Meziantou.FuzzTesting.Engine.Mutations;

/// <summary>
/// Applies random mutators and remembers which ones were applied (libFuzzer's "MS:" sequence). With
/// <see cref="Adaptive"/>, the mutators that found new inputs are chosen more often (like the mutator scheduling of MOpt
/// and AFL++): each mutator is weighted by its rate of success (the mutation sequences of the new inputs that contain
/// it, per use), smoothed toward the mean rate, and a share of the choices stays uniform, so no mutator is abandoned.
/// </summary>
public sealed class MutationDispatcher
{
    private const int MaxAttempts = 16;

    // The weights are recomputed after this number of uses of the mutators
    internal const int WeightUpdateInterval = 4096;

    // The share of the choices that ignores the weights
    internal const double Exploration = 0.25;

    // The counts are halved past this number of uses, so the weights follow the progress of the campaign
    private const double MaxUses = 1 << 20;

    private readonly IReadOnlyList<IMutator> _mutators;
    private readonly List<string> _sequence = [];
    private readonly Dictionary<string, int> _indexes = new(StringComparer.Ordinal);
    private readonly double[] _uses;
    private readonly double[] _successes;
    private readonly bool[] _credited;
    private double[]? _cumulativeWeights;
    private int _usesSinceUpdate;

    public MutationDispatcher(MutationContext context, IReadOnlyList<IMutator>? mutators = null)
    {
        Context = context;
        _mutators = mutators ?? Mutators.Default;
        _uses = new double[_mutators.Count];
        _successes = new double[_mutators.Count];
        _credited = new bool[_mutators.Count];
        for (var i = 0; i < _mutators.Count; i++)
        {
            _indexes.TryAdd(_mutators[i].Name, i);
        }
    }

    /// <summary>Choose the mutators that found new inputs more often (default), instead of uniformly.</summary>
    public bool Adaptive { get; set; } = true;

    public MutationContext Context { get; }

    /// <summary>The mutators applied since the last <see cref="StartSequence"/>.</summary>
    public IReadOnlyList<string> Sequence => _sequence;

    public void StartSequence(FuzzInputRead[]? readLog)
    {
        _sequence.Clear();
        Context.ReadLog = readLog;
        Context.IsReadLogValid = readLog is not null;
        Context.LastDictionaryWord = null;
    }

    /// <summary>Applies one mutation. Returns the new size (always at least 0 and at most <paramref name="maxSize"/>).</summary>
    public int Mutate(Span<byte> data, int size, int maxSize)
    {
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            var index = ChooseMutator();
            var mutator = _mutators[index];
            var newSize = mutator.Mutate(data, size, maxSize, Context);
            if (newSize < 0)
                continue;

            _uses[index]++;
            if (++_usesSinceUpdate >= WeightUpdateInterval)
            {
                UpdateWeights();
            }

            if (newSize != size)
            {
                Context.IsReadLogValid = false;
            }

            _sequence.Add(mutator.Name);
            return newSize;
        }

        // Nothing applicable (e.g. empty input and no dictionary): add a byte if possible
        if (size < maxSize)
        {
            data[size] = Context.NextByte();
            _sequence.Add("InsertByte");
            Context.IsReadLogValid = false;
            return size + 1;
        }

        return size;
    }

    /// <summary>Records a mutation applied outside of the dispatcher (e.g. by the custom mutator of the target).</summary>
    public void Record(string name, bool sizeChanged)
    {
        _sequence.Add(name);
        if (sizeChanged)
        {
            Context.IsReadLogValid = false;
        }
    }

    /// <summary>Replaces the sequence, e.g. by the mutations of an input generated before others.</summary>
    public void RestoreSequence(ReadOnlySpan<string> sequence)
    {
        _sequence.Clear();
        _sequence.AddRange(sequence);
    }

    public string FormatSequence() => string.Join('-', _sequence);

    /// <summary>Credits the mutators of the current sequence with a new input.</summary>
    public void RecordSuccess()
    {
        Array.Clear(_credited);
        foreach (var name in _sequence)
        {
            if (_indexes.TryGetValue(name, out var index) && !_credited[index])
            {
                _credited[index] = true;
                _successes[index]++;
            }
        }
    }

    /// <summary>The probability of choosing each mutator.</summary>
    public IReadOnlyList<(string Name, double Probability)> GetProbabilities()
    {
        var result = new (string, double)[_mutators.Count];
        for (var i = 0; i < _mutators.Count; i++)
        {
            var previous = i == 0 ? 0 : _cumulativeWeights?[i - 1] ?? 0;
            result[i] = (_mutators[i].Name, _cumulativeWeights is null ? 1.0 / _mutators.Count : _cumulativeWeights[i] - previous);
        }

        return result;
    }

    private int ChooseMutator()
    {
        var weights = _cumulativeWeights;
        if (weights is null)
            return Context.Next(_mutators.Count);

        var value = Context.Random.NextDouble();
        for (var i = 0; i < weights.Length - 1; i++)
        {
            if (value < weights[i])
                return i;
        }

        return weights.Length - 1;
    }

    internal void UpdateWeights()
    {
        _usesSinceUpdate = 0;
        if (!Adaptive)
            return;

        double totalUses = 0, totalSuccesses = 0;
        for (var i = 0; i < _uses.Length; i++)
        {
            totalUses += _uses[i];
            totalSuccesses += _successes[i];
        }

        // Without any success, there is nothing to learn from
        if (totalSuccesses == 0)
            return;

        // The rate of each mutator, with one success at the mean rate as a prior: a mutator rarely applicable (e.g. a
        // dictionary still empty) keeps a weight close to the mean
        var meanRate = totalSuccesses / totalUses;
        var rates = new double[_uses.Length];
        double totalRate = 0;
        for (var i = 0; i < rates.Length; i++)
        {
            rates[i] = (_successes[i] + 1) / (_uses[i] + (1 / meanRate));
            totalRate += rates[i];
        }

        var cumulative = new double[rates.Length];
        double sum = 0;
        for (var i = 0; i < rates.Length; i++)
        {
            sum += (Exploration / rates.Length) + ((1 - Exploration) * rates[i] / totalRate);
            cumulative[i] = sum;
        }

        cumulative[^1] = 1;
        _cumulativeWeights = cumulative;

        if (totalUses > MaxUses)
        {
            for (var i = 0; i < _uses.Length; i++)
            {
                _uses[i] /= 2;
                _successes[i] /= 2;
            }
        }
    }
}
