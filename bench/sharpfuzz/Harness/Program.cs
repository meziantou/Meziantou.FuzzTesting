using System.Buffers.Binary;
using FuzzBench.Targets;
using Meziantou.FuzzTesting;
using SharpFuzz;

// The targets of bench/benchmark.json, called like dotnet fuzz does: FuzzInput for the targets that read it, the span
// for the others, and two little-endian ints for CoupledEquations
ReadOnlySpanAction target = args[0] switch
{
    "LibraryTargets.Yaml" => s => LibraryTargets.Yaml(new FuzzInput(s.ToArray())),
    "LibraryTargets.Toml" => s => LibraryTargets.Toml(new FuzzInput(s.ToArray())),
    "LibraryTargets.Markdown" => s => LibraryTargets.Markdown(new FuzzInput(s.ToArray())),
    "LibraryTargets.Html" => s => LibraryTargets.Html(new FuzzInput(s.ToArray())),
    "LibraryTargets.Json" => s => LibraryTargets.Json(new FuzzInput(s.ToArray())),
    "LibraryTargets.JavaScript" => s => LibraryTargets.JavaScript(new FuzzInput(s.ToArray())),
    "LibraryTargets.NuGetVersionRange" => s => LibraryTargets.NuGetVersionRange(new FuzzInput(s.ToArray())),
    "PlantedBugs.Version" => s => PlantedBugs.Version(new FuzzInput(s.ToArray())),
    "PlantedBugs.KeywordSequence" => s => PlantedBugs.KeywordSequence(new FuzzInput(s.ToArray())),
    "PlantedBugs.TransactionStateMachine" => s => PlantedBugs.TransactionStateMachine(new FuzzInput(s.ToArray())),
    "PlantedBugs.Ini" => s => PlantedBugs.Ini(new FuzzInput(s.ToArray())),
    "PlantedBugs.JsonProperty" => s => PlantedBugs.JsonProperty(s),
    "PlantedBugs.Checksum" => s => PlantedBugs.Checksum(s),
    "PlantedBugs.AffineBytes" => s => PlantedBugs.AffineBytes(s),
    "PlantedBugs.CoupledEquations" => s =>
    {
        if (s.Length >= 8)
            PlantedBugs.CoupledEquations(BinaryPrimitives.ReadInt32LittleEndian(s), BinaryPrimitives.ReadInt32LittleEndian(s[4..]));
    },
    "PlantedBugs.KeyValueEquations" => s => PlantedBugs.KeyValueEquations(new FuzzInput(s.ToArray())),
    "PlantedBugs.ParsedEquations" => s => PlantedBugs.ParsedEquations(new FuzzInput(s.ToArray())),
    _ => throw new ArgumentException("Unknown target " + args[0], nameof(args)),
};

// Print the number of executions when the target crashes: libFuzzer prints it only every power of two
long executions = 0;
Fuzzer.LibFuzzer.Run(s =>
{
    executions++;
    try
    {
        target(s);
    }
    catch
    {
        Console.Error.WriteLine($"EXECUTIONS: {executions}");
        throw;
    }
});
