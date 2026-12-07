using System.Reflection.Metadata;

namespace Meziantou.FuzzTesting.Metadata.IL;

/// <summary>Exception region whose boundaries are instructions. A <see langword="null"/> end means the end of the body.</summary>
public sealed class ILExceptionRegion
{
    public required ExceptionRegionKind Kind { get; init; }
    public required ILInstruction TryStart { get; set; }
    public ILInstruction? TryEnd { get; set; }
    public required ILInstruction HandlerStart { get; set; }
    public ILInstruction? HandlerEnd { get; set; }

    /// <summary>Start of the filter block (<see cref="ExceptionRegionKind.Filter"/> only).</summary>
    public ILInstruction? FilterStart { get; set; }

    /// <summary>Type caught (<see cref="ExceptionRegionKind.Catch"/> only).</summary>
    public EntityHandle CatchType { get; set; }
}
