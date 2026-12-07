using System.Reflection.Metadata;

namespace Meziantou.FuzzTesting.Metadata.IL;

/// <summary>Computes the max stack of a body by propagating the stack depth along the control flow.</summary>
internal static class MaxStackCalculator
{
    public static int Compute(ILMethodBody body, ILOpCode[] opCodes, Func<int, CallSignature> resolveCallSignature, bool methodReturnsValue)
    {
        var instructions = body.Instructions;
        if (instructions.Count == 0)
            return 0;

        var depths = new int[instructions.Count];
        Array.Fill(depths, -1);
        var worklist = new Stack<int>();
        var max = 0;

        Seed(0, 0);
        foreach (var region in body.ExceptionRegions)
        {
            var exceptionOnStack = region.Kind is ExceptionRegionKind.Catch or ExceptionRegionKind.Filter ? 1 : 0;
            Seed(body.GetEffectiveTarget(region.HandlerStart).Index, exceptionOnStack);
            if (region.FilterStart is not null)
            {
                Seed(body.GetEffectiveTarget(region.FilterStart).Index, 1);
            }

            Seed(body.GetEffectiveTarget(region.TryStart).Index, 0);
        }

        var next = 0;
        while (true)
        {
            while (worklist.Count > 0)
            {
                Propagate(worklist.Pop());
            }

            // Unreachable code still has to be valid: analyze it from an empty stack
            while (next < instructions.Count && depths[next] >= 0)
            {
                next++;
            }

            if (next >= instructions.Count)
                break;

            Seed(next, 0);
        }

        return max;

        void Seed(int index, int depth)
        {
            if (depths[index] < 0)
            {
                depths[index] = depth;
                max = Math.Max(max, depth);
                worklist.Push(index);
            }
        }

        void Propagate(int index)
        {
            var instruction = instructions[index];
            var opCode = opCodes[index];
            var info = ILOpCodes.Get(opCode);
            var depth = depths[index];
            var (pop, push) = GetStackEffect(instruction, opCode, info);
            var after = Math.Max(0, depth - pop) + push;
            max = Math.Max(max, after);

            switch (info.Operand)
            {
                case ILOperandKind.Branch or ILOperandKind.ShortBranch:
                    var target = body.GetEffectiveTarget(instruction.BranchTarget).Index;
                    Seed(target, opCode is ILOpCode.Leave or ILOpCode.Leave_s ? 0 : after);
                    break;
                case ILOperandKind.Switch:
                    foreach (var switchTarget in instruction.SwitchTargets)
                    {
                        Seed(body.GetEffectiveTarget(switchTarget).Index, after);
                    }

                    break;
            }

            if (!info.EndsBlock && index + 1 < instructions.Count)
            {
                Seed(index + 1, after);
            }
        }

        (int Pop, int Push) GetStackEffect(ILInstruction instruction, ILOpCode opCode, ILOpCodeInfo info)
        {
            switch (opCode)
            {
                case ILOpCode.Ret:
                    return (methodReturnsValue ? 1 : 0, 0);
                case ILOpCode.Call:
                case ILOpCode.Callvirt:
                    {
                        var signature = resolveCallSignature(instruction.Token);
                        return (signature.ParameterCount + (signature.HasImplicitThis ? 1 : 0), signature.ReturnsValue ? 1 : 0);
                    }

                case ILOpCode.Newobj:
                    {
                        var signature = resolveCallSignature(instruction.Token);
                        return (signature.ParameterCount, 1);
                    }

                case ILOpCode.Calli:
                    {
                        var signature = resolveCallSignature(instruction.Token);
                        return (signature.ParameterCount + (signature.HasImplicitThis ? 1 : 0) + 1, signature.ReturnsValue ? 1 : 0);
                    }

                case ILOpCode.Jmp:
                    return (0, 0);
                default:
                    return (Math.Max(info.Pop, 0), Math.Max(info.Push, 0));
            }
        }
    }
}
