using Meziantou.FuzzTesting.Runtime;

namespace Meziantou.FuzzTesting.Engine.Fuzzing;

/// <summary>
/// The inputs waiting for input-to-state, with their comparisons. The oldest inputs are dropped when the queue has more
/// than a number of inputs, or of comparisons in all: the comparisons of an input are up to the whole comparison log
/// (<see cref="CmpLogHeader.DefaultSlotCount"/> × <see cref="CmpLogHeader.DefaultHistoryLength"/> entries of 268 bytes,
/// about 9 MB), and the queue of the corpus entries fills without being drained while the seeds load. Without the second
/// limit, a corpus of a thousand inputs with many comparisons each kept gigabytes per fuzzer.
/// </summary>
/// <typeparam name="T">The input and what input-to-state needs with it.</typeparam>
internal sealed class InputToStateQueue<T>
{
    private readonly Queue<(T Item, List<CmpLogEntry> Comparisons)> _queue = new();

    public InputToStateQueue(int maxLength, int maxComparisons)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxLength);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxComparisons);
        MaxLength = maxLength;
        MaxComparisons = maxComparisons;
    }

    public int MaxLength { get; }

    public int MaxComparisons { get; }

    public int Count => _queue.Count;

    /// <summary>The number of comparisons of the queued inputs.</summary>
    public int ComparisonCount { get; private set; }

    /// <summary>
    /// Queues an input, after dropping the oldest ones to stay under the limits. The comparisons beyond
    /// <see cref="MaxComparisons"/> are not kept.
    /// </summary>
    public void Enqueue(T item, List<CmpLogEntry> comparisons)
    {
        if (comparisons.Count > MaxComparisons)
        {
            comparisons.RemoveRange(MaxComparisons, comparisons.Count - MaxComparisons);
        }

        // The list is kept until the input runs: don't keep the free space of the list with it
        if (comparisons.Capacity > comparisons.Count)
        {
            comparisons.Capacity = comparisons.Count;
        }

        while (_queue.Count > 0 && (_queue.Count >= MaxLength || ComparisonCount + comparisons.Count > MaxComparisons))
        {
            ComparisonCount -= _queue.Dequeue().Comparisons.Count;
        }

        _queue.Enqueue((item, comparisons));
        ComparisonCount += comparisons.Count;
    }

    public bool TryDequeue(out (T Item, List<CmpLogEntry> Comparisons) item)
    {
        if (!_queue.TryDequeue(out item))
            return false;

        ComparisonCount -= item.Comparisons.Count;
        return true;
    }
}
