using Meziantou.FuzzTesting.Runtime;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace Meziantou.FuzzTesting.Instrumentation;

/// <summary>
/// Instruments a method for concolic execution: calls to <see cref="Symbolic"/> keep a shadow of the arguments, the
/// locals and the evaluation stack (one slot each, at a position known from the stack depth), integer operations are
/// replaced by hooks that compute the result and its expression, and branches on integers are recorded.
/// </summary>
/// <remarks>
/// Only 32 and 64-bit integers are tracked. Other values (floats, references, native integers, structs) are concrete:
/// an instruction that is not modeled and pushes an integer clears its slot.
/// </remarks>
internal sealed class SymbolicInstrumenter
{
    internal const string FuzzInputTypeName = "Meziantou.FuzzTesting.FuzzInput";
    internal const uint SiteSalt = 0xC2B2AE35;

    private static readonly Dictionary<string, (int Width, bool Signed)> InputReadMethods = new(StringComparer.Ordinal)
    {
        ["ReadByte"] = (8, false),
        ["ReadSByte"] = (8, true),
        ["ReadInt16"] = (16, true),
        ["ReadUInt16"] = (16, false),
        ["ReadChar"] = (16, false),
        ["ReadInt32"] = (32, true),
        ["ReadUInt32"] = (32, false),
        ["ReadInt64"] = (64, true),
        ["ReadUInt64"] = (64, false),
        ["ReadInt32InRange"] = (64, true),
        ["ReadInt64InRange"] = (64, true),
    };

    private static readonly HashSet<string> InputBytesMethods = new(StringComparer.Ordinal) { "ReadBytes", "ReadRemainingBytes", "ReadVariableLengthBytes" };

    private readonly MethodDefinition _method;
    private readonly SymbolicReferences _hooks;
    private readonly Guid _mvid;
    private readonly Func<int, int, string?, InstrumentationPoint> _createPoint;
    private readonly int _argumentCount;
    private readonly int _stackBase;

    private Dictionary<Instruction, StackType[]> _states = null!;
    private Dictionary<Instruction, int> _offsets = null!;
    private Dictionary<Instruction, Instruction?> _originalNext = null!;
    private VariableDefinition _frame = null!;
    private VariableDefinition? _temporary32;
    private VariableDefinition? _temporary64;
    private InstrumentationMap _map = null!;

    public SymbolicInstrumenter(MethodDefinition method, RuntimeReferences references, Guid mvid, Func<int, int, string?, InstrumentationPoint> createPoint)
    {
        _method = method;
        _hooks = references.Symbolic;
        _mvid = mvid;
        _createPoint = createPoint;
        _argumentCount = method.Parameters.Count + (method.HasThis ? 1 : 0);
        _stackBase = _argumentCount + method.Body.Variables.Count;
    }

    /// <summary>Instruments the method. Returns <see langword="false"/> if its IL can't be analyzed (the method is left unchanged).</summary>
    public bool Instrument(InstrumentationMap map)
    {
        _map = map;
        var body = _method.Body;
        body.SimplifyMacros();
        var states = StackTypeAnalyzer.Analyze(_method);
        if (states is null || states.Count == 0)
        {
            body.OptimizeMacros();
            return false;
        }

        _states = states;
        _offsets = body.Instructions.ToDictionary(i => i, i => i.Offset);
        _originalNext = body.Instructions.ToDictionary(i => i, Instruction? (i) => i.Next);
        var frameSize = _stackBase + states.Values.Max(s => s.Length) + 2;
        var methodKey = Symbolic.GetMethodKey(_method.Name, _argumentCount);
        _frame = new VariableDefinition(_hooks.Int32);
        body.Variables.Add(_frame);

        var il = body.GetILProcessor();
        foreach (var instruction in body.Instructions.ToList())
        {
            if (instruction.OpCode.OpCodeType == OpCodeType.Prefix || !states.TryGetValue(instruction, out var stack))
                continue;

            Rewrite(il, instruction, stack);
        }

        // Exception handlers: drop the frames of the methods the exception went through
        foreach (var handler in body.ExceptionHandlers)
        {
            foreach (var start in new[] { handler.FilterStart, handler.HandlerStart }.Distinct())
            {
                if (start is not null)
                {
                    MethodInstrumenter.InsertBefore(il, start, [Instruction.Create(OpCodes.Ldloc, _frame), Instruction.Create(OpCodes.Call, _hooks.Restore)]);
                }
            }
        }

        // Entry: not a branch target, so loops starting at the first instruction don't enter again
        var first = body.Instructions[0];
        il.InsertBefore(first, Instruction.Create(OpCodes.Ldc_I4, _argumentCount));
        il.InsertBefore(first, Instruction.Create(OpCodes.Ldc_I4, frameSize));
        il.InsertBefore(first, Instruction.Create(OpCodes.Ldc_I4, methodKey));
        il.InsertBefore(first, Instruction.Create(OpCodes.Call, _hooks.Enter));
        il.InsertBefore(first, Instruction.Create(OpCodes.Stloc, _frame));
        body.InitLocals = true;
        body.OptimizeMacros();
        return true;
    }

    private void Rewrite(ILProcessor il, Instruction instruction, StackType[] stack)
    {
        var depth = stack.Length;
        var code = instruction.OpCode.Code;
        switch (code)
        {
            case Code.Ldarg:
                {
                    var argument = GetArgumentIndex((ParameterDefinition)instruction.Operand);
                    if (IsInteger(GetArgumentType((ParameterDefinition)instruction.Operand)))
                        After(il, instruction, Copy(argument, Slot(depth)));

                    return;
                }

            case Code.Starg:
                {
                    var parameter = (ParameterDefinition)instruction.Operand;
                    if (IsInteger(GetArgumentType(parameter)))
                        Before(il, instruction, Copy(Slot(depth - 1), GetArgumentIndex(parameter)));

                    return;
                }

            case Code.Ldloc:
                {
                    var variable = (VariableDefinition)instruction.Operand;
                    if (IsInteger(StackTypeAnalyzer.FromType(variable.VariableType)))
                        After(il, instruction, Copy(_argumentCount + variable.Index, Slot(depth)));

                    return;
                }

            case Code.Stloc:
                {
                    var variable = (VariableDefinition)instruction.Operand;
                    if (IsInteger(StackTypeAnalyzer.FromType(variable.VariableType)))
                        Before(il, instruction, Copy(Slot(depth - 1), _argumentCount + variable.Index));

                    return;
                }

            case Code.Ldarga:
                Before(il, instruction, Clear(GetArgumentIndex((ParameterDefinition)instruction.Operand)));
                return;

            case Code.Ldloca:
                Before(il, instruction, Clear(_argumentCount + ((VariableDefinition)instruction.Operand).Index));
                return;

            case Code.Dup:
                if (IsInteger(stack[^1]))
                    After(il, instruction, Copy(Slot(depth - 1), Slot(depth)));

                return;

            case Code.Add or Code.Add_Ovf or Code.Add_Ovf_Un or Code.Sub or Code.Sub_Ovf or Code.Sub_Ovf_Un or Code.Mul or Code.Mul_Ovf or Code.Mul_Ovf_Un
                or Code.Div or Code.Div_Un or Code.Rem or Code.Rem_Un or Code.And or Code.Or or Code.Xor:
                if (TryGetSameIntegerType(stack, out var binaryType) && !IsPrefixed(instruction))
                {
                    Replace(il, instruction, [Ldc(Slot(depth - 2)), Ldc((int)GetInstruction(code)), Call(binaryType == StackType.Int32 ? _hooks.Binary32 : _hooks.Binary64)]);
                }
                else
                {
                    ClearPushed(il, instruction, stack);
                }

                return;

            case Code.Shl or Code.Shr or Code.Shr_Un:
                if (stack.Length >= 2 && IsInteger(stack[^2]) && stack[^1] == StackType.Int32)
                {
                    Replace(il, instruction, [Ldc(Slot(depth - 2)), Ldc((int)GetInstruction(code)), Call(stack[^2] == StackType.Int32 ? _hooks.Shift32 : _hooks.Shift64)]);
                }
                else
                {
                    ClearPushed(il, instruction, stack);
                }

                return;

            case Code.Neg or Code.Not:
                if (IsInteger(stack[^1]))
                {
                    Replace(il, instruction, [Ldc(Slot(depth - 1)), Ldc((int)GetInstruction(code)), Call(stack[^1] == StackType.Int32 ? _hooks.Unary32 : _hooks.Unary64)]);
                }
                else
                {
                    ClearPushed(il, instruction, stack);
                }

                return;

            case Code.Ceq or Code.Cgt or Code.Cgt_Un or Code.Clt or Code.Clt_Un:
                if (TryGetSameIntegerType(stack, out var compareType))
                {
                    Replace(il, instruction, [Ldc(Slot(depth - 2)), Ldc((int)GetInstruction(code)), Call(compareType == StackType.Int32 ? _hooks.Compare32 : _hooks.Compare64)]);
                }
                else
                {
                    ClearPushed(il, instruction, stack);
                }

                return;

            case Code.Beq or Code.Bne_Un or Code.Blt or Code.Blt_Un or Code.Ble or Code.Ble_Un or Code.Bgt or Code.Bgt_Un or Code.Bge or Code.Bge_Un:
                if (TryGetSameIntegerType(stack, out var branchType))
                {
                    var site = CreateSite(instruction, "Branch");
                    var target = (Instruction)instruction.Operand;
                    Replace(il, instruction,
                    [
                        Ldc(Slot(depth - 2)),
                        Ldc((int)GetInstruction(code)),
                        Ldc(site),
                        Call(branchType == StackType.Int32 ? _hooks.CompareBranch32 : _hooks.CompareBranch64),
                        Instruction.Create(OpCodes.Brtrue, target),
                    ]);
                }

                return;

            case Code.Brtrue or Code.Brfalse:
                if (IsInteger(stack[^1]))
                {
                    var site = CreateSite(instruction, "Branch");
                    Before(il, instruction, [Instruction.Create(OpCodes.Dup), Ldc(Slot(depth - 1)), Ldc(site), Call(stack[^1] == StackType.Int32 ? _hooks.Branch32 : _hooks.Branch64)]);
                }

                return;

            case Code.Switch:
                if (stack[^1] == StackType.Int32)
                {
                    var site = CreateSite(instruction, "Switch");
                    Before(il, instruction, [Instruction.Create(OpCodes.Dup), Ldc(Slot(depth - 1)), Ldc(site), Ldc(((Instruction[])instruction.Operand).Length), Call(_hooks.Switch32)]);
                }

                return;

            case Code.Ret:
                if (depth == 1 && IsInteger(StackTypeAnalyzer.FromType(_method.ReturnType)))
                {
                    Before(il, instruction, [Ldc(Slot(0)), Call(_hooks.Return)]);
                }
                else
                {
                    Before(il, instruction, [Call(_hooks.Leave)]);
                }

                return;

            case Code.Call or Code.Callvirt or Code.Newobj:
                RewriteCall(il, instruction, stack);
                return;

            case Code.Ldfld or Code.Stfld or Code.Ldsfld or Code.Stsfld:
                RewriteField(il, instruction, stack);
                return;
        }

        if (TryGetConversion(code, out var conversion))
        {
            var target64 = conversion is SymbolicInstruction.ConvI8 or SymbolicInstruction.ConvU8 or SymbolicInstruction.ConvOvfI8 or SymbolicInstruction.ConvOvfU8 or SymbolicInstruction.ConvOvfI8Un or SymbolicInstruction.ConvOvfU8Un;
            var hook = stack[^1] switch
            {
                StackType.Int32 => target64 ? _hooks.Conv32To64 : _hooks.Conv32To32,
                StackType.Int64 => target64 ? _hooks.Conv64To64 : _hooks.Conv64To32,
                _ => null,
            };

            if (hook is not null && !IsPrefixed(instruction))
            {
                Replace(il, instruction, [Ldc(Slot(depth - 1)), Ldc((int)conversion), Call(hook)]);
            }
            else
            {
                ClearPushed(il, instruction, stack);
            }

            return;
        }

        if (TryGetElementInstruction(instruction, out var element) && !IsPrefixed(instruction))
        {
            var isLoad = element <= SymbolicInstruction.LdelemI8;
            if (isLoad && stack.Length >= 2 && stack[^1] == StackType.Int32)
            {
                Replace(il, instruction, [Ldc(Slot(depth - 2)), Ldc((int)element), Call(element == SymbolicInstruction.LdelemI8 ? _hooks.LoadElement64 : _hooks.LoadElement32)]);
                return;
            }

            var valueType = element == SymbolicInstruction.StelemI8 ? StackType.Int64 : StackType.Int32;
            if (!isLoad && stack.Length >= 3 && stack[^2] == StackType.Int32 && stack[^1] == valueType)
            {
                Replace(il, instruction, [Ldc(Slot(depth - 1)), Ldc((int)element), Call(element == SymbolicInstruction.StelemI8 ? _hooks.StoreElement64 : _hooks.StoreElement32)]);
                return;
            }
        }

        ClearPushed(il, instruction, stack);
    }

    private void RewriteCall(ILProcessor il, Instruction instruction, StackType[] stack)
    {
        if (instruction.Operand is not MethodReference called)
        {
            ClearPushed(il, instruction, stack);
            return;
        }

        RemoveTailPrefix(instruction);
        var popCount = StackTypeAnalyzer.GetPopCount(_method, instruction, stack.Length);
        if (popCount < 0 || popCount > stack.Length)
            return;

        var firstSlot = Slot(stack.Length - popCount);
        var returnType = instruction.OpCode.Code == Code.Newobj ? StackType.Other : StackTypeAnalyzer.FromType(called.ReturnType);

        if (called.DeclaringType.FullName == FuzzInputTypeName)
        {
            if (InputReadMethods.TryGetValue(called.Name, out var read) && IsInteger(returnType))
            {
                After(il, instruction, [Ldc(firstSlot), Ldc(read.Width), Ldc(read.Signed ? 1 : 0), Ldc(returnType == StackType.Int64 ? 64 : 32), Call(_hooks.InputRead)]);
            }
            else if (InputBytesMethods.Contains(called.Name))
            {
                After(il, instruction, [Instruction.Create(OpCodes.Dup), Call(_hooks.InputBytes)]);
            }
            else if (PushesInteger(returnType))
            {
                After(il, instruction, Clear(firstSlot));
            }

            return;
        }

        var key = Symbolic.GetMethodKey(called.Name, popCount + (instruction.OpCode.Code == Code.Newobj ? 1 : 0));
        var before = new List<Instruction>();
        if (stack.AsSpan(stack.Length - popCount).ContainsAny(StackType.Int32, StackType.Int64))
        {
            before.AddRange([Ldc(firstSlot), Ldc(popCount), Ldc(key), Call(_hooks.PrepareCall)]);
        }

        var resultSlot = IsInteger(returnType) ? firstSlot : -1;
        var after = new List<Instruction> { Ldc(resultSlot), Ldc(key), Instruction.Create(OpCodes.Ldloc, _frame), Call(_hooks.AfterCall) };
        if (resultSlot < 0 && returnType == StackType.Unknown)
        {
            after.AddRange(Clear(firstSlot));
        }

        var call = before.Count > 0 ? Before(il, instruction, before) : instruction;
        il.InsertAfter(call, after[0]);
        for (var i = 1; i < after.Count; i++)
        {
            il.InsertAfter(after[i - 1], after[i]);
        }
    }

    private void RewriteField(ILProcessor il, Instruction instruction, StackType[] stack)
    {
        var field = (FieldReference)instruction.Operand;
        var fieldType = StackTypeAnalyzer.FromType(field.FieldType);
        var depth = stack.Length;
        if (!IsInteger(fieldType))
        {
            if (instruction.OpCode.Code is Code.Ldfld or Code.Ldsfld && fieldType == StackType.Unknown)
                After(il, instruction, Clear(Slot(depth - (instruction.OpCode.Code == Code.Ldfld ? 1 : 0))));

            return;
        }

        var key = Symbolic.GetMethodKey(field.DeclaringType.FullName + "::" + field.Name, 0);
        switch (instruction.OpCode.Code)
        {
            case Code.Ldsfld:
                After(il, instruction, [Ldc(key), Ldc(Slot(depth)), Call(_hooks.LoadStaticField)]);
                break;

            case Code.Stsfld:
                Before(il, instruction, [Ldc(key), Ldc(Slot(depth - 1)), Call(_hooks.StoreStaticField)]);
                break;

            case Code.Ldfld:
                if (IsReferenceTypeField(field) && stack[^1] == StackType.Other)
                {
                    Before(il, instruction, [Instruction.Create(OpCodes.Dup), Ldc(key), Ldc(Slot(depth - 1)), Call(_hooks.LoadField)]);
                }
                else
                {
                    After(il, instruction, Clear(Slot(depth - 1)));
                }

                break;

            case Code.Stfld:
                if (IsReferenceTypeField(field) && stack.Length >= 2 && stack[^2] == StackType.Other && IsInteger(stack[^1]))
                {
                    var temporary = GetTemporary(stack[^1]);
                    Before(il, instruction,
                    [
                        Instruction.Create(OpCodes.Stloc, temporary),
                        Instruction.Create(OpCodes.Dup),
                        Ldc(key),
                        Ldc(Slot(depth - 1)),
                        Call(_hooks.StoreField),
                        Instruction.Create(OpCodes.Ldloc, temporary),
                    ]);
                }

                break;
        }
    }

    /// <summary>Clears the slot of the value pushed by an instruction that isn't modeled, when it is an integer.</summary>
    private void ClearPushed(ILProcessor il, Instruction instruction, StackType[] stack)
    {
        if (instruction.OpCode.StackBehaviourPush == StackBehaviour.Push0 || instruction.OpCode.FlowControl is FlowControl.Branch or FlowControl.Cond_Branch or FlowControl.Return or FlowControl.Throw)
            return;

        var popCount = StackTypeAnalyzer.GetPopCount(_method, instruction, stack.Length);
        if (popCount < 0 || popCount > stack.Length)
            return;

        var pushed = _originalNext.GetValueOrDefault(instruction) is { } nextInstruction && _states.TryGetValue(nextInstruction, out var next) && next.Length == stack.Length - popCount + 1 ? next[^1] : StackType.Unknown;
        if (PushesInteger(pushed))
        {
            After(il, instruction, Clear(Slot(stack.Length - popCount)));
        }
    }

    private Instruction Before(ILProcessor il, Instruction instruction, IReadOnlyList<Instruction> instructions)
    {
        // Prefixes must stay right before their instruction
        var point = instruction;
        while (point.Previous is { OpCode.OpCodeType: OpCodeType.Prefix } prefix)
        {
            point = prefix;
        }

        var moved = MethodInstrumenter.InsertBefore(il, point, instructions);
        return point == instruction ? moved : instruction;
    }

    private static void After(ILProcessor il, Instruction instruction, IReadOnlyList<Instruction> instructions)
    {
        var previous = instruction;
        foreach (var inserted in instructions)
        {
            il.InsertAfter(previous, inserted);
            previous = inserted;
        }
    }

    /// <summary>Replaces an instruction, keeping the references to it (branches, exception handlers).</summary>
    private static void Replace(ILProcessor il, Instruction instruction, IReadOnlyList<Instruction> instructions)
    {
        instruction.OpCode = instructions[0].OpCode;
        instruction.Operand = instructions[0].Operand;
        var previous = instruction;
        for (var i = 1; i < instructions.Count; i++)
        {
            il.InsertAfter(previous, instructions[i]);
            previous = instructions[i];
        }
    }

    private static void RemoveTailPrefix(Instruction instruction)
    {
        // Code is inserted after the call, so it can't be a tail call anymore
        for (var previous = instruction.Previous; previous is { OpCode.OpCodeType: OpCodeType.Prefix }; previous = previous.Previous)
        {
            if (previous.OpCode.Code == Code.Tail)
            {
                previous.OpCode = OpCodes.Nop;
                previous.Operand = null;
            }
        }
    }

    private int CreateSite(Instruction instruction, string kind)
    {
        var offset = _offsets[instruction];
        var site = InstrumentationIds.Create(_mvid, _method.MetadataToken.ToInt32(), offset, SiteSalt);
        _map.Comparisons.Add(_createPoint(site, offset, kind));
        return site;
    }

    private VariableDefinition GetTemporary(StackType type)
    {
        if (type == StackType.Int64)
        {
            if (_temporary64 is null)
            {
                _temporary64 = new VariableDefinition(_hooks.Int64);
                _method.Body.Variables.Add(_temporary64);
            }

            return _temporary64;
        }

        if (_temporary32 is null)
        {
            _temporary32 = new VariableDefinition(_hooks.Int32);
            _method.Body.Variables.Add(_temporary32);
        }

        return _temporary32;
    }

    private int Slot(int depth) => _stackBase + depth;

    private int GetArgumentIndex(ParameterDefinition parameter) => parameter == _method.Body.ThisParameter ? 0 : parameter.Index + (_method.HasThis ? 1 : 0);

    private StackType GetArgumentType(ParameterDefinition parameter) => parameter == _method.Body.ThisParameter ? StackType.Other : StackTypeAnalyzer.FromType(parameter.ParameterType);

    private Instruction[] Copy(int from, int to) => [Ldc(from), Ldc(to), Call(_hooks.Copy)];

    private Instruction[] Clear(int slot) => [Ldc(slot), Call(_hooks.Clear)];

    private static Instruction Ldc(int value) => Instruction.Create(OpCodes.Ldc_I4, value);

    private static Instruction Call(MethodReference method) => Instruction.Create(OpCodes.Call, method);

    private static bool IsInteger(StackType type) => type is StackType.Int32 or StackType.Int64;

    private static bool PushesInteger(StackType type) => type is StackType.Int32 or StackType.Int64 or StackType.Unknown;

    private static bool IsPrefixed(Instruction instruction) => instruction.Previous?.OpCode.OpCodeType == OpCodeType.Prefix;

    private static bool TryGetSameIntegerType(StackType[] stack, out StackType type)
    {
        type = stack.Length >= 2 && stack[^1] == stack[^2] && IsInteger(stack[^1]) ? stack[^1] : StackType.Unknown;
        return type != StackType.Unknown;
    }

    private static bool IsReferenceTypeField(FieldReference field)
    {
        try
        {
            var declaringType = field.DeclaringType.Resolve();
            return declaringType is not null && !declaringType.IsValueType;
        }
        catch (AssemblyResolutionException)
        {
            return false;
        }
    }

    private static SymbolicInstruction GetInstruction(Code code) => code switch
    {
        Code.Add => SymbolicInstruction.Add,
        Code.Add_Ovf => SymbolicInstruction.AddOvf,
        Code.Add_Ovf_Un => SymbolicInstruction.AddOvfUn,
        Code.Sub => SymbolicInstruction.Sub,
        Code.Sub_Ovf => SymbolicInstruction.SubOvf,
        Code.Sub_Ovf_Un => SymbolicInstruction.SubOvfUn,
        Code.Mul => SymbolicInstruction.Mul,
        Code.Mul_Ovf => SymbolicInstruction.MulOvf,
        Code.Mul_Ovf_Un => SymbolicInstruction.MulOvfUn,
        Code.Div => SymbolicInstruction.Div,
        Code.Div_Un => SymbolicInstruction.DivUn,
        Code.Rem => SymbolicInstruction.Rem,
        Code.Rem_Un => SymbolicInstruction.RemUn,
        Code.And => SymbolicInstruction.And,
        Code.Or => SymbolicInstruction.Or,
        Code.Xor => SymbolicInstruction.Xor,
        Code.Shl => SymbolicInstruction.Shl,
        Code.Shr => SymbolicInstruction.Shr,
        Code.Shr_Un => SymbolicInstruction.ShrUn,
        Code.Neg => SymbolicInstruction.Neg,
        Code.Not => SymbolicInstruction.Not,
        Code.Ceq => SymbolicInstruction.Ceq,
        Code.Cgt => SymbolicInstruction.Cgt,
        Code.Cgt_Un => SymbolicInstruction.CgtUn,
        Code.Clt => SymbolicInstruction.Clt,
        Code.Clt_Un => SymbolicInstruction.CltUn,
        Code.Beq => SymbolicInstruction.Beq,
        Code.Bne_Un => SymbolicInstruction.BneUn,
        Code.Blt => SymbolicInstruction.Blt,
        Code.Blt_Un => SymbolicInstruction.BltUn,
        Code.Ble => SymbolicInstruction.Ble,
        Code.Ble_Un => SymbolicInstruction.BleUn,
        Code.Bgt => SymbolicInstruction.Bgt,
        Code.Bgt_Un => SymbolicInstruction.BgtUn,
        Code.Bge => SymbolicInstruction.Bge,
        Code.Bge_Un => SymbolicInstruction.BgeUn,
        _ => throw new ArgumentOutOfRangeException(nameof(code), code, message: null),
    };

    private static bool TryGetConversion(Code code, out SymbolicInstruction instruction)
    {
        instruction = code switch
        {
            Code.Conv_I1 => SymbolicInstruction.ConvI1,
            Code.Conv_U1 => SymbolicInstruction.ConvU1,
            Code.Conv_I2 => SymbolicInstruction.ConvI2,
            Code.Conv_U2 => SymbolicInstruction.ConvU2,
            Code.Conv_I4 => SymbolicInstruction.ConvI4,
            Code.Conv_U4 => SymbolicInstruction.ConvU4,
            Code.Conv_I8 => SymbolicInstruction.ConvI8,
            Code.Conv_U8 => SymbolicInstruction.ConvU8,
            Code.Conv_Ovf_I1 => SymbolicInstruction.ConvOvfI1,
            Code.Conv_Ovf_U1 => SymbolicInstruction.ConvOvfU1,
            Code.Conv_Ovf_I2 => SymbolicInstruction.ConvOvfI2,
            Code.Conv_Ovf_U2 => SymbolicInstruction.ConvOvfU2,
            Code.Conv_Ovf_I4 => SymbolicInstruction.ConvOvfI4,
            Code.Conv_Ovf_U4 => SymbolicInstruction.ConvOvfU4,
            Code.Conv_Ovf_I8 => SymbolicInstruction.ConvOvfI8,
            Code.Conv_Ovf_U8 => SymbolicInstruction.ConvOvfU8,
            Code.Conv_Ovf_I1_Un => SymbolicInstruction.ConvOvfI1Un,
            Code.Conv_Ovf_U1_Un => SymbolicInstruction.ConvOvfU1Un,
            Code.Conv_Ovf_I2_Un => SymbolicInstruction.ConvOvfI2Un,
            Code.Conv_Ovf_U2_Un => SymbolicInstruction.ConvOvfU2Un,
            Code.Conv_Ovf_I4_Un => SymbolicInstruction.ConvOvfI4Un,
            Code.Conv_Ovf_U4_Un => SymbolicInstruction.ConvOvfU4Un,
            Code.Conv_Ovf_I8_Un => SymbolicInstruction.ConvOvfI8Un,
            Code.Conv_Ovf_U8_Un => SymbolicInstruction.ConvOvfU8Un,
            _ => (SymbolicInstruction)(-1),
        };

        return instruction >= 0;
    }

    private static bool TryGetElementInstruction(Instruction instruction, out SymbolicInstruction element)
    {
        var code = instruction.OpCode.Code;
        if (code is Code.Ldelem_Any or Code.Stelem_Any)
        {
            var isLoad = code == Code.Ldelem_Any;
            var type = ((TypeReference)instruction.Operand).MetadataType;
            element = type switch
            {
                MetadataType.SByte => isLoad ? SymbolicInstruction.LdelemI1 : SymbolicInstruction.StelemI1,
                MetadataType.Byte or MetadataType.Boolean => isLoad ? SymbolicInstruction.LdelemU1 : SymbolicInstruction.StelemI1,
                MetadataType.Int16 => isLoad ? SymbolicInstruction.LdelemI2 : SymbolicInstruction.StelemI2,
                MetadataType.UInt16 or MetadataType.Char => isLoad ? SymbolicInstruction.LdelemU2 : SymbolicInstruction.StelemI2,
                MetadataType.Int32 => isLoad ? SymbolicInstruction.LdelemI4 : SymbolicInstruction.StelemI4,
                MetadataType.UInt32 => isLoad ? SymbolicInstruction.LdelemU4 : SymbolicInstruction.StelemI4,
                MetadataType.Int64 or MetadataType.UInt64 => isLoad ? SymbolicInstruction.LdelemI8 : SymbolicInstruction.StelemI8,
                _ => (SymbolicInstruction)(-1),
            };

            return element >= 0;
        }

        element = code switch
        {
            Code.Ldelem_I1 => SymbolicInstruction.LdelemI1,
            Code.Ldelem_U1 => SymbolicInstruction.LdelemU1,
            Code.Ldelem_I2 => SymbolicInstruction.LdelemI2,
            Code.Ldelem_U2 => SymbolicInstruction.LdelemU2,
            Code.Ldelem_I4 => SymbolicInstruction.LdelemI4,
            Code.Ldelem_U4 => SymbolicInstruction.LdelemU4,
            Code.Ldelem_I8 => SymbolicInstruction.LdelemI8,
            Code.Stelem_I1 => SymbolicInstruction.StelemI1,
            Code.Stelem_I2 => SymbolicInstruction.StelemI2,
            Code.Stelem_I4 => SymbolicInstruction.StelemI4,
            Code.Stelem_I8 => SymbolicInstruction.StelemI8,
            _ => (SymbolicInstruction)(-1),
        };

        return element >= 0;
    }
}
