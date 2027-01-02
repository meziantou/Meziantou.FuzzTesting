using System.Globalization;

namespace Meziantou.FuzzTesting.Agent;

internal sealed class AgentArguments
{
    public required string AssemblyPath { get; init; }

    public string? TargetName { get; init; }

    public required string SharedMemoryPath { get; init; }

    public required string PipeName { get; init; }

    /// <summary>Stack size of the thread running the target. 0 to use the target's setting or the default.</summary>
    public int StackSizeKB { get; init; }

    /// <summary>Maximum bytes allocated by one execution. 0 to use the target's setting, -1 for no limit.</summary>
    public long MallocLimitMB { get; init; }

    /// <summary>The memory limit the agent enforces itself on macOS (see <see cref="AddressSpaceLimit"/>). 0: none.</summary>
    public long AddressSpaceLimitMB { get; init; }

    /// <summary>The version of the race detector that must be active. 0: none.</summary>
    public int RaceDetectorVersion { get; init; }

    public static AgentArguments Parse(string[] args)
    {
        string? assembly = null, target = null, sharedMemory = null, pipe = null;
        int stackSize = 0;
        long mallocLimit = 0;
        long addressSpaceLimit = 0;
        var raceDetector = 0;
        for (var i = 0; i < args.Length; i++)
        {
            var value = i + 1 < args.Length ? args[i + 1] : throw new ArgumentException($"Missing value for {args[i]}");
            switch (args[i])
            {
                case "--assembly": assembly = value; break;
                case "--target": target = value; break;
                case "--shared-memory": sharedMemory = value; break;
                case "--pipe": pipe = value; break;
                case "--stack-size-kb": stackSize = int.Parse(value, CultureInfo.InvariantCulture); break;
                case "--malloc-limit-mb": mallocLimit = long.Parse(value, CultureInfo.InvariantCulture); break;
                case "--address-space-limit-mb": addressSpaceLimit = long.Parse(value, CultureInfo.InvariantCulture); break;
                case "--race-detector": raceDetector = int.Parse(value, CultureInfo.InvariantCulture); break;
                default: throw new ArgumentException($"Unknown argument: {args[i]}");
            }

            i++;
        }

        return new AgentArguments
        {
            AssemblyPath = assembly ?? throw new ArgumentException("--assembly is required"),
            TargetName = target,
            SharedMemoryPath = sharedMemory ?? throw new ArgumentException("--shared-memory is required"),
            PipeName = pipe ?? throw new ArgumentException("--pipe is required"),
            StackSizeKB = stackSize,
            MallocLimitMB = mallocLimit,
            AddressSpaceLimitMB = addressSpaceLimit,
            RaceDetectorVersion = raceDetector,
        };
    }
}
