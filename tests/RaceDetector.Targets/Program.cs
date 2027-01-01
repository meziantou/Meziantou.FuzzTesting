using RaceDetector.Targets;

// The programs that the tests run under the race detector, one execution per process.
// Usage: RaceDetector.Targets <name> [option]

var option = args.ElementAtOrDefault(1);
return args.FirstOrDefault() switch
{
    "Probe" => Probe.Run(),
    "ProbeAddress" => Probe.RunWithAddress(),
    "LostUpdate" => PlantedBugs.LostUpdate(option),
    _ => UnknownTarget(args.FirstOrDefault()),
};

static int UnknownTarget(string? name)
{
    Console.Error.WriteLine($"Unknown target: '{name}'");
    return 2;
}
