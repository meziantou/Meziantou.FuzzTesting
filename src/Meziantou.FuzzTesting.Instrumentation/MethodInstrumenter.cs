using System.Reflection.Emit;
using Meziantou.FuzzTesting.Metadata.IL;

namespace Meziantou.FuzzTesting.Instrumentation;

/// <summary>Instruments the body of a method: a call to <c>Coverage.Hit(id)</c> at the start of each basic block.</summary>
internal sealed class MethodInstrumenter(InstrumentedMethod method)
{
    public void Instrument(InstrumentationMap map, bool instrumentComparisons, bool instrumentStates = false, ISet<string>? isolatedAssemblies = null)
    {
        // Find the leaders before modifying anything: insertions keep the instruction objects (an insertion "takes over"
        // the instruction it is inserted before), so leaders found on the original body are still right afterwards.
        var leaders = FindLeaders(method);

        if (instrumentComparisons)
        {
            new ComparisonInstrumenter(method, isolatedAssemblies).Instrument(map);
        }

        if (instrumentStates)
        {
            new StateInstrumenter(method).Instrument(map);
        }

        var hit = method.References.CoverageHit;
        foreach (var leader in leaders)
        {
            var offset = leader.OriginalOffset;
            var id = GetBlockId(method, leader);
            method.Body.InsertBefore(leader, redirectReferences: true, ILCode.Ldc(id), ILCode.Call(hit));
            map.Blocks.Add(method.CreatePoint(id, offset, kind: null));
        }
    }

    /// <summary>The id of the block that starts at <paramref name="leader"/> (the argument of <c>Coverage.Hit</c>).</summary>
    internal static int GetBlockId(InstrumentedMethod method, ILInstruction leader) => InstrumentationIds.Create(method.Mvid, method.Token, leader.OriginalOffset, InstrumentationIds.BlockSalt);

    internal static List<ILInstruction> FindLeaders(InstrumentedMethod method)
    {
        var instructions = method.Original;
        var leaders = new HashSet<ILInstruction>(ReferenceEqualityComparer.Instance) { instructions[0] };
        for (var i = 0; i < instructions.Length; i++)
        {
            var instruction = instructions[i];
            switch (instruction.Operand)
            {
                case ILInstruction target:
                    leaders.Add(target);
                    break;
                case ILInstruction[] targets:
                    leaders.UnionWith(targets);
                    break;
            }

            if (instruction.Info.FlowControl is FlowControl.Branch or FlowControl.Cond_Branch or FlowControl.Return or FlowControl.Throw && i + 1 < instructions.Length)
            {
                leaders.Add(instructions[i + 1]);
            }
        }

        foreach (var region in method.Body.ExceptionRegions)
        {
            AddIfNotNull(leaders, region.TryStart);
            AddIfNotNull(leaders, region.TryEnd);
            AddIfNotNull(leaders, region.HandlerStart);
            AddIfNotNull(leaders, region.HandlerEnd);
            AddIfNotNull(leaders, region.FilterStart);
        }

        // Keep the IL order so ids are assigned deterministically
        return instructions.Where(leaders.Contains).ToList();

        static void AddIfNotNull(HashSet<ILInstruction> set, ILInstruction? instruction)
        {
            if (instruction is not null)
                set.Add(instruction);
        }
    }
}
