using System.Runtime.InteropServices;

namespace RaceDetector.Targets;

internal static class Unordered
{
    /// <summary>Runs each action in its own work item, one after the other. As nothing that the detector knows orders them, the result is always the same.</summary>
    public static void Run(params Action[] actions)
    {
        // Anything else would order the actions, and a delay is not always long enough
        var finished = Marshal.AllocHGlobal(sizeof(int));
        Marshal.WriteInt32(finished, 0);
        for (var i = 0; i < actions.Length; i++)
        {
            var action = actions[i];
            var count = i + 1;
            ThreadPool.UnsafeQueueUserWorkItem(
                _ =>
                {
                    action();
                    Marshal.WriteInt32(finished, count);
                },
                state: null);
            while (Marshal.ReadInt32(finished) < count)
            {
                Thread.Sleep(1);
            }
        }

        Marshal.FreeHGlobal(finished);
    }
}
