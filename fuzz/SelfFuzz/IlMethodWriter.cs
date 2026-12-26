using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;

namespace SelfFuzz;

/// <summary>
/// Encodes a method body, without the encoder of the rewriter nor <see cref="InstructionEncoder"/>: a mistake of the code under
/// test must not be in the original program too.
/// </summary>
internal sealed class IlMethodWriter
{
    private readonly List<Instruction> _instructions = [];
    private readonly List<Region> _regions = [];

    /// <summary>The number of values on the evaluation stack. Set by the caller after an instruction that doesn't continue to the next one.</summary>
    public int Depth { get; set; }

    public int MaxStack { get; private set; }

    /// <summary>Whether the branches use the short form when the target is close enough.</summary>
    public bool ShortBranches { get; init; }

    /// <param name="code">The opcode. The long form for a branch.</param>
    /// <param name="stackChange">The number of values pushed minus the number of values popped.</param>
    /// <param name="operand"><see langword="null"/>, a number of the size of the operand, a token, a string, a label or the labels of a switch.</param>
    public void Emit(ILOpCode code, int stackChange, object? operand = null)
    {
        _instructions.Add(new Instruction(code, operand));
        Depth += stackChange;
        if (Depth < 0)
            throw new InvalidOperationException($"{code} pops an empty stack");

        // dup and the calls without argument push after they pop: the maximum is after the instruction
        MaxStack = Math.Max(MaxStack, Depth);
    }

    public void Mark(Label label) => label.Index = _instructions.Count;

    public void AddRegion(ExceptionRegionKind kind, Label tryStart, Label tryEnd, Label handlerStart, Label handlerEnd, EntityHandle catchType = default, Label? filterStart = null)
        => _regions.Add(new Region(kind, tryStart, tryEnd, handlerStart, handlerEnd, catchType, filterStart));

    /// <summary>Adds the body to the stream, and returns its offset.</summary>
    public int Write(MethodBodyStreamEncoder stream, StandaloneSignatureHandle locals)
    {
        var codes = _instructions.Select(instruction => ShortBranches && instruction.Operand is Label ? instruction.Code.GetShortBranch() : instruction.Code).ToArray();
        var offsets = new int[codes.Length + 1];
        while (true)
        {
            for (var i = 0; i < codes.Length; i++)
            {
                offsets[i + 1] = offsets[i] + (codes[i] > (ILOpCode)0xFF ? 2 : 1) + GetOperandSize(codes[i], _instructions[i].Operand);
            }

            var changed = false;
            for (var i = 0; i < codes.Length; i++)
            {
                if (_instructions[i].Operand is Label label && codes[i].GetBranchOperandSize() == 1 && offsets[label.Index] - offsets[i + 1] is < sbyte.MinValue or > sbyte.MaxValue)
                {
                    codes[i] = codes[i].GetLongBranch();
                    changed = true;
                }
            }

            if (!changed)
                break;
        }

        var isSmall = _regions.TrueForAll(region => ExceptionRegionEncoder.IsSmallExceptionRegion(offsets[region.TryStart.Index], Length(region.TryStart, region.TryEnd))
            && ExceptionRegionEncoder.IsSmallExceptionRegion(offsets[region.HandlerStart.Index], Length(region.HandlerStart, region.HandlerEnd)));
        var body = stream.AddMethodBody(offsets[^1], Math.Max(MaxStack, 1), _regions.Count, isSmall, locals, MethodBodyAttributes.InitLocals);
        var code = new BlobWriter(body.Instructions);
        for (var i = 0; i < codes.Length; i++)
        {
            if (codes[i] > (ILOpCode)0xFF)
            {
                code.WriteByte((byte)((int)codes[i] >> 8));
            }

            code.WriteByte((byte)codes[i]);
            switch (_instructions[i].Operand)
            {
                case null:
                    break;
                case sbyte value:
                    code.WriteSByte(value);
                    break;
                case byte value:
                    code.WriteByte(value);
                    break;
                case ushort value:
                    code.WriteUInt16(value);
                    break;
                case int value:
                    code.WriteInt32(value);
                    break;
                case long value:
                    code.WriteInt64(value);
                    break;
                case double value:
                    code.WriteDouble(value);
                    break;
                case Label label when codes[i].GetBranchOperandSize() == 1:
                    code.WriteSByte((sbyte)(offsets[label.Index] - offsets[i + 1]));
                    break;
                case Label label:
                    code.WriteInt32(offsets[label.Index] - offsets[i + 1]);
                    break;
                case Label[] labels:
                    code.WriteInt32(labels.Length);
                    foreach (var label in labels)
                    {
                        code.WriteInt32(offsets[label.Index] - offsets[i + 1]);
                    }

                    break;
                default:
                    throw new InvalidOperationException("Unexpected operand " + _instructions[i].Operand);
            }
        }

        var regions = body.ExceptionRegions;
        foreach (var region in _regions)
        {
            regions = regions.Add(region.Kind, offsets[region.TryStart.Index], Length(region.TryStart, region.TryEnd), offsets[region.HandlerStart.Index], Length(region.HandlerStart, region.HandlerEnd),
                region.CatchType, region.FilterStart is null ? 0 : offsets[region.FilterStart.Index]);
        }

        return body.Offset;

        int Length(Label start, Label end) => offsets[end.Index] - offsets[start.Index];
    }

    public override string ToString()
    {
        var lines = _instructions.Select((instruction, i) => $"{i}: {instruction.Code} {Format(instruction.Operand)}")
            .Concat(_regions.Select(region => $"{region.Kind} try {region.TryStart.Index}..{region.TryEnd.Index} filter {region.FilterStart?.Index} handler {region.HandlerStart.Index}..{region.HandlerEnd.Index}"));
        return string.Join('\n', lines);

        static string? Format(object? operand) => operand switch
        {
            Label label => "-> " + label.Index,
            Label[] labels => "-> " + string.Join(", ", labels.Select(label => label.Index)),
            int token when token >>> 24 != 0 => $"{token} (0x{token:X8})",
            _ => operand?.ToString(),
        };
    }

    private static int GetOperandSize(ILOpCode code, object? operand) => operand switch
    {
        null => 0,
        sbyte or byte => 1,
        ushort => 2,
        int => 4,
        long or double => 8,
        Label => code.GetBranchOperandSize(),
        Label[] labels => 4 + (4 * labels.Length),
        _ => throw new InvalidOperationException("Unexpected operand " + operand),
    };

    /// <summary>A position in the method: the index of an instruction.</summary>
    internal sealed class Label
    {
        public int Index { get; set; } = -1;
    }

    private sealed record Instruction(ILOpCode Code, object? Operand);

    private sealed record Region(ExceptionRegionKind Kind, Label TryStart, Label TryEnd, Label HandlerStart, Label HandlerEnd, EntityHandle CatchType, Label? FilterStart);
}
