using System.Diagnostics;

namespace Meziantou.FuzzTesting.Core;

/// <summary>
/// How long to spin before blocking, adapted to how long the waits take: spinning only pays off when the other process
/// answers within the spin time. When the waits are longer (a slow target, or more busy threads than cores, where
/// spinning takes the cores the other processes need), the spin time is halved after each long wait, down to 0 (block
/// at once). It doubles after each short wait, up to the maximum.
/// </summary>
public sealed class AdaptiveSpin
{
    private const int MinMicroseconds = 8;
    private readonly long _maxTicks;
    private long _waitStart;

    public AdaptiveSpin(int maxMicroseconds)
    {
        MaxMicroseconds = Math.Max(0, maxMicroseconds);
        CurrentMicroseconds = MaxMicroseconds;
        _maxTicks = MaxMicroseconds * Stopwatch.Frequency / 1_000_000;
    }

    public int MaxMicroseconds { get; }

    /// <summary>How long the next wait spins.</summary>
    public int CurrentMicroseconds { get; private set; }

    /// <summary>Call before waiting.</summary>
    public void Start() => _waitStart = Stopwatch.GetTimestamp();

    /// <summary>Call when the wait completed: adapts the spin time to its duration.</summary>
    public void Complete()
    {
        if (MaxMicroseconds == 0)
            return;

        if (Stopwatch.GetTimestamp() - _waitStart <= _maxTicks)
        {
            CurrentMicroseconds = Math.Min(MaxMicroseconds, Math.Max(MinMicroseconds, CurrentMicroseconds * 2));
        }
        else
        {
            var next = CurrentMicroseconds / 2;
            CurrentMicroseconds = next < MinMicroseconds ? 0 : next;
        }
    }
}
