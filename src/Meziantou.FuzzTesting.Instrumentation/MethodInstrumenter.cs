using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace Meziantou.FuzzTesting.Instrumentation;

/// <summary>Instruments the body of a method.</summary>
internal sealed class MethodInstrumenter
{
    private readonly MethodDefinition _method;
    private readonly RuntimeReferences _references;
    private readonly Guid _mvid;
    private readonly string _methodName;

    public MethodInstrumenter(MethodDefinition method, RuntimeReferences references, Guid mvid)
    {
        _method = method;
        _references = references;
        _mvid = mvid;
        _methodName = method.DeclaringType.FullName + "::" + method.Name;
    }

    public static bool CanInstrument(MethodDefinition method)
    {
        return method.HasBody && method.Body.Instructions.Count > 0 && !method.IsAbstract && !method.IsRuntime && !method.IsInternalCall && !method.IsPInvokeImpl;
    }

    public void Instrument(InstrumentationMap map, bool instrumentComparisons)
    {
        var body = _method.Body;
        body.SimplifyMacros();

        // Find the leaders before modifying anything: the instrumentation keeps instruction objects,
        // so leaders found on the original body are still the right instructions afterwards.
        var leaders = FindLeaders(body);
        var originalOffsets = body.Instructions.ToDictionary(i => i, i => i.Offset);

        if (instrumentComparisons)
        {
            var comparisons = new ComparisonInstrumenter(_method, _references, _mvid, _methodName);
            comparisons.Instrument(map);
        }

        var il = body.GetILProcessor();
        foreach (var leader in leaders)
        {
            var offset = originalOffsets[leader];
            var id = InstrumentationIds.Create(_mvid, _method.MetadataToken.ToInt32(), offset, InstrumentationIds.BlockSalt);
            InsertBefore(il, leader, [Instruction.Create(OpCodes.Ldc_I4, id), Instruction.Create(OpCodes.Call, _references.CoverageHit)]);
            map.Blocks.Add(CreatePoint(id, offset, kind: null));
        }

        body.OptimizeMacros();
    }

    /// <summary>
    /// Inserts <paramref name="instructions"/> before <paramref name="target"/> so that branches, exception handlers and
    /// sequence points that referenced <paramref name="target"/> now reference the first inserted instruction.
    /// </summary>
    /// <remarks>
    /// The <paramref name="target"/> instruction object becomes the first inserted instruction and a copy of the original
    /// instruction is added after the inserted ones. This keeps every reference to the instruction object valid.
    /// </remarks>
    /// <returns>The instruction that now holds the original opcode and operand.</returns>
    internal static Instruction InsertBefore(ILProcessor il, Instruction target, IReadOnlyList<Instruction> instructions)
    {
        var original = Instruction.Create(OpCodes.Nop);
        original.OpCode = target.OpCode;
        original.Operand = target.Operand;

        target.OpCode = instructions[0].OpCode;
        target.Operand = instructions[0].Operand;

        var previous = target;
        for (var i = 1; i < instructions.Count; i++)
        {
            il.InsertAfter(previous, instructions[i]);
            previous = instructions[i];
        }

        il.InsertAfter(previous, original);
        return original;
    }

    internal InstrumentationPoint CreatePoint(int id, int ilOffset, string? kind)
    {
        var point = new InstrumentationPoint { Id = id, Method = _methodName, ILOffset = ilOffset, Kind = kind };
        if (_method.DebugInformation.HasSequencePoints)
        {
            SequencePoint? best = null;
            foreach (var sequencePoint in _method.DebugInformation.SequencePoints)
            {
                if (sequencePoint.IsHidden || sequencePoint.Offset > ilOffset)
                    continue;

                if (best is null || sequencePoint.Offset > best.Offset)
                {
                    best = sequencePoint;
                }
            }

            if (best is not null)
            {
                point.Document = best.Document.Url;
                point.Line = best.StartLine;
            }
        }

        return point;
    }

    private static List<Instruction> FindLeaders(MethodBody body)
    {
        var leaders = new HashSet<Instruction> { body.Instructions[0] };
        foreach (var instruction in body.Instructions)
        {
            switch (instruction.Operand)
            {
                case Instruction target:
                    leaders.Add(target);
                    break;
                case Instruction[] targets:
                    foreach (var target in targets)
                        leaders.Add(target);
                    break;
            }

            var flow = instruction.OpCode.FlowControl;
            if (flow is FlowControl.Branch or FlowControl.Cond_Branch or FlowControl.Return or FlowControl.Throw && instruction.Next is not null)
            {
                leaders.Add(instruction.Next!);
            }
        }

        foreach (var handler in body.ExceptionHandlers)
        {
            AddIfNotNull(leaders, handler.TryStart);
            AddIfNotNull(leaders, handler.TryEnd);
            AddIfNotNull(leaders, handler.HandlerStart);
            AddIfNotNull(leaders, handler.HandlerEnd);
            AddIfNotNull(leaders, handler.FilterStart);
        }

        // Keep the IL order so ids are assigned deterministically
        return body.Instructions.Where(leaders.Contains).ToList();

        static void AddIfNotNull(HashSet<Instruction> set, Instruction? instruction)
        {
            if (instruction is not null)
                set.Add(instruction);
        }
    }
}
