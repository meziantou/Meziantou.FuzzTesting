using System.Runtime.InteropServices;

namespace RaceDetector.Targets;

/// <summary>Waits without ordering anything for the detector, so a program can have a race with always the same result.</summary>
internal sealed class Unordered : IDisposable
{
    // Anything else would order the actions, and a delay is not always long enough
    private readonly nint _count = Marshal.AllocHGlobal(sizeof(int));

    public Unordered() => Marshal.WriteInt32(_count, 0);

    public void Dispose() => Marshal.FreeHGlobal(_count);

    /// <summary>Only one thread at a time can call it.</summary>
    public void Signal() => Marshal.WriteInt32(_count, Marshal.ReadInt32(_count) + 1);

    public void Wait(int count = 1)
    {
        while (Marshal.ReadInt32(_count) < count)
        {
            Thread.Sleep(1);
        }
    }

    /// <summary>Runs each action in its own work item, one after the other.</summary>
    public static void Run(params Action[] actions)
    {
        using var finished = new Unordered();
        for (var i = 0; i < actions.Length; i++)
        {
            var action = actions[i];
            ThreadPool.UnsafeQueueUserWorkItem(
                _ =>
                {
                    action();
                    finished.Signal();
                },
                state: null);
            finished.Wait(i + 1);
        }
    }
}
