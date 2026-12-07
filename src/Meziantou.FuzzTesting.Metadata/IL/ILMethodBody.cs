using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;

namespace Meziantou.FuzzTesting.Metadata.IL;

/// <summary>Editable model of a method body: instructions, exception regions and locals.</summary>
public sealed class ILMethodBody
{
    // An inserted block "takes over" the instruction it was inserted before: branches, region boundaries and
    // sequence points that referenced the instruction now start at the inserted block.
    private readonly Dictionary<ILInstruction, ILInstruction> _redirects = new(ReferenceEqualityComparer.Instance);
    private readonly List<byte[]> _addedLocals = [];

    private ILMethodBody(MethodDefinitionHandle method)
    {
        Method = method;
    }

    public MethodDefinitionHandle Method { get; }

    public List<ILInstruction> Instructions { get; } = [];

    public List<ILExceptionRegion> ExceptionRegions { get; } = [];

    public int OriginalMaxStack { get; private set; }

    public int OriginalCodeSize { get; private set; }

    public bool InitLocals { get; set; }

    public StandaloneSignatureHandle OriginalLocalSignature { get; private set; }

    public int OriginalLocalCount { get; private set; }

    internal byte[]? OriginalLocalSignatureBlob { get; private set; }

    internal IReadOnlyList<byte[]> AddedLocals => _addedLocals;

    internal bool HasRedirects => _redirects.Count > 0;

    /// <summary>Decodes a method body. Branch targets, switch targets and region boundaries become instruction references.</summary>
    public static ILMethodBody Decode(MetadataReader reader, MethodDefinitionHandle method, MethodBodyBlock body)
    {
        var result = new ILMethodBody(method)
        {
            OriginalMaxStack = body.MaxStack,
            InitLocals = body.LocalVariablesInitialized,
            OriginalLocalSignature = body.LocalSignature,
        };

        if (!body.LocalSignature.IsNil)
        {
            var blob = reader.GetBlobBytes(reader.GetStandaloneSignature(body.LocalSignature).Signature);
            var blobReader = reader.GetBlobReader(reader.GetStandaloneSignature(body.LocalSignature).Signature);
            var header = blobReader.ReadSignatureHeader();
            if (header.Kind != SignatureKind.LocalVariables)
                throw new BadImageFormatException($"Method 0x{MetadataTokens.GetToken(method):X8}: the local signature isn't a LOCAL_SIG");

            result.OriginalLocalSignatureBlob = blob;
            result.OriginalLocalCount = blobReader.ReadCompressedInteger();
        }

        var il = body.GetILReader();
        result.OriginalCodeSize = il.Length;
        var byOffset = new Dictionary<int, ILInstruction>();
        var pendingBranches = new List<(ILInstruction Instruction, int[] Targets)>();
        while (il.RemainingBytes > 0)
        {
            var offset = il.Offset;
            ushort value = il.ReadByte();
            if (value == 0xFE)
            {
                value = (ushort)(0xFE00 | il.ReadByte());
            }

            if (!ILOpCodes.TryGet(value, out var info))
                throw new BadImageFormatException($"Method 0x{MetadataTokens.GetToken(method):X8}: unknown opcode 0x{value:X4} at IL_{offset:X4}");

            object? operand;
            int[]? branchTargets = null;
            switch (info.Operand)
            {
                case ILOperandKind.None:
                    operand = null;
                    break;
                case ILOperandKind.Int8:
                    operand = (int)il.ReadSByte();
                    break;
                case ILOperandKind.UInt8:
                case ILOperandKind.ShortVariable:
                    operand = (int)il.ReadByte();
                    break;
                case ILOperandKind.Variable:
                    operand = (int)il.ReadUInt16();
                    break;
                case ILOperandKind.Int32:
                case ILOperandKind.Token:
                    operand = il.ReadInt32();
                    break;
                case ILOperandKind.Int64:
                    operand = il.ReadInt64();
                    break;
                case ILOperandKind.Float32:
                    operand = il.ReadSingle();
                    break;
                case ILOperandKind.Float64:
                    operand = il.ReadDouble();
                    break;
                case ILOperandKind.UserString:
                    var token = il.ReadInt32();
                    if ((token >>> 24) != 0x70)
                        throw new BadImageFormatException($"Method 0x{MetadataTokens.GetToken(method):X8}: ldstr operand 0x{token:X8} isn't a user string");

                    operand = reader.GetUserString(MetadataTokens.UserStringHandle(token & 0xFFFFFF));
                    break;
                case ILOperandKind.ShortBranch:
                    var shortDelta = il.ReadSByte();
                    branchTargets = [il.Offset + shortDelta];
                    operand = null;
                    break;
                case ILOperandKind.Branch:
                    var delta = il.ReadInt32();
                    branchTargets = [il.Offset + delta];
                    operand = null;
                    break;
                case ILOperandKind.Switch:
                    var count = il.ReadUInt32();
                    if (count > il.RemainingBytes / 4)
                        throw new BadImageFormatException($"Method 0x{MetadataTokens.GetToken(method):X8}: switch at IL_{offset:X4} is truncated");

                    var deltas = new int[count];
                    for (var i = 0; i < deltas.Length; i++)
                    {
                        deltas[i] = il.ReadInt32();
                    }

                    var baseOffset = il.Offset;
                    branchTargets = Array.ConvertAll(deltas, d => baseOffset + d);
                    operand = null;
                    break;
                default:
                    throw new NotSupportedException(info.Operand.ToString());
            }

            var instruction = ILInstruction.Decoded(info.Code, operand, offset);
            result.Instructions.Add(instruction);
            byOffset.Add(offset, instruction);
            if (branchTargets is not null)
            {
                pendingBranches.Add((instruction, branchTargets));
            }
        }

        foreach (var (instruction, targets) in pendingBranches)
        {
            var resolved = Array.ConvertAll(targets, target => Resolve(target, instruction));
            instruction.Operand = instruction.OpCode == ILOpCode.Switch ? resolved : resolved[0];
        }

        foreach (var region in body.ExceptionRegions)
        {
            result.ExceptionRegions.Add(new ILExceptionRegion
            {
                Kind = region.Kind,
                TryStart = Resolve(region.TryOffset, null),
                TryEnd = ResolveEnd(region.TryOffset + region.TryLength),
                HandlerStart = Resolve(region.HandlerOffset, null),
                HandlerEnd = ResolveEnd(region.HandlerOffset + region.HandlerLength),
                FilterStart = region.Kind == ExceptionRegionKind.Filter ? Resolve(region.FilterOffset, null) : null,
                CatchType = region.Kind == ExceptionRegionKind.Catch ? region.CatchType : default,
            });
        }

        return result;

        ILInstruction Resolve(int offset, ILInstruction? from)
        {
            if (byOffset.TryGetValue(offset, out var target))
                return target;

            var source = from is null ? "an exception region" : $"IL_{from.OriginalOffset:X4}";
            throw new BadImageFormatException($"Method 0x{MetadataTokens.GetToken(method):X8}: {source} targets IL_{offset:X4}, which isn't an instruction boundary");
        }

        ILInstruction? ResolveEnd(int offset) => offset == result.OriginalCodeSize ? null : Resolve(offset, null);
    }

    /// <summary>Follows the redirections created by <see cref="InsertBefore(ILInstruction, ILInstruction[])"/>.</summary>
    public ILInstruction GetEffectiveTarget(ILInstruction instruction)
    {
        while (_redirects.TryGetValue(instruction, out var head))
        {
            instruction = head;
        }

        return instruction;
    }

    /// <summary>Inserts instructions before <paramref name="target"/>. They take over <paramref name="target"/>: branches, exception region boundaries and sequence points that pointed to it now point to the first inserted instruction.</summary>
    public void InsertBefore(ILInstruction target, params ILInstruction[] instructions) => InsertBefore(target, redirectReferences: true, instructions);

    /// <summary>Inserts instructions before <paramref name="target"/>.</summary>
    /// <param name="target">Instruction to insert before.</param>
    /// <param name="redirectReferences">
    /// <see langword="true"/> to take over <paramref name="target"/>: the code is inserted before the code that already took
    /// it over (if any), and the branches, region boundaries and sequence points that pointed to it now point to the first
    /// inserted instruction. <see langword="false"/> to insert the code right before <paramref name="target"/> without
    /// redirecting anything (it's then reachable only by falling through from the previous instruction).
    /// </param>
    /// <param name="instructions">Instructions to insert.</param>
    public void InsertBefore(ILInstruction target, bool redirectReferences, params ILInstruction[] instructions)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(instructions);
        if (instructions.Length == 0)
            return;

        var position = redirectReferences ? GetEffectiveTarget(target) : target;
        var index = Instructions.IndexOf(position);
        if (index < 0)
            throw new ArgumentException("The instruction isn't part of the body", nameof(target));

        Instructions.InsertRange(index, instructions);
        if (redirectReferences)
        {
            _redirects.Add(position, instructions[0]);
        }
    }

    /// <summary>Inserts instructions after <paramref name="target"/>. Nothing is redirected.</summary>
    public void InsertAfter(ILInstruction target, params ILInstruction[] instructions)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(instructions);
        var index = Instructions.IndexOf(target);
        if (index < 0)
            throw new ArgumentException("The instruction isn't part of the body", nameof(target));

        Instructions.InsertRange(index + 1, instructions);
    }

    /// <summary>Appends a local variable. The local variable signature is extended when the body is encoded.</summary>
    /// <param name="encodeType">Writes the type of the local (e.g. <c>e =&gt; e.Int32()</c>).</param>
    /// <returns>The index of the new local.</returns>
    public int AddLocal(Action<SignatureTypeEncoder> encodeType)
    {
        ArgumentNullException.ThrowIfNull(encodeType);
        var builder = new BlobBuilder();
        encodeType(new SignatureTypeEncoder(builder));
        _addedLocals.Add(builder.ToArray());
        return OriginalLocalCount + _addedLocals.Count - 1;
    }

    /// <summary>Instructions that start a basic block: the first one, branch targets, instructions following a branch, and exception region boundaries.</summary>
    public IReadOnlyList<ILInstruction> GetBasicBlockStarts()
    {
        var starts = new HashSet<ILInstruction>(ReferenceEqualityComparer.Instance);
        if (Instructions.Count == 0)
            return [];

        starts.Add(Instructions[0]);
        for (var i = 0; i < Instructions.Count; i++)
        {
            var instruction = Instructions[i];
            var info = instruction.Info;
            switch (instruction.Operand)
            {
                case ILInstruction target:
                    starts.Add(target);
                    break;
                case ILInstruction[] targets:
                    starts.UnionWith(targets);
                    break;
            }

            if (info.Flow is ILFlowKind.Branch or ILFlowKind.ConditionalBranch or ILFlowKind.Return or ILFlowKind.Throw && i + 1 < Instructions.Count)
            {
                starts.Add(Instructions[i + 1]);
            }
        }

        foreach (var region in ExceptionRegions)
        {
            starts.Add(region.TryStart);
            starts.Add(region.HandlerStart);
            if (region.TryEnd is not null)
                starts.Add(region.TryEnd);

            if (region.HandlerEnd is not null)
                starts.Add(region.HandlerEnd);

            if (region.FilterStart is not null)
                starts.Add(region.FilterStart);
        }

        return Instructions.Where(starts.Contains).ToImmutableArray();
    }
}
