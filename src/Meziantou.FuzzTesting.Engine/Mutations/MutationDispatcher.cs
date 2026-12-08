namespace Meziantou.FuzzTesting.Engine.Mutations;

/// <summary>Applies random mutators and remembers which ones were applied (libFuzzer's "MS:" sequence).</summary>
public sealed class MutationDispatcher
{
    private const int MaxAttempts = 16;

    private readonly IReadOnlyList<IMutator> _mutators;
    private readonly List<string> _sequence = [];

    public MutationDispatcher(MutationContext context, IReadOnlyList<IMutator>? mutators = null)
    {
        Context = context;
        _mutators = mutators ?? Mutators.Default;
    }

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
            var mutator = _mutators[Context.Next(_mutators.Count)];
            var newSize = mutator.Mutate(data, size, maxSize, Context);
            if (newSize < 0)
                continue;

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
}
