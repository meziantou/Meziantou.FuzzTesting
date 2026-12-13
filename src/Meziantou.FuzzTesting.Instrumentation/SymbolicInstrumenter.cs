using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using Meziantou.FuzzTesting.Metadata.IL;
using Meziantou.FuzzTesting.Runtime;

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

    /// <summary>The IL instruction has no symbolic equivalent.</summary>
    private const SymbolicInstruction UnknownInstruction = (SymbolicInstruction)(-1);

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

    private static readonly HashSet<string> InputStringMethods = new(StringComparer.Ordinal) { "ReadString", "ReadRemainingString" };

    // String methods whose result is a part of the string (the characters of a part of the input stay symbolic)
    private static readonly HashSet<string> DerivedStringMethods = new(StringComparer.Ordinal) { "Substring", "Trim", "TrimStart", "TrimEnd", "Split" };

    // Methods that create a string from characters or bytes (the decoders of the targets): the string is found in the
    // input by its content (see Symbolic.DeriveCreatedString). "Type::Method", the type without its generic arguments.
    private static readonly HashSet<string> CreatedStringMethods = new(StringComparer.Ordinal)
    {
        "System.Object::ToString", // StringBuilder.ToString() is a call to the method it overrides
        "System.Text.StringBuilder::ToString",
        "System.Text.Encoding::GetString",
        "System.String::.ctor",
        "System.String::Concat",
        "System.String::Create",
        "System.ReadOnlySpan`1::ToString",
        "System.Span`1::ToString",
        "System.ReadOnlyMemory`1::ToString",
        "System.Memory`1::ToString",
    };

    // char predicates modeled on the character (static methods with one char argument)
    private static readonly Dictionary<string, SymbolicCharPredicate> CharPredicates = new(StringComparer.Ordinal)
    {
        ["IsAsciiDigit"] = SymbolicCharPredicate.IsAsciiDigit,
        ["IsAsciiLetter"] = SymbolicCharPredicate.IsAsciiLetter,
        ["IsAsciiLetterLower"] = SymbolicCharPredicate.IsAsciiLetterLower,
        ["IsAsciiLetterUpper"] = SymbolicCharPredicate.IsAsciiLetterUpper,
        ["IsAsciiLetterOrDigit"] = SymbolicCharPredicate.IsAsciiLetterOrDigit,
        ["IsAsciiHexDigit"] = SymbolicCharPredicate.IsAsciiHexDigit,
        ["IsDigit"] = SymbolicCharPredicate.IsDigit,
        ["IsLetter"] = SymbolicCharPredicate.IsLetter,
        ["IsLetterOrDigit"] = SymbolicCharPredicate.IsLetterOrDigit,
        ["IsLower"] = SymbolicCharPredicate.IsLower,
        ["IsUpper"] = SymbolicCharPredicate.IsUpper,
        ["IsWhiteSpace"] = SymbolicCharPredicate.IsWhiteSpace,
        ["IsAsciiHexDigitLower"] = SymbolicCharPredicate.IsAsciiHexDigitLower,
        ["IsAsciiHexDigitUpper"] = SymbolicCharPredicate.IsAsciiHexDigitUpper,
        ["IsControl"] = SymbolicCharPredicate.IsControl,
    };

    // char methods that change the case, with the conversion of Symbolic.CharCase
    private static readonly Dictionary<string, int> CharConversions = new(StringComparer.Ordinal)
    {
        ["ToLowerInvariant"] = 0,
        ["ToUpperInvariant"] = 1,
        ["ToLower"] = 2,
        ["ToUpper"] = 3,
    };

    // Integers read from bytes: the result is made of the bytes of the input
    private static readonly HashSet<string> ReadIntegerMethods = CreateReadIntegerMethods();

    private static HashSet<string> CreateReadIntegerMethods()
    {
        const string Span = "System.ReadOnlySpan`1<System.Byte>";
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var type in new[] { "Int16", "UInt16", "Int32", "UInt32", "Int64", "UInt64" })
        {
            result.Add("System.Buffers.Binary.BinaryPrimitives::Read" + type + "LittleEndian(" + Span + ")");
            result.Add("System.Buffers.Binary.BinaryPrimitives::Read" + type + "BigEndian(" + Span + ")");
            result.Add("System.BitConverter::To" + type + "(System.Byte[],System.Int32)");
            result.Add("System.BitConverter::To" + type + "(" + Span + ")");
        }

        return result;
    }

    private readonly InstrumentedMethod _method;
    private readonly ILMethodBody _body;
    private readonly SymbolicReferences _hooks;
    private readonly int _argumentCount;
    private readonly int _stackBase;

    private Dictionary<ILInstruction, StackType[]> _states = null!;
    private int _frame;
    private int? _temporary32;
    private int? _temporary64;
    private InstrumentationMap _map = null!;
    private readonly Dictionary<ILInstruction, int> _blocks = new(ReferenceEqualityComparer.Instance);
    private GenericParameterNames? _genericParameterNames;

    public SymbolicInstrumenter(InstrumentedMethod method)
    {
        _method = method;
        _body = method.Body;
        _hooks = method.References.Symbolic ?? throw new InvalidOperationException("The symbolic hooks are not referenced");
        _argumentCount = method.ParameterCount + (method.HasThis ? 1 : 0);
        _stackBase = _argumentCount + method.OriginalLocalCount;
    }

    /// <summary>Instruments the method. Returns <see langword="false"/> if its IL can't be analyzed (the method is left unchanged).</summary>
    public bool Instrument(InstrumentationMap map)
    {
        _map = map;

        // The coverage block of each instruction (found before the rewrite, as the coverage instrumentation does)
        var currentBlock = 0;
        var leaders = MethodInstrumenter.FindLeaders(_method).ToHashSet(ReferenceEqualityComparer.Instance);
        foreach (var instruction in _method.Original)
        {
            if (leaders.Contains(instruction))
            {
                currentBlock = MethodInstrumenter.GetBlockId(_method, instruction);
            }

            _blocks[instruction] = currentBlock;
        }

        var states = StackTypeAnalyzer.Analyze(_method);
        if (states is null || states.Count == 0)
            return false;

        _states = states;
        var frameSize = _stackBase + states.Values.Max(s => s.Length) + 2;
        var methodKey = Symbolic.GetMethodKey(_method.Name, _argumentCount);
        _frame = _body.AddLocal(e => e.Int32());

        foreach (var instruction in _method.Original)
        {
            if (instruction.Info.IsPrefixType || !states.TryGetValue(instruction, out var stack))
                continue;

            Rewrite(instruction, stack);
        }

        // Exception handlers: drop the frames of the methods the exception went through
        foreach (var region in _body.ExceptionRegions)
        {
            foreach (var start in new[] { region.FilterStart, region.HandlerStart }.Distinct())
            {
                if (start is not null)
                {
                    _body.InsertBefore(start, redirectReferences: true, ILInstruction.LoadLocal(_frame), ILCode.Call(_hooks.Restore));
                }
            }
        }

        // Entry: not a branch target, so loops starting at the first instruction don't enter again
        _body.InsertBefore(_body.Instructions[0], redirectReferences: false,
            Ldc(_argumentCount),
            Ldc(frameSize),
            Ldc(methodKey),
            ILCode.Call(_hooks.Enter),
            ILInstruction.StoreLocal(_frame));
        _body.InitLocals = true;
        return true;
    }

    private void Rewrite(ILInstruction instruction, StackType[] stack)
    {
        var depth = stack.Length;
        var code = ILCode.Canonical(instruction);
        switch (code)
        {
            case ILOpCode.Ldarg:
                {
                    var argument = ILCode.GetVariableIndex(instruction);
                    if (IsInteger(_method.GetArgumentType(argument)))
                        After(instruction, Copy(argument, Slot(depth)));

                    return;
                }

            case ILOpCode.Starg:
                {
                    var argument = ILCode.GetVariableIndex(instruction);
                    if (IsInteger(_method.GetArgumentType(argument)))
                        Before(instruction, Copy(Slot(depth - 1), argument));

                    return;
                }

            case ILOpCode.Ldloc:
                {
                    var local = ILCode.GetVariableIndex(instruction);
                    if (IsInteger(_method.GetLocalType(local)))
                        After(instruction, Copy(_argumentCount + local, Slot(depth)));

                    return;
                }

            case ILOpCode.Stloc:
                {
                    var local = ILCode.GetVariableIndex(instruction);
                    if (IsInteger(_method.GetLocalType(local)))
                        Before(instruction, Copy(Slot(depth - 1), _argumentCount + local));

                    return;
                }

            case ILOpCode.Ldarga:
                Before(instruction, Clear(ILCode.GetVariableIndex(instruction)));
                return;

            case ILOpCode.Ldloca:
                Before(instruction, Clear(_argumentCount + ILCode.GetVariableIndex(instruction)));
                return;

            case ILOpCode.Dup:
                if (IsInteger(stack[^1]))
                    After(instruction, Copy(Slot(depth - 1), Slot(depth)));

                return;

            case ILOpCode.Add or ILOpCode.Add_ovf or ILOpCode.Add_ovf_un or ILOpCode.Sub or ILOpCode.Sub_ovf or ILOpCode.Sub_ovf_un or ILOpCode.Mul or ILOpCode.Mul_ovf or ILOpCode.Mul_ovf_un
                or ILOpCode.Div or ILOpCode.Div_un or ILOpCode.Rem or ILOpCode.Rem_un or ILOpCode.And or ILOpCode.Or or ILOpCode.Xor:
                if (TryGetSameIntegerType(stack, out var binaryType) && !_method.IsPrefixed(instruction))
                {
                    Replace(instruction, [Ldc(Slot(depth - 2)), Ldc((int)GetInstruction(code)), Call(binaryType == StackType.Int32 ? _hooks.Binary32 : _hooks.Binary64)]);
                }
                else
                {
                    ClearPushed(instruction, stack);
                }

                return;

            case ILOpCode.Shl or ILOpCode.Shr or ILOpCode.Shr_un:
                if (stack.Length >= 2 && IsInteger(stack[^2]) && stack[^1] == StackType.Int32)
                {
                    Replace(instruction, [Ldc(Slot(depth - 2)), Ldc((int)GetInstruction(code)), Call(stack[^2] == StackType.Int32 ? _hooks.Shift32 : _hooks.Shift64)]);
                }
                else
                {
                    ClearPushed(instruction, stack);
                }

                return;

            case ILOpCode.Neg or ILOpCode.Not:
                if (IsInteger(stack[^1]))
                {
                    Replace(instruction, [Ldc(Slot(depth - 1)), Ldc((int)GetInstruction(code)), Call(stack[^1] == StackType.Int32 ? _hooks.Unary32 : _hooks.Unary64)]);
                }
                else
                {
                    ClearPushed(instruction, stack);
                }

                return;

            case ILOpCode.Ceq or ILOpCode.Cgt or ILOpCode.Cgt_un or ILOpCode.Clt or ILOpCode.Clt_un:
                if (TryGetSameIntegerType(stack, out var compareType))
                {
                    Replace(instruction, [Ldc(Slot(depth - 2)), Ldc((int)GetInstruction(code)), Call(compareType == StackType.Int32 ? _hooks.Compare32 : _hooks.Compare64)]);
                }
                else
                {
                    ClearPushed(instruction, stack);
                }

                return;

            case ILOpCode.Beq or ILOpCode.Bne_un or ILOpCode.Blt or ILOpCode.Blt_un or ILOpCode.Ble or ILOpCode.Ble_un or ILOpCode.Bgt or ILOpCode.Bgt_un or ILOpCode.Bge or ILOpCode.Bge_un:
                if (TryGetSameIntegerType(stack, out var branchType))
                {
                    var target = instruction.BranchTarget;
                    var site = CreateSite(instruction, "Branch", [GetNextBlock(instruction), _blocks[target]]); // Outcome 1: taken
                    Replace(instruction,
                    [
                        Ldc(Slot(depth - 2)),
                        Ldc((int)GetInstruction(code)),
                        Ldc(site),
                        Call(branchType == StackType.Int32 ? _hooks.CompareBranch32 : _hooks.CompareBranch64),
                        ILInstruction.Create(ILOpCode.Brtrue_s, target),
                    ]);
                }

                return;

            case ILOpCode.Brtrue or ILOpCode.Brfalse:
                if (IsInteger(stack[^1]))
                {
                    // Outcome 1: the value is not zero
                    var taken = _blocks[instruction.BranchTarget];
                    var next = GetNextBlock(instruction);
                    var site = CreateSite(instruction, "Branch", code == ILOpCode.Brtrue ? [next, taken] : [taken, next]);
                    Before(instruction, [ILCode.Dup(), Ldc(Slot(depth - 1)), Ldc(site), Call(stack[^1] == StackType.Int32 ? _hooks.Branch32 : _hooks.Branch64)]);
                }

                return;

            case ILOpCode.Switch:
                if (stack[^1] == StackType.Int32)
                {
                    // Outcomes: the default (-1), then the cases
                    var site = CreateSite(instruction, "Switch", [GetNextBlock(instruction), .. instruction.SwitchTargets.Select(t => _blocks[t])]);
                    Before(instruction, [ILCode.Dup(), Ldc(Slot(depth - 1)), Ldc(site), Ldc(instruction.SwitchTargets.Length), Call(_hooks.Switch32)]);
                }

                return;

            case ILOpCode.Ret:
                if (depth == 1 && IsInteger(_method.ReturnType))
                {
                    Before(instruction, [Ldc(Slot(0)), Call(_hooks.Return)]);
                }
                else
                {
                    Before(instruction, [Call(_hooks.Leave)]);
                }

                return;

            case ILOpCode.Call or ILOpCode.Callvirt or ILOpCode.Newobj:
                RewriteCall(instruction, stack);
                return;

            case ILOpCode.Ldfld or ILOpCode.Stfld or ILOpCode.Ldsfld or ILOpCode.Stsfld:
                RewriteField(instruction, stack);
                return;
        }

        if (TryGetConversion(code, out var conversion))
        {
            var target64 = conversion is SymbolicInstruction.ConvI8 or SymbolicInstruction.ConvU8 or SymbolicInstruction.ConvOvfI8 or SymbolicInstruction.ConvOvfU8 or SymbolicInstruction.ConvOvfI8Un or SymbolicInstruction.ConvOvfU8Un;
            MemberReferenceHandle? hook = stack[^1] switch
            {
                StackType.Int32 => target64 ? _hooks.Conv32To64 : _hooks.Conv32To32,
                StackType.Int64 => target64 ? _hooks.Conv64To64 : _hooks.Conv64To32,
                _ => null,
            };

            if (hook is not null && !_method.IsPrefixed(instruction))
            {
                Replace(instruction, [Ldc(Slot(depth - 1)), Ldc((int)conversion), Call(hook.Value)]);
            }
            else
            {
                ClearPushed(instruction, stack);
            }

            return;
        }

        if (TryGetIndirectLoad(code, out var indirect, out var size) && stack.Length >= 1 && stack[^1] == StackType.Other && !_method.IsPrefixed(instruction)
            && TryGetPointedType(instruction, out var pointedType) && GetSize(pointedType) == size && _hooks.LoadIndirect.TryGetValue(pointedType, out var loadIndirect))
        {
            // *p on a managed pointer (span[i]): symbolic when it points into the input or a string of the input
            Replace(instruction, [Ldc(Slot(depth - 1)), Ldc((int)indirect), Call(loadIndirect)]);
            return;
        }

        if (TryGetElementInstruction(instruction, out var element) && !_method.IsPrefixed(instruction))
        {
            var isLoad = element <= SymbolicInstruction.LdelemI8;
            if (isLoad && stack.Length >= 2 && stack[^1] == StackType.Int32)
            {
                Replace(instruction, [Ldc(Slot(depth - 2)), Ldc((int)element), Call(element == SymbolicInstruction.LdelemI8 ? _hooks.LoadElement64 : _hooks.LoadElement32)]);
                return;
            }

            var valueType = element == SymbolicInstruction.StelemI8 ? StackType.Int64 : StackType.Int32;
            if (!isLoad && stack.Length >= 3 && stack[^2] == StackType.Int32 && stack[^1] == valueType)
            {
                Replace(instruction, [Ldc(Slot(depth - 1)), Ldc((int)element), Call(element == SymbolicInstruction.StelemI8 ? _hooks.StoreElement64 : _hooks.StoreElement32)]);
                return;
            }
        }

        ClearPushed(instruction, stack);
    }

    private void RewriteCall(ILInstruction instruction, StackType[] stack)
    {
        var reader = _method.Reader;
        var call = _method.GetCall(instruction);
        if (call is null || CalledMethod.Get(reader, instruction.TokenHandle) is not { } called)
        {
            ClearPushed(instruction, stack);
            return;
        }

        RemoveTailPrefix(instruction);
        var popCount = StackTypeAnalyzer.GetPopCount(_method, instruction, stack.Length);
        if (popCount < 0 || popCount > stack.Length)
            return;

        var isNewobj = instruction.OpCode == ILOpCode.Newobj;
        var firstSlot = Slot(stack.Length - popCount);
        var returnType = isNewobj ? StackType.Other : call.ReturnType;

        if (TypeNameProvider.GetFullName(reader, called.DeclaringType) == FuzzInputTypeName)
        {
            if (InputReadMethods.TryGetValue(called.Name, out var read) && IsInteger(returnType))
            {
                After(instruction, [Ldc(firstSlot), Ldc(read.Width), Ldc(read.Signed ? 1 : 0), Ldc(returnType == StackType.Int64 ? 64 : 32), Call(_hooks.InputRead)]);
            }
            else if (InputBytesMethods.Contains(called.Name))
            {
                After(instruction, [ILCode.Dup(), Call(_hooks.InputBytes)]);
            }
            else if (InputStringMethods.Contains(called.Name) && returnType == StackType.Other)
            {
                After(instruction, [ILCode.Dup(), Call(_hooks.InputString)]);
            }
            else if (PushesInteger(returnType))
            {
                After(instruction, Clear(firstSlot));
            }

            return;
        }

        var isString = !isNewobj && TypeNameProvider.GetFullName(reader, called.DeclaringType) == "System.String";
        if (isString && called.Name == "get_Chars" && popCount == 2 && stack[^1] == StackType.Int32 && !_method.IsPrefixed(instruction))
        {
            // s[i]: the character is symbolic if it comes from the input
            Replace(instruction, [Ldc(firstSlot), Call(_hooks.StringChar)]);
            return;
        }

        var declaringTypeName = TypeNameProvider.GetFullName(reader, called.DeclaringType);
        if (!isNewobj && declaringTypeName == "System.Char" && popCount == 1 && stack[^1] == StackType.Int32 && CharPredicates.TryGetValue(called.Name, out var predicate) && !_method.IsPrefixed(instruction))
        {
            // char.IsDigit(c)...: the condition on the character
            Replace(instruction, [Ldc(firstSlot), Ldc((int)predicate), Call(_hooks.CharPredicate)]);
            return;
        }

        if (!isNewobj && declaringTypeName == "System.Char" && popCount == 1 && stack[^1] == StackType.Int32 && CharConversions.TryGetValue(called.Name, out var conversion) && !_method.IsPrefixed(instruction))
        {
            Replace(instruction, [Ldc(firstSlot), Ldc(conversion), Ldc(CreateSite(instruction, called.Name, [])), Call(_hooks.CharCase)]);
            return;
        }

        if (!isNewobj && declaringTypeName == "System.Math" && IsInteger(returnType) && !_method.IsPrefixed(instruction) && TryRewriteMath(instruction, called, returnType, firstSlot))
            return;

        if (!isNewobj && declaringTypeName is "System.Buffers.Binary.BinaryPrimitives" or "System.BitConverter" && IsInteger(returnType) && !_method.IsPrefixed(instruction)
            && ReadIntegerMethods.Contains(declaringTypeName + "::" + called.Name + "(" + string.Join(",", called.DecodeSignature(reader, TypeNameProvider.Instance).ParameterTypes) + ")"))
        {
            Replace(instruction, [Ldc(firstSlot), Call(_hooks.GetReadInteger(reader, called))]);
            return;
        }

        var key = Symbolic.GetMethodKey(called.Name, popCount + (isNewobj ? 1 : 0));
        if (stack.AsSpan(stack.Length - popCount).ContainsAny(StackType.Int32, StackType.Int64))
        {
            Before(instruction, [Ldc(firstSlot), Ldc(popCount), Ldc(key), Call(_hooks.PrepareCall)]);
        }

        var resultSlot = IsInteger(returnType) ? firstSlot : -1;
        var after = new List<ILInstruction> { Ldc(resultSlot), Ldc(key), ILInstruction.LoadLocal(_frame), Call(_hooks.AfterCall) };
        if (resultSlot < 0 && returnType == StackType.Unknown)
        {
            after.AddRange(Clear(firstSlot));
        }

        if (isString && returnType == StackType.Other && DerivedStringMethods.Contains(called.Name))
        {
            after.AddRange([ILCode.Dup(), Call(_hooks.DeriveString)]);
        }
        else if ((isNewobj || returnType == StackType.Other) && CreatedStringMethods.Contains(GetGenericTypeName(declaringTypeName) + "::" + called.Name) && (isNewobj ? declaringTypeName == "System.String" : ReturnsString(reader, called.Signature)))
        {
            after.AddRange([ILCode.Dup(), Call(_hooks.DeriveCreatedString)]);
        }
        else if (!isNewobj && TypeNameProvider.GetFullName(reader, called.DeclaringType) == "System.Int32")
        {
            // int.Parse(string...): the result derives from the digits of a string of the input
            if (called.Name == "Parse" && returnType == StackType.Int32)
            {
                after.AddRange([ILCode.Dup(), Ldc(firstSlot), Call(_hooks.ParsedInt32)]);
            }
            else if (called.Name == "TryParse" && returnType == StackType.Int32 && GetOutLocal(instruction) is { } local)
            {
                after.AddRange([ILCode.Dup(), ILInstruction.LoadLocal(local), Ldc(_argumentCount + local), Call(_hooks.TryParsedInt32)]);
            }
        }

        After(instruction, [.. after]);
    }

    /// <summary>Math.Min, Max, Abs and Clamp on integers: a branch, and the operand it selects.</summary>
    private bool TryRewriteMath(ILInstruction instruction, CalledMethod called, StackType type, int firstSlot)
    {
        if (called.Name is not ("Min" or "Max" or "Abs" or "Clamp"))
            return false;

        var parameters = called.DecodeSignature(_method.Reader, TypeNameProvider.Instance).ParameterTypes;
        var parameterType = parameters[0];
        if (parameters.Any(parameter => parameter != parameterType))
            return false;

        // The small integers are extended to 32 bits on the stack. Math.Abs(short) also throws for the minimum: not modeled.
        bool unsigned;
        switch (parameterType)
        {
            case "System.Int32" or "System.Int64":
                unsigned = false;
                break;

            case "System.Byte" or "System.SByte" or "System.Int16" or "System.UInt16" when called.Name != "Abs":
                unsigned = false;
                break;

            case "System.UInt32" or "System.UInt64" when called.Name != "Abs":
                unsigned = true;
                break;

            default:
                return false;
        }

        var is64 = type == StackType.Int64;
        var site = CreateSite(instruction, "Math." + called.Name, []);
        switch (called.Name)
        {
            case "Abs":
                Replace(instruction, [Ldc(firstSlot), Ldc(site), Call(is64 ? _hooks.Abs64 : _hooks.Abs32)]);
                break;

            case "Clamp":
                Replace(instruction, [Ldc(firstSlot), Ldc(unsigned ? 1 : 0), Ldc(site), Call(is64 ? _hooks.Clamp64 : _hooks.Clamp32)]);
                break;

            default:
                var function = called.Name == "Min"
                    ? (unsigned ? SymbolicMathFunction.MinUnsigned : SymbolicMathFunction.Min)
                    : (unsigned ? SymbolicMathFunction.MaxUnsigned : SymbolicMathFunction.Max);
                Replace(instruction, [Ldc(firstSlot), Ldc((int)function), Ldc(site), Call(is64 ? _hooks.Math64 : _hooks.Math32)]);
                break;
        }

        return true;
    }

    /// <summary><c>System.Span`1</c> for <c>System.Span`1&lt;System.Char&gt;</c>.</summary>
    private static string GetGenericTypeName(string name)
    {
        var index = name.IndexOf('<', StringComparison.Ordinal);
        return index < 0 ? name : name[..index];
    }

    /// <summary>Whether the method signature returns <c>string</c>.</summary>
    private static bool ReturnsString(MetadataReader reader, BlobHandle signature)
    {
        var blob = reader.GetBlobReader(signature);
        var header = blob.ReadSignatureHeader();
        if (header.IsGeneric)
            blob.ReadCompressedInteger();

        blob.ReadCompressedInteger(); // Parameter count
        var code = blob.ReadByte();
        while (code is 0x1F or 0x20) // Custom modifiers
        {
            blob.ReadTypeHandle();
            code = blob.ReadByte();
        }

        return code == 0x0E;
    }

    /// <summary>The local of the <c>out</c> argument of a call (the last argument), when it is loaded right before the call with <c>ldloca</c>.</summary>
    private int? GetOutLocal(ILInstruction call)
    {
        var previous = _method.GetOriginalPrevious(call);
        if (previous is null || previous.OpCode is not (ILOpCode.Ldloca or ILOpCode.Ldloca_s) || _method.IsPrefixed(call))
            return null;

        // The out argument of the Int32.TryParse overloads is an int
        return ILCode.GetVariableIndex(previous);
    }

    private void RewriteField(ILInstruction instruction, StackType[] stack)
    {
        var reader = _method.Reader;
        var field = instruction.TokenHandle;
        var fieldType = _method.Types.GetFieldType(field);
        var depth = stack.Length;
        var code = instruction.OpCode;
        if (!IsInteger(fieldType))
        {
            if (code is ILOpCode.Ldfld or ILOpCode.Ldsfld && fieldType == StackType.Unknown)
                After(instruction, Clear(Slot(depth - (code == ILOpCode.Ldfld ? 1 : 0))));

            return;
        }

        var key = Symbolic.GetMethodKey(GetFieldFullName(reader, field), 0);
        switch (code)
        {
            case ILOpCode.Ldsfld:
                After(instruction, [Ldc(key), Ldc(Slot(depth)), Call(_hooks.LoadStaticField)]);
                break;

            case ILOpCode.Stsfld:
                Before(instruction, [Ldc(key), Ldc(Slot(depth - 1)), Call(_hooks.StoreStaticField)]);
                break;

            case ILOpCode.Ldfld:
                if (IsReferenceTypeField(field) && stack[^1] == StackType.Other)
                {
                    Before(instruction, [ILCode.Dup(), Ldc(key), Ldc(Slot(depth - 1)), Call(_hooks.LoadField)]);
                }
                else
                {
                    After(instruction, Clear(Slot(depth - 1)));
                }

                break;

            case ILOpCode.Stfld:
                if (IsReferenceTypeField(field) && stack.Length >= 2 && stack[^2] == StackType.Other && IsInteger(stack[^1]))
                {
                    var temporary = GetTemporary(stack[^1]);
                    Before(instruction,
                    [
                        ILInstruction.StoreLocal(temporary),
                        ILCode.Dup(),
                        Ldc(key),
                        Ldc(Slot(depth - 1)),
                        Call(_hooks.StoreField),
                        ILInstruction.LoadLocal(temporary),
                    ]);
                }

                break;
        }
    }

    /// <summary><c>Namespace.Type::Field</c> (the key that identifies a field in the shadow memory).</summary>
    /// <remarks>Generic parameters have their declared names in the scope of the method (<c>Namespace.List`1&lt;T&gt;::count</c>).</remarks>
    private string GetFieldFullName(MetadataReader reader, EntityHandle field)
    {
        if (field.Kind == HandleKind.FieldDefinition)
        {
            var definition = reader.GetFieldDefinition((FieldDefinitionHandle)field);
            return TypeNameProvider.GetFullName(reader, definition.GetDeclaringType()) + "::" + reader.GetString(definition.Name);
        }

        var reference = reader.GetMemberReference((MemberReferenceHandle)field);
        _genericParameterNames ??= GenericParameterNames.Create(reader, _method.Definition);
        return TypeNameProvider.GetFullName(reader, reference.Parent, _genericParameterNames) + "::" + reader.GetString(reference.Name);
    }

    /// <summary>Clears the slot of the value pushed by an instruction that isn't modeled, when it is an integer.</summary>
    private void ClearPushed(ILInstruction instruction, StackType[] stack)
    {
        var info = instruction.Info;
        if (info.StackBehaviourPush == StackBehaviour.Push0 || info.FlowControl is FlowControl.Branch or FlowControl.Cond_Branch or FlowControl.Return or FlowControl.Throw)
            return;

        var popCount = StackTypeAnalyzer.GetPopCount(_method, instruction, stack.Length);
        if (popCount < 0 || popCount > stack.Length)
            return;

        var pushed = _method.GetOriginalNext(instruction) is { } nextInstruction && _states.TryGetValue(nextInstruction, out var next) && next.Length == stack.Length - popCount + 1 ? next[^1] : StackType.Unknown;
        if (PushesInteger(pushed))
        {
            After(instruction, Clear(Slot(stack.Length - popCount)));
        }
    }

    /// <summary>Inserts code before an instruction (and its prefixes), taking over the references to it.</summary>
    private void Before(ILInstruction instruction, ILInstruction[] instructions)
    {
        // Prefixes must stay right before their instruction
        var point = instruction;
        while (_method.GetOriginalPrevious(point) is { Info.IsPrefixType: true } prefix)
        {
            point = prefix;
        }

        _body.InsertBefore(point, redirectReferences: true, instructions);
    }

    private void After(ILInstruction instruction, ILInstruction[] instructions) => _body.InsertAfter(instruction, instructions);

    /// <summary>Replaces an instruction, keeping the references to it (branches, exception handlers, sequence points).</summary>
    private void Replace(ILInstruction instruction, ILInstruction[] instructions)
    {
        instruction.OpCode = instructions[0].OpCode;
        instruction.Operand = instructions[0].Operand;
        _body.InsertAfter(instruction, instructions[1..]);
    }

    private void RemoveTailPrefix(ILInstruction instruction)
    {
        // Code is inserted after the call, so it can't be a tail call anymore
        for (var previous = _method.GetOriginalPrevious(instruction); previous is { Info.IsPrefixType: true }; previous = _method.GetOriginalPrevious(previous))
        {
            if (previous.OpCode == ILOpCode.Tail)
            {
                previous.OpCode = ILOpCode.Nop;
                previous.Operand = null;
            }
        }
    }

    private int CreateSite(ILInstruction instruction, string kind, int[] outcomeBlocks)
    {
        var offset = instruction.OriginalOffset;
        var site = InstrumentationIds.Create(_method.Mvid, _method.Token, offset, SiteSalt);
        var point = _method.CreatePoint(site, offset, kind);
        point.Blocks = [_blocks[instruction], .. outcomeBlocks];
        _map.Comparisons.Add(point);
        return site;
    }

    /// <summary>The coverage block of the instruction after <paramref name="instruction"/> (the fall-through of a branch).</summary>
    private int GetNextBlock(ILInstruction instruction) => _method.GetOriginalNext(instruction) is { } next ? _blocks[next] : 0;

    private int GetTemporary(StackType type)
    {
        if (type == StackType.Int64)
            return _temporary64 ??= _body.AddLocal(e => e.Int64());

        return _temporary32 ??= _body.AddLocal(e => e.Int32());
    }

    private bool IsReferenceTypeField(EntityHandle field)
    {
        var isValueType = _method.Context.TypeResolver?.IsDeclaringTypeValueType(_method.Reader, field);
        return isValueType is false;
    }

    private int Slot(int depth) => _stackBase + depth;

    private ILInstruction[] Copy(int from, int to) => [Ldc(from), Ldc(to), Call(_hooks.Copy)];

    private ILInstruction[] Clear(int slot) => [Ldc(slot), Call(_hooks.Clear)];

    private static ILInstruction Ldc(int value) => ILCode.Ldc(value);

    private static ILInstruction Call(MemberReferenceHandle method) => ILCode.Call(method);

    private static bool IsInteger(StackType type) => type is StackType.Int32 or StackType.Int64;

    private static bool PushesInteger(StackType type) => type is StackType.Int32 or StackType.Int64 or StackType.Unknown;

    private static bool TryGetSameIntegerType(StackType[] stack, out StackType type)
    {
        type = stack.Length >= 2 && stack[^1] == stack[^2] && IsInteger(stack[^1]) ? stack[^1] : StackType.Unknown;
        return type != StackType.Unknown;
    }

    private static SymbolicInstruction GetInstruction(ILOpCode code) => code switch
    {
        ILOpCode.Add => SymbolicInstruction.Add,
        ILOpCode.Add_ovf => SymbolicInstruction.AddOvf,
        ILOpCode.Add_ovf_un => SymbolicInstruction.AddOvfUn,
        ILOpCode.Sub => SymbolicInstruction.Sub,
        ILOpCode.Sub_ovf => SymbolicInstruction.SubOvf,
        ILOpCode.Sub_ovf_un => SymbolicInstruction.SubOvfUn,
        ILOpCode.Mul => SymbolicInstruction.Mul,
        ILOpCode.Mul_ovf => SymbolicInstruction.MulOvf,
        ILOpCode.Mul_ovf_un => SymbolicInstruction.MulOvfUn,
        ILOpCode.Div => SymbolicInstruction.Div,
        ILOpCode.Div_un => SymbolicInstruction.DivUn,
        ILOpCode.Rem => SymbolicInstruction.Rem,
        ILOpCode.Rem_un => SymbolicInstruction.RemUn,
        ILOpCode.And => SymbolicInstruction.And,
        ILOpCode.Or => SymbolicInstruction.Or,
        ILOpCode.Xor => SymbolicInstruction.Xor,
        ILOpCode.Shl => SymbolicInstruction.Shl,
        ILOpCode.Shr => SymbolicInstruction.Shr,
        ILOpCode.Shr_un => SymbolicInstruction.ShrUn,
        ILOpCode.Neg => SymbolicInstruction.Neg,
        ILOpCode.Not => SymbolicInstruction.Not,
        ILOpCode.Ceq => SymbolicInstruction.Ceq,
        ILOpCode.Cgt => SymbolicInstruction.Cgt,
        ILOpCode.Cgt_un => SymbolicInstruction.CgtUn,
        ILOpCode.Clt => SymbolicInstruction.Clt,
        ILOpCode.Clt_un => SymbolicInstruction.CltUn,
        ILOpCode.Beq => SymbolicInstruction.Beq,
        ILOpCode.Bne_un => SymbolicInstruction.BneUn,
        ILOpCode.Blt => SymbolicInstruction.Blt,
        ILOpCode.Blt_un => SymbolicInstruction.BltUn,
        ILOpCode.Ble => SymbolicInstruction.Ble,
        ILOpCode.Ble_un => SymbolicInstruction.BleUn,
        ILOpCode.Bgt => SymbolicInstruction.Bgt,
        ILOpCode.Bgt_un => SymbolicInstruction.BgtUn,
        ILOpCode.Bge => SymbolicInstruction.Bge,
        ILOpCode.Bge_un => SymbolicInstruction.BgeUn,
        _ => throw new ArgumentOutOfRangeException(nameof(code), code, message: null),
    };

    private static bool TryGetConversion(ILOpCode code, out SymbolicInstruction instruction)
    {
        instruction = code switch
        {
            ILOpCode.Conv_i1 => SymbolicInstruction.ConvI1,
            ILOpCode.Conv_u1 => SymbolicInstruction.ConvU1,
            ILOpCode.Conv_i2 => SymbolicInstruction.ConvI2,
            ILOpCode.Conv_u2 => SymbolicInstruction.ConvU2,
            ILOpCode.Conv_i4 => SymbolicInstruction.ConvI4,
            ILOpCode.Conv_u4 => SymbolicInstruction.ConvU4,
            ILOpCode.Conv_i8 => SymbolicInstruction.ConvI8,
            ILOpCode.Conv_u8 => SymbolicInstruction.ConvU8,
            ILOpCode.Conv_ovf_i1 => SymbolicInstruction.ConvOvfI1,
            ILOpCode.Conv_ovf_u1 => SymbolicInstruction.ConvOvfU1,
            ILOpCode.Conv_ovf_i2 => SymbolicInstruction.ConvOvfI2,
            ILOpCode.Conv_ovf_u2 => SymbolicInstruction.ConvOvfU2,
            ILOpCode.Conv_ovf_i4 => SymbolicInstruction.ConvOvfI4,
            ILOpCode.Conv_ovf_u4 => SymbolicInstruction.ConvOvfU4,
            ILOpCode.Conv_ovf_i8 => SymbolicInstruction.ConvOvfI8,
            ILOpCode.Conv_ovf_u8 => SymbolicInstruction.ConvOvfU8,
            ILOpCode.Conv_ovf_i1_un => SymbolicInstruction.ConvOvfI1Un,
            ILOpCode.Conv_ovf_u1_un => SymbolicInstruction.ConvOvfU1Un,
            ILOpCode.Conv_ovf_i2_un => SymbolicInstruction.ConvOvfI2Un,
            ILOpCode.Conv_ovf_u2_un => SymbolicInstruction.ConvOvfU2Un,
            ILOpCode.Conv_ovf_i4_un => SymbolicInstruction.ConvOvfI4Un,
            ILOpCode.Conv_ovf_u4_un => SymbolicInstruction.ConvOvfU4Un,
            ILOpCode.Conv_ovf_i8_un => SymbolicInstruction.ConvOvfI8Un,
            ILOpCode.Conv_ovf_u8_un => SymbolicInstruction.ConvOvfU8Un,
            _ => UnknownInstruction,
        };

        return instruction != UnknownInstruction;
    }

    private static bool TryGetIndirectLoad(ILOpCode code, out SymbolicInstruction instruction, out int size)
    {
        (instruction, size) = code switch
        {
            ILOpCode.Ldind_i1 => (SymbolicInstruction.LdindI1, 1),
            ILOpCode.Ldind_u1 => (SymbolicInstruction.LdindU1, 1),
            ILOpCode.Ldind_i2 => (SymbolicInstruction.LdindI2, 2),
            ILOpCode.Ldind_u2 => (SymbolicInstruction.LdindU2, 2),
            ILOpCode.Ldind_i4 => (SymbolicInstruction.LdindI4, 4),
            ILOpCode.Ldind_u4 => (SymbolicInstruction.LdindU4, 4),
            _ => (UnknownInstruction, 0),
        };

        return instruction != UnknownInstruction;
    }

    private static int GetSize(SignatureTypeCode type) => type switch
    {
        SignatureTypeCode.Boolean or SignatureTypeCode.SByte or SignatureTypeCode.Byte => 1,
        SignatureTypeCode.Char or SignatureTypeCode.Int16 or SignatureTypeCode.UInt16 => 2,
        SignatureTypeCode.Int32 or SignatureTypeCode.UInt32 => 4,
        _ => 0,
    };

    /// <summary>
    /// The type of the value a <c>ldind</c> loads, from the instruction that pushed the pointer: a method that returns
    /// <c>ref T</c> (the indexer of a span, <c>MemoryMarshal.GetReference</c>...) or <c>ldelema</c>. The hook must take a
    /// pointer of that type for the code to be verifiable.
    /// </summary>
    private bool TryGetPointedType(ILInstruction instruction, out SignatureTypeCode type)
    {
        type = default;
        var reader = _method.Reader;
        var previous = _method.GetOriginalPrevious(instruction);
        if (previous?.OpCode == ILOpCode.Ldelema)
            return _method.Types.TryGetPrimitive(previous.TokenHandle, out type);

        if (previous?.OpCode is not (ILOpCode.Call or ILOpCode.Callvirt) || CalledMethod.Get(reader, previous.TokenHandle) is not { } called)
            return false;

        try
        {
            var blob = reader.GetBlobReader(called.Signature);
            var header = blob.ReadSignatureHeader();
            if (header.IsGeneric)
            {
                blob.ReadCompressedInteger();
            }

            blob.ReadCompressedInteger(); // Parameter count
            if (ReadTypeCode(ref blob) != (byte)SignatureTypeCode.ByReference)
                return false;

            var code = ReadTypeCode(ref blob);
            if (code is (byte)SignatureTypeCode.GenericTypeParameter or (byte)SignatureTypeCode.GenericMethodParameter)
            {
                // T of the declaring type (Span<T>) or of the method (GetReference<T>)
                var index = blob.ReadCompressedInteger();
                BlobReader instantiation;
                if (code == (byte)SignatureTypeCode.GenericMethodParameter)
                {
                    if (called.Instantiation.IsNil)
                        return false;

                    instantiation = reader.GetBlobReader(called.Instantiation);
                    if (instantiation.ReadByte() != 0x0A) // GENERICINST of a method specification
                        return false;
                }
                else
                {
                    if (called.DeclaringType.Kind != HandleKind.TypeSpecification)
                        return false;

                    instantiation = reader.GetBlobReader(reader.GetTypeSpecification((TypeSpecificationHandle)called.DeclaringType).Signature);
                    if (instantiation.ReadByte() != (byte)SignatureTypeCode.GenericTypeInstance)
                        return false;

                    instantiation.ReadByte(); // CLASS or VALUETYPE
                    instantiation.ReadTypeHandle();
                }

                var count = instantiation.ReadCompressedInteger();
                for (var i = 0; i < count; i++)
                {
                    code = ReadTypeCode(ref instantiation);
                    if (i == index)
                        break;

                    // The arguments before it must be primitive types (one byte) to be skipped
                    if (code is (< (byte)SignatureTypeCode.Boolean or > (byte)SignatureTypeCode.String) and not ((byte)SignatureTypeCode.IntPtr or (byte)SignatureTypeCode.UIntPtr or (byte)SignatureTypeCode.Object))
                        return false;
                }

                if (index >= count)
                    return false;
            }

            type = (SignatureTypeCode)code;
            return GetSize(type) > 0;
        }
        catch (BadImageFormatException)
        {
            return false;
        }

        // A type code, after its custom modifiers (ref readonly is modreq(InAttribute))
        static byte ReadTypeCode(ref BlobReader blob)
        {
            var code = blob.ReadByte();
            while (code is (byte)SignatureTypeCode.RequiredModifier or (byte)SignatureTypeCode.OptionalModifier)
            {
                blob.ReadTypeHandle();
                code = blob.ReadByte();
            }

            return code;
        }
    }

    private bool TryGetElementInstruction(ILInstruction instruction, out SymbolicInstruction element)
    {
        var code = instruction.OpCode;
        if (code is ILOpCode.Ldelem or ILOpCode.Stelem)
        {
            var isLoad = code == ILOpCode.Ldelem;
            if (!_method.Types.TryGetPrimitive(instruction.TokenHandle, out var type))
            {
                element = UnknownInstruction;
                return false;
            }

            element = type switch
            {
                SignatureTypeCode.SByte => isLoad ? SymbolicInstruction.LdelemI1 : SymbolicInstruction.StelemI1,
                SignatureTypeCode.Byte or SignatureTypeCode.Boolean => isLoad ? SymbolicInstruction.LdelemU1 : SymbolicInstruction.StelemI1,
                SignatureTypeCode.Int16 => isLoad ? SymbolicInstruction.LdelemI2 : SymbolicInstruction.StelemI2,
                SignatureTypeCode.UInt16 or SignatureTypeCode.Char => isLoad ? SymbolicInstruction.LdelemU2 : SymbolicInstruction.StelemI2,
                SignatureTypeCode.Int32 => isLoad ? SymbolicInstruction.LdelemI4 : SymbolicInstruction.StelemI4,
                SignatureTypeCode.UInt32 => isLoad ? SymbolicInstruction.LdelemU4 : SymbolicInstruction.StelemI4,
                SignatureTypeCode.Int64 or SignatureTypeCode.UInt64 => isLoad ? SymbolicInstruction.LdelemI8 : SymbolicInstruction.StelemI8,
                _ => UnknownInstruction,
            };

            return element != UnknownInstruction;
        }

        element = code switch
        {
            ILOpCode.Ldelem_i1 => SymbolicInstruction.LdelemI1,
            ILOpCode.Ldelem_u1 => SymbolicInstruction.LdelemU1,
            ILOpCode.Ldelem_i2 => SymbolicInstruction.LdelemI2,
            ILOpCode.Ldelem_u2 => SymbolicInstruction.LdelemU2,
            ILOpCode.Ldelem_i4 => SymbolicInstruction.LdelemI4,
            ILOpCode.Ldelem_u4 => SymbolicInstruction.LdelemU4,
            ILOpCode.Ldelem_i8 => SymbolicInstruction.LdelemI8,
            ILOpCode.Stelem_i1 => SymbolicInstruction.StelemI1,
            ILOpCode.Stelem_i2 => SymbolicInstruction.StelemI2,
            ILOpCode.Stelem_i4 => SymbolicInstruction.StelemI4,
            ILOpCode.Stelem_i8 => SymbolicInstruction.StelemI8,
            _ => UnknownInstruction,
        };

        return element != UnknownInstruction;
    }
}
