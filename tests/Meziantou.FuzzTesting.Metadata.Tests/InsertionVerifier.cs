using System.Buffers.Binary;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using Meziantou.FuzzTesting.Metadata.IL;

namespace Meziantou.FuzzTesting.Metadata.Tests;

/// <summary>Checks a rewritten assembly against its original, knowing where the probes were inserted.</summary>
/// <remarks>
/// Every original instruction must be found in order, preceded by the probe when it got one. Branches, region
/// boundaries and sequence points that referenced an instruction with a probe must now reference the probe.
/// </remarks>
internal static class InsertionVerifier
{
    private static readonly Guid AsyncMethodSteppingInformation = new("54FD2AC5-E925-401A-9C2A-F94F171072F8");
    private static readonly Guid StateMachineHoistedLocalScopes = new("6DA9A61E-F8C7-4874-BE62-68BC5630DF71");

    public static InsertionStats Verify(PEReader original, PEReader rewritten, ProbeInserter inserter, MetadataReader? originalPdb, MetadataReader? rewrittenPdb)
    {
        var originalReader = original.GetMetadataReader(MetadataReaderOptions.None);
        var rewrittenReader = rewritten.GetMetadataReader(MetadataReaderOptions.None);
        var stats = new InsertionStats();
        var offsetMaps = new Dictionary<MethodDefinitionHandle, Func<int, int>>();
        foreach (var handle in originalReader.MethodDefinitions)
        {
            var originalMethod = originalReader.GetMethodDefinition(handle);
            if (originalMethod.RelativeVirtualAddress == 0)
                continue;

            var token = MetadataTokens.GetToken(handle);
            var originalBody = ILMethodBody.Decode(originalReader, handle, original.GetMethodBody(originalMethod.RelativeVirtualAddress));
            var rewrittenBlock = rewritten.GetMethodBody(rewrittenReader.GetMethodDefinition(handle).RelativeVirtualAddress);
            var rewrittenBody = ILMethodBody.Decode(rewrittenReader, handle, rewrittenBlock);
            var probed = inserter.Probed[token];
            var ori = originalBody.Instructions;
            var rew = rewrittenBody.Instructions;

            if (inserter.AddedLocals.TryGetValue(token, out var addedLocal))
            {
                Assert.Equal(originalBody.OriginalLocalCount, addedLocal);
                Assert.Equal(addedLocal + 1, rewrittenBody.OriginalLocalCount);
                Assert.True(rewrittenBlock.LocalVariablesInitialized || ori.Count == 0 || originalBody.OriginalLocalCount > 0, $"0x{token:X8}: InitLocals must be set when locals are added");
            }

            // Instructions
            var head = new int[ori.Count];
            var mapped = new int[ori.Count];
            var position = 0;
            for (var k = 0; k < ori.Count; k++)
            {
                head[k] = position;
                if (probed.Contains(ori[k].OriginalOffset))
                {
                    foreach (var opCode in inserter.Pattern)
                    {
                        Assert.True(position < rew.Count, $"0x{token:X8}: body ends inside a probe");
                        Assert.True(rew[position].OpCode == opCode, $"0x{token:X8}: probe expected before {ori[k]}, found {rew[position]}");
                        if (opCode == ILOpCode.Call)
                        {
                            Assert.Equal(inserter.HitToken, rew[position].Token);
                        }
                        else if (opCode is ILOpCode.Stloc or ILOpCode.Ldloc)
                        {
                            Assert.Equal(addedLocal, (int)rew[position].Operand!);
                        }

                        position++;
                    }

                    stats.Probes++;
                }

                Assert.True(position < rew.Count, $"0x{token:X8}: {ori[k]} is missing");
                AssertSameInstruction(token, ori[k], rew[position]);
                if (ori[k].OpCode != rew[position].OpCode)
                {
                    stats.WidenedBranches++;
                }

                mapped[k] = position;
                position++;
            }

            Assert.True(position == rew.Count, $"0x{token:X8}: {rew.Count - position} unexpected instructions at the end");

            var originalIndex = Index(ori);
            var rewrittenIndex = Index(rew);

            // Branches land on the probe of their target
            for (var k = 0; k < ori.Count; k++)
            {
                switch (ori[k].Operand)
                {
                    case ILInstruction target:
                        Assert.True(head[originalIndex[target]] == rewrittenIndex[rew[mapped[k]].BranchTarget], $"0x{token:X8}: branch {ori[k]} doesn't land on the probe of its target");
                        stats.Branches++;
                        break;
                    case ILInstruction[] targets:
                        var rewrittenTargets = rew[mapped[k]].SwitchTargets;
                        Assert.Equal(targets.Length, rewrittenTargets.Length);
                        for (var t = 0; t < targets.Length; t++)
                        {
                            Assert.True(head[originalIndex[targets[t]]] == rewrittenIndex[rewrittenTargets[t]], $"0x{token:X8}: switch target {t} of {ori[k]} is wrong");
                        }

                        stats.Branches += targets.Length;
                        break;
                }
            }

            // Exception regions
            Assert.Equal(originalBody.ExceptionRegions.Count, rewrittenBody.ExceptionRegions.Count);
            for (var r = 0; r < originalBody.ExceptionRegions.Count; r++)
            {
                var o = originalBody.ExceptionRegions[r];
                var n = rewrittenBody.ExceptionRegions[r];
                Assert.Equal(o.Kind, n.Kind);
                Assert.Equal(o.CatchType, n.CatchType);
                Boundary(o.TryStart, n.TryStart, "try start");
                Boundary(o.TryEnd, n.TryEnd, "try end");
                Boundary(o.HandlerStart, n.HandlerStart, "handler start");
                Boundary(o.HandlerEnd, n.HandlerEnd, "handler end");
                Boundary(o.FilterStart, n.FilterStart, "filter start");
                stats.Regions++;
            }

            // Original offset → offset of the code that replaced it (the probe when there is one)
            var byOffset = new Dictionary<int, int>();
            for (var k = 0; k < ori.Count; k++)
            {
                byOffset[ori[k].OriginalOffset] = rew[head[k]].OriginalOffset;
            }

            var originalSize = originalBody.OriginalCodeSize;
            var rewrittenSize = rewrittenBody.OriginalCodeSize;
            offsetMaps[handle] = offset => offset == originalSize ? rewrittenSize : byOffset[offset];
            stats.Methods++;

            void Boundary(ILInstruction? expected, ILInstruction? actual, string what)
            {
                if (expected is null)
                {
                    Assert.True(actual is null, $"0x{token:X8}: {what} should be the end of the body");
                    return;
                }

                Assert.True(actual is not null && head[originalIndex[expected]] == rewrittenIndex[actual], $"0x{token:X8}: {what} of a region moved");
            }
        }

        if (originalPdb is not null)
        {
            Assert.NotNull(rewrittenPdb);
            VerifyPdb(originalPdb, rewrittenPdb, offsetMaps, stats);
        }

        return stats;
    }

    private static void VerifyPdb(MetadataReader originalPdb, MetadataReader rewrittenPdb, Dictionary<MethodDefinitionHandle, Func<int, int>> maps, InsertionStats stats)
    {
        foreach (var handle in originalPdb.MethodDebugInformation)
        {
            var method = handle.ToDefinitionHandle();
            var originalPoints = originalPdb.GetMethodDebugInformation(handle).GetSequencePoints().ToList();
            var rewrittenPoints = rewrittenPdb.GetMethodDebugInformation(handle).GetSequencePoints().ToList();
            Assert.Equal(originalPoints.Count, rewrittenPoints.Count);
            if (originalPoints.Count == 0)
                continue;

            var map = maps[method];
            for (var i = 0; i < originalPoints.Count; i++)
            {
                var expected = MetadataDump.DescribeSequencePoint(originalPdb, originalPoints[i], map(originalPoints[i].Offset));
                var actual = MetadataDump.DescribeSequencePoint(rewrittenPdb, rewrittenPoints[i], rewrittenPoints[i].Offset);
                Assert.Equal(expected, actual);
                stats.SequencePoints++;
            }
        }

        var originalScopes = originalPdb.LocalScopes.Select(originalPdb.GetLocalScope).ToList();
        var rewrittenScopes = rewrittenPdb.LocalScopes.Select(rewrittenPdb.GetLocalScope).ToList();
        Assert.Equal(originalScopes.Count, rewrittenScopes.Count);
        for (var i = 0; i < originalScopes.Count; i++)
        {
            var map = maps[originalScopes[i].Method];
            Assert.Equal(originalScopes[i].Method, rewrittenScopes[i].Method);
            Assert.Equal(map(originalScopes[i].StartOffset), rewrittenScopes[i].StartOffset);
            Assert.Equal(map(originalScopes[i].EndOffset), rewrittenScopes[i].EndOffset);
            Assert.Equal(originalScopes[i].GetLocalVariables().Count, rewrittenScopes[i].GetLocalVariables().Count);
            stats.LocalScopes++;
        }

        // Custom debug information holding IL offsets
        var originalCdis = Cdis(originalPdb);
        var rewrittenCdis = Cdis(rewrittenPdb);
        foreach (var ((parent, kind), value) in originalCdis)
        {
            if (kind != AsyncMethodSteppingInformation && kind != StateMachineHoistedLocalScopes)
                continue;

            var map = maps[(MethodDefinitionHandle)parent];
            var actual = rewrittenCdis[(parent, kind)];
            Assert.Equal(value.Length, actual.Length);
            if (kind == StateMachineHoistedLocalScopes)
            {
                for (var position = 0; position < value.Length; position += 8)
                {
                    var start = BinaryPrimitives.ReadInt32LittleEndian(value.AsSpan(position));
                    var length = BinaryPrimitives.ReadInt32LittleEndian(value.AsSpan(position + 4));
                    if (start == 0 && length == 0)
                        continue;

                    Assert.Equal(map(start), BinaryPrimitives.ReadInt32LittleEndian(actual.AsSpan(position)));
                    Assert.Equal(map(start + length) - map(start), BinaryPrimitives.ReadInt32LittleEndian(actual.AsSpan(position + 4)));
                }
            }
            else
            {
                var catchHandler = BinaryPrimitives.ReadInt32LittleEndian(value);
                Assert.Equal(catchHandler == 0 ? 0 : map(catchHandler - 1) + 1, BinaryPrimitives.ReadInt32LittleEndian(actual));
                for (var position = 4; position + 8 < value.Length;)
                {
                    Assert.Equal(map(BinaryPrimitives.ReadInt32LittleEndian(value.AsSpan(position))), BinaryPrimitives.ReadInt32LittleEndian(actual.AsSpan(position)));
                    Assert.Equal(map(BinaryPrimitives.ReadInt32LittleEndian(value.AsSpan(position + 4))), BinaryPrimitives.ReadInt32LittleEndian(actual.AsSpan(position + 4)));
                    var first = value[position + 8];
                    position += 8 + ((first & 0x80) == 0 ? 1 : (first & 0xC0) == 0x80 ? 2 : 4);
                }
            }

            stats.OffsetCustomDebugInformation++;
        }
    }

    private static Dictionary<(EntityHandle Parent, Guid Kind), byte[]> Cdis(MetadataReader pdb)
    {
        var result = new Dictionary<(EntityHandle, Guid), byte[]>();
        foreach (var handle in pdb.CustomDebugInformation)
        {
            var information = pdb.GetCustomDebugInformation(handle);
            result[(information.Parent, pdb.GetGuid(information.Kind))] = pdb.GetBlobBytes(information.Value);
        }

        return result;
    }

    private static Dictionary<ILInstruction, int> Index(List<ILInstruction> instructions)
    {
        var result = new Dictionary<ILInstruction, int>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < instructions.Count; i++)
        {
            result.Add(instructions[i], i);
        }

        return result;
    }

    private static void AssertSameInstruction(int token, ILInstruction expected, ILInstruction actual)
    {
        Assert.True(ILOpCodes.GetLongBranch(expected.OpCode) == ILOpCodes.GetLongBranch(actual.OpCode), $"0x{token:X8}: expected {expected}, found {actual}");
        if (expected.Operand is ILInstruction or ILInstruction[])
            return;

        Assert.True(Equals(expected.Operand, actual.Operand), $"0x{token:X8}: operand of {expected} changed to {actual}");
    }
}

internal sealed class InsertionStats
{
    public int Methods { get; set; }
    public int Probes { get; set; }
    public int Branches { get; set; }
    public int WidenedBranches { get; set; }
    public int Regions { get; set; }
    public int SequencePoints { get; set; }
    public int LocalScopes { get; set; }
    public int OffsetCustomDebugInformation { get; set; }

    public override string ToString() => $"{Methods} methods, {Probes} probes, {Branches} branch targets, {WidenedBranches} short branches widened, {Regions} regions, {SequencePoints} sequence points, {LocalScopes} local scopes, {OffsetCustomDebugInformation} async/hoisted-scope CDIs";
}
