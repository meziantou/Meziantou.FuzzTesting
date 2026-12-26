using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;

namespace Meziantou.FuzzTesting.Metadata.IL;

/// <summary>How the max stack of a re-encoded body is chosen.</summary>
public enum MaxStackMode
{
    /// <summary>Computed from the instructions (needed as soon as instructions are inserted).</summary>
    Compute,

    /// <summary>The value of the original header.</summary>
    Original,

    /// <summary>The largest of the computed and original values.</summary>
    Max,
}

/// <summary>Result of encoding a body: where it is and how original IL offsets moved.</summary>
public sealed class EncodedMethodBody
{
    private readonly ILMethodBody _body;
    private readonly Dictionary<int, ILInstruction> _byOriginalOffset;

    internal EncodedMethodBody(ILMethodBody body, int bodyOffset, int codeSize, int maxStack, StandaloneSignatureHandle localSignature)
    {
        _body = body;
        BodyOffset = bodyOffset;
        CodeSize = codeSize;
        MaxStack = maxStack;
        LocalSignature = localSignature;
        _byOriginalOffset = [];
        foreach (var instruction in body.Instructions)
        {
            if (!instruction.IsInserted)
            {
                _byOriginalOffset[instruction.OriginalOffset] = instruction;
            }
        }
    }

    public int BodyOffset { get; }
    public int CodeSize { get; }
    public int MaxStack { get; }
    public StandaloneSignatureHandle LocalSignature { get; }

    /// <summary>New offset of the code that was at <paramref name="originalOffset"/>. Follows insertions that took over the instruction.</summary>
    public int MapOffset(int originalOffset)
    {
        if (originalOffset == _body.OriginalCodeSize)
            return CodeSize;

        if (_byOriginalOffset.TryGetValue(originalOffset, out var instruction))
            return _body.GetEffectiveTarget(instruction).Offset;

        // Not an instruction boundary (invalid debug info): use the next instruction.
        foreach (var candidate in _body.Instructions)
        {
            if (!candidate.IsInserted && candidate.OriginalOffset > originalOffset)
                return _body.GetEffectiveTarget(candidate).Offset;
        }

        return CodeSize;
    }
}

/// <summary>Encodes an <see cref="ILMethodBody"/> with <see cref="InstructionEncoder"/> and <see cref="ControlFlowBuilder"/>.</summary>
public static class ILMethodBodyEncoder
{
    public static EncodedMethodBody Encode(
        ILMethodBody body,
        MethodBodyStreamEncoder bodyStream,
        MetadataBuilder metadata,
        Func<int, CallSignature> resolveCallSignature,
        bool methodReturnsValue,
        MaxStackMode maxStackMode = MaxStackMode.Compute)
    {
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentNullException.ThrowIfNull(resolveCallSignature);

        var instructions = body.Instructions;
        var opCodes = new ILOpCode[instructions.Count];
        for (var i = 0; i < instructions.Count; i++)
        {
            instructions[i].Index = i;
            opCodes[i] = instructions[i].OpCode;
        }

        var codeSize = Layout(body, opCodes);

        // Labels for every instruction that is referenced by a branch or a region boundary
        // One chunk for the whole body: ControlFlowBuilder of System.Reflection.Metadata 10.0 corrupts the code when a body
        // spans several chunks of the BlobBuilder (256 bytes by default). The layout gives the exact size.
        var codeBuilder = new BlobBuilder(Math.Max(codeSize, 16));
        var flowBuilder = new ControlFlowBuilder();
        var encoder = new InstructionEncoder(codeBuilder, flowBuilder);
        var labels = new Dictionary<ILInstruction, LabelHandle>(ReferenceEqualityComparer.Instance);
        LabelHandle? endLabel = null;

        foreach (var region in body.ExceptionRegions)
        {
            var tryStart = Label(region.TryStart);
            var tryEnd = Label(region.TryEnd);
            var handlerStart = Label(region.HandlerStart);
            var handlerEnd = Label(region.HandlerEnd);
            switch (region.Kind)
            {
                case ExceptionRegionKind.Catch:
                    flowBuilder.AddCatchRegion(tryStart, tryEnd, handlerStart, handlerEnd, region.CatchType);
                    break;
                case ExceptionRegionKind.Filter:
                    flowBuilder.AddFilterRegion(tryStart, tryEnd, handlerStart, handlerEnd, Label(region.FilterStart ?? throw new InvalidOperationException("A filter region needs a filter start")));
                    break;
                case ExceptionRegionKind.Finally:
                    flowBuilder.AddFinallyRegion(tryStart, tryEnd, handlerStart, handlerEnd);
                    break;
                case ExceptionRegionKind.Fault:
                    flowBuilder.AddFaultRegion(tryStart, tryEnd, handlerStart, handlerEnd);
                    break;
                default:
                    throw new NotSupportedException(region.Kind.ToString());
            }
        }

        // Define all labels first: a backward branch must find the label of its target already marked
        foreach (var instruction in instructions)
        {
            switch (instruction.Operand)
            {
                case ILInstruction target:
                    Label(target);
                    break;
                case ILInstruction[] targets:
                    foreach (var target in targets)
                    {
                        Label(target);
                    }

                    break;
            }
        }

        var hasLocalloc = false;
        for (var i = 0; i < instructions.Count; i++)
        {
            var instruction = instructions[i];
            if (labels.TryGetValue(instruction, out var label))
            {
                encoder.MarkLabel(label);
            }

            if (codeBuilder.Count != instruction.Offset)
                throw new InvalidOperationException($"Layout mismatch at instruction {i}: expected offset {instruction.Offset}, encoder is at {codeBuilder.Count}");

            var opCode = opCodes[i];
            var info = ILOpCodes.Get(opCode);
            hasLocalloc |= opCode == ILOpCode.Localloc;
            switch (info.Operand)
            {
                case ILOperandKind.ShortBranch:
                case ILOperandKind.Branch:
                    encoder.Branch(opCode, Label(instruction.BranchTarget));
                    continue;
                case ILOperandKind.Switch:
                    var targets = instruction.SwitchTargets;
                    if (targets.Length == 0)
                    {
                        // Valid, but InstructionEncoder.Switch doesn't accept it
                        encoder.OpCode(opCode);
                        codeBuilder.WriteUInt32(0);
                        continue;
                    }

                    var switchEncoder = encoder.Switch(targets.Length);
                    foreach (var target in targets)
                    {
                        switchEncoder.Branch(Label(target));
                    }

                    continue;
            }

            encoder.OpCode(opCode);
            switch (info.Operand)
            {
                case ILOperandKind.None:
                    break;
                case ILOperandKind.Int8:
                    codeBuilder.WriteSByte(checked((sbyte)(int)instruction.Operand!));
                    break;
                case ILOperandKind.UInt8:
                case ILOperandKind.ShortVariable:
                    codeBuilder.WriteByte(checked((byte)(int)instruction.Operand!));
                    break;
                case ILOperandKind.Variable:
                    codeBuilder.WriteUInt16(checked((ushort)(int)instruction.Operand!));
                    break;
                case ILOperandKind.Int32:
                    codeBuilder.WriteInt32((int)instruction.Operand!);
                    break;
                case ILOperandKind.Token:
                    encoder.Token((int)instruction.Operand!);
                    break;
                case ILOperandKind.UserString:
                    encoder.Token(MetadataTokens.GetToken(metadata.GetOrAddUserString((string)instruction.Operand!)));
                    break;
                case ILOperandKind.Int64:
                    codeBuilder.WriteInt64((long)instruction.Operand!);
                    break;
                case ILOperandKind.Float32:
                    codeBuilder.WriteSingle((float)instruction.Operand!);
                    break;
                case ILOperandKind.Float64:
                    codeBuilder.WriteDouble((double)instruction.Operand!);
                    break;
                default:
                    throw new NotSupportedException(info.Operand.ToString());
            }
        }

        if (endLabel is { } end)
        {
            encoder.MarkLabel(end);
        }

        if (codeBuilder.Count != codeSize)
            throw new InvalidOperationException($"Layout mismatch: expected {codeSize} bytes, encoded {codeBuilder.Count}");

        var computedMaxStack = MaxStackCalculator.Compute(body, opCodes, resolveCallSignature, methodReturnsValue);
        var maxStack = maxStackMode switch
        {
            MaxStackMode.Original => body.OriginalMaxStack,
            MaxStackMode.Max => Math.Max(body.OriginalMaxStack, computedMaxStack),
            _ => computedMaxStack,
        };

        var localSignature = body.OriginalLocalSignature;
        var attributes = body.InitLocals ? MethodBodyAttributes.InitLocals : MethodBodyAttributes.None;
        if (body.AddedLocals.Count > 0)
        {
            localSignature = metadata.AddStandaloneSignature(metadata.GetOrAddBlob(BuildLocalSignature(body)));
            if (body.OriginalLocalCount == 0)
            {
                // Verifiable code with locals requires InitLocals
                attributes = MethodBodyAttributes.InitLocals;
            }
        }

        var bodyOffset = bodyStream.AddMethodBody(encoder, maxStack, localSignature, attributes, hasLocalloc);
        return new EncodedMethodBody(body, bodyOffset, codeSize, maxStack, localSignature);

        LabelHandle Label(ILInstruction? instruction)
        {
            if (instruction is null)
            {
                endLabel ??= encoder.DefineLabel();
                return endLabel.Value;
            }

            instruction = body.GetEffectiveTarget(instruction);
            if (!labels.TryGetValue(instruction, out var label))
            {
                label = encoder.DefineLabel();
                labels.Add(instruction, label);
            }

            return label;
        }
    }

    /// <summary>Computes offsets and widens the short branches whose target is out of range. Returns the code size.</summary>
    private static int Layout(ILMethodBody body, ILOpCode[] opCodes)
    {
        var instructions = body.Instructions;
        while (true)
        {
            var offset = 0;
            for (var i = 0; i < instructions.Count; i++)
            {
                instructions[i].Offset = offset;
                offset += instructions[i].GetSize(opCodes[i]);
            }

            var changed = false;
            for (var i = 0; i < instructions.Count; i++)
            {
                var instruction = instructions[i];
                if (ILOpCodes.Get(opCodes[i]).Operand != ILOperandKind.ShortBranch)
                    continue;

                var target = body.GetEffectiveTarget(instruction.BranchTarget);
                if (target.Offset < 0 || !ReferenceEquals(instructions[target.Index], target))
                    throw new InvalidOperationException($"Branch target of {instruction} isn't part of the body");

                var distance = target.Offset - (instruction.Offset + instruction.GetSize(opCodes[i]));
                if (distance is < sbyte.MinValue or > sbyte.MaxValue)
                {
                    opCodes[i] = ILOpCodes.GetLongBranch(opCodes[i]);
                    changed = true;
                }
            }

            if (!changed)
                return offset;
        }
    }

    private static byte[] BuildLocalSignature(ILMethodBody body)
    {
        var builder = new BlobBuilder();
        builder.WriteByte(0x07); // LOCAL_SIG
        builder.WriteCompressedInteger(body.OriginalLocalCount + body.AddedLocals.Count);
        if (body.OriginalLocalSignatureBlob is { } original)
        {
            // Skip the header and the count, keep the original types as they are
            var position = 1;
            var first = original[position];
            position += (first & 0x80) == 0 ? 1 : (first & 0xC0) == 0x80 ? 2 : 4;
            builder.WriteBytes(original, position, original.Length - position);
        }

        foreach (var local in body.AddedLocals)
        {
            builder.WriteBytes(local);
        }

        return builder.ToArray();
    }
}
