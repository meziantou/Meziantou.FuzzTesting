using System.Text.Json;
using System.Text.Json.Serialization;

namespace Meziantou.FuzzTesting.Instrumentation;

/// <summary>Describes the instrumentation of an assembly: what each block id and comparison site corresponds to.</summary>
public sealed class InstrumentationMap
{
    public const string FileExtension = ".fuzzmap.json";

    public string AssemblyName { get; set; } = "";

    public Guid Mvid { get; set; }

    public List<InstrumentationPoint> Blocks { get; set; } = [];

    public List<InstrumentationPoint> Comparisons { get; set; } = [];

    /// <summary>The stores to the state variables (fields and locals of an enum type). The id is the variable's.</summary>
    public List<InstrumentationPoint> States { get; set; } = [];

    public static InstrumentationMap Load(string path)
    {
        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize(stream, InstrumentationMapJsonContext.Default.InstrumentationMap) ?? new InstrumentationMap();
    }

    public void Save(string path)
    {
        using var stream = File.Create(path);
        JsonSerializer.Serialize(stream, this, InstrumentationMapJsonContext.Default.InstrumentationMap);
    }
}

public sealed class InstrumentationPoint
{
    public int Id { get; set; }

    public string Method { get; set; } = "";

    public int ILOffset { get; set; }

    public string? Kind { get; set; }

    /// <summary>
    /// For a branch of the symbolic instrumentation: the coverage block that contains it, then the block of each outcome
    /// (see <see cref="BranchOutcomeMap"/>).
    /// </summary>
    public int[]? Blocks { get; set; }

    public string? Document { get; set; }

    public int? Line { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(InstrumentationMap))]
internal sealed partial class InstrumentationMapJsonContext : JsonSerializerContext
{
}
