namespace Meziantou.FuzzTesting.Engine.Races;

/// <summary>What the race detector does in the processes that it checks.</summary>
public sealed class RaceDetectorOptions
{
    public const int DefaultMemoryLimitMB = 1024;

    /// <summary>The native library of the detector. Defaults to the one shipped with the engine, for this machine.</summary>
    public string? LibraryPath { get; init; }

    /// <summary>Makes the threads wait for a short random time around their synchronization, to show rare races.</summary>
    public bool Delay { get; init; }

    /// <summary>The seed of the delays. <see langword="null"/>: another one in each process.</summary>
    public ulong? Seed { get; init; }

    /// <summary>Also reports the threads that block each other, or that can do it.</summary>
    public bool Deadlocks { get; init; } = true;

    /// <summary>Assemblies to check in addition to the user code (glob on the assembly name).</summary>
    public IList<string> Include { get; } = [];

    /// <summary>Assemblies not to check (glob on the assembly name).</summary>
    public IList<string> Exclude { get; } = [];

    /// <summary>The memory that the detector can use in each process before it forgets the oldest accesses.</summary>
    public int MemoryLimitMB { get; init; } = DefaultMemoryLimitMB;
}
