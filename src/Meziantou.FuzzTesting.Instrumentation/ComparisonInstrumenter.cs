using Meziantou.FuzzTesting.Runtime;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Meziantou.FuzzTesting.Instrumentation;

/// <summary>
/// Records the operands of comparisons in the cmp log: integer comparisons (branches and <c>ceq</c>/<c>clt</c>/<c>cgt</c>),
/// switches, and calls to string/span comparison methods (redirected to wrappers that log then call the original).
/// </summary>
internal sealed class ComparisonInstrumenter
{
    private static readonly Dictionary<string, string> RedirectedMethods = CreateRedirectedMethods();

    private readonly MethodDefinition _method;
    private readonly RuntimeReferences _references;
    private readonly Guid _mvid;
    private readonly Func<int, int, string?, InstrumentationPoint> _createPoint;
    private readonly Dictionary<StackType, (VariableDefinition First, VariableDefinition Second)> _temporaries = [];

    public ComparisonInstrumenter(MethodDefinition method, RuntimeReferences references, Guid mvid, Func<int, int, string?, InstrumentationPoint> createPoint)
    {
        _method = method;
        _references = references;
        _mvid = mvid;
        _createPoint = createPoint;
    }

    /// <summary>Instruments the method. Must be called on the original body (after SimplifyMacros, before other changes).</summary>
    public void Instrument(InstrumentationMap map)
    {
        var body = _method.Body;
        var offsets = body.Instructions.ToDictionary(i => i, i => i.Offset);
        var stackTypes = StackTypeAnalyzer.Analyze(_method);

        // Decide everything on the original body, then rewrite
        var integerComparisons = new List<(Instruction Instruction, StackType Type1, StackType Type2, CmpKind Kind)>();
        var switches = new List<Instruction>();
        var calls = new List<(Instruction Instruction, string Wrapper)>();
        foreach (var instruction in body.Instructions)
        {
            if (IsPrefixed(instruction))
                continue;

            var kind = GetComparisonKind(instruction.OpCode.Code);
            if (kind != CmpKind.Unknown)
            {
                if (stackTypes is null || !stackTypes.TryGetValue(instruction, out var stack) || stack.Length < 2 || IsBooleanNegation(instruction))
                    continue;

                var type1 = stack[^2];
                var type2 = stack[^1];
                if (GetCompareMethod(type1, type2) is not null)
                {
                    integerComparisons.Add((instruction, type1, type2, kind));
                }
            }
            else if (instruction.OpCode.Code == Code.Switch)
            {
                if (stackTypes is not null && stackTypes.TryGetValue(instruction, out var stack) && stack.Length >= 1 && stack[^1] == StackType.Int32)
                {
                    switches.Add(instruction);
                }
            }
            else if (instruction.OpCode.Code is Code.Call or Code.Callvirt && instruction.Operand is MethodReference called)
            {
                var wrapper = GetWrapperName(called);
                if (wrapper is not null)
                {
                    calls.Add((instruction, wrapper));
                }
            }
        }

        var il = body.GetILProcessor();
        foreach (var (instruction, type1, type2, kind) in integerComparisons)
        {
            var site = CreateSite(map, offsets[instruction], kind.ToString());
            var (local1, _) = GetTemporaries(type1);
            var local2 = type1 == type2 ? GetTemporaries(type2).Second : GetTemporaries(type2).First;
            var compareMethod = GetCompareMethod(type1, type2)!;
            var widen = compareMethod == _references.CompareNative;

            var instructions = new List<Instruction>
            {
                Instruction.Create(OpCodes.Stloc, local2),
                Instruction.Create(OpCodes.Stloc, local1),
                Instruction.Create(OpCodes.Ldloc, local1),
            };

            if (widen && type1 == StackType.Int32)
                instructions.Add(Instruction.Create(OpCodes.Conv_I));

            instructions.Add(Instruction.Create(OpCodes.Ldloc, local2));
            if (widen && type2 == StackType.Int32)
                instructions.Add(Instruction.Create(OpCodes.Conv_I));

            instructions.Add(Instruction.Create(OpCodes.Ldc_I4, site));
            instructions.Add(Instruction.Create(OpCodes.Ldc_I4, (int)kind));
            instructions.Add(Instruction.Create(OpCodes.Call, compareMethod));
            instructions.Add(Instruction.Create(OpCodes.Ldloc, local1));
            instructions.Add(Instruction.Create(OpCodes.Ldloc, local2));
            MethodInstrumenter.InsertBefore(il, instruction, instructions);
        }

        foreach (var instruction in switches)
        {
            var site = CreateSite(map, offsets[instruction], "Switch");
            var caseCount = ((Instruction[])instruction.Operand).Length;
            MethodInstrumenter.InsertBefore(il, instruction,
            [
                Instruction.Create(OpCodes.Dup),
                Instruction.Create(OpCodes.Ldc_I4, caseCount),
                Instruction.Create(OpCodes.Ldc_I4, site),
                Instruction.Create(OpCodes.Call, _references.Switch),
            ]);
        }

        foreach (var (instruction, wrapperName) in calls)
        {
            var called = (MethodReference)instruction.Operand;
            var site = CreateSite(map, offsets[instruction], called.DeclaringType.Name + "." + called.Name);
            var wrapper = CreateWrapperReference(called, wrapperName);
            var call = MethodInstrumenter.InsertBefore(il, instruction, [Instruction.Create(OpCodes.Ldc_I4, site)]);
            call.OpCode = OpCodes.Call;
            call.Operand = wrapper;
        }
    }

    internal static CmpKind GetComparisonKind(Code code) => code switch
    {
        Code.Beq or Code.Ceq => CmpKind.Equal,
        Code.Bne_Un => CmpKind.NotEqual,
        Code.Blt or Code.Clt => CmpKind.LessThan,
        Code.Ble => CmpKind.LessThanOrEqual,
        Code.Bgt or Code.Cgt => CmpKind.GreaterThan,
        Code.Bge => CmpKind.GreaterThanOrEqual,
        Code.Blt_Un or Code.Clt_Un => CmpKind.LessThanUnsigned,
        Code.Ble_Un => CmpKind.LessThanOrEqualUnsigned,
        Code.Bgt_Un or Code.Cgt_Un => CmpKind.GreaterThanUnsigned,
        Code.Bge_Un => CmpKind.GreaterThanOrEqualUnsigned,
        _ => CmpKind.Unknown,
    };

    /// <summary>Returns the name of the CmpLog wrapper replacing a call, or <see langword="null"/>.</summary>
    internal static string? GetWrapperName(MethodReference method)
    {
        var declaringType = method.DeclaringType.FullName;
        if (declaringType is not ("System.String" or "System.MemoryExtensions" or "System.Linq.Enumerable"))
            return null;

        string? genericArgument = null;
        var definition = method;
        if (method is GenericInstanceMethod genericInstance)
        {
            if (genericInstance.GenericArguments.Count != 1)
                return null;

            genericArgument = genericInstance.GenericArguments[0].FullName;
            definition = genericInstance.ElementMethod;
        }
        else if (method.HasGenericParameters)
        {
            return null;
        }

        var key = GetKey(declaringType, method.Name, method.HasThis, genericArgument, definition.Parameters.Select(p => Normalize(p.ParameterType)));
        return RedirectedMethods.GetValueOrDefault(key);
    }

    private static string GetKey(string declaringType, string name, bool hasThis, string? genericArgument, IEnumerable<string> parameters)
    {
        return declaringType + "::" + name + (genericArgument is null ? "" : "<" + genericArgument + ">") + (hasThis ? " instance" : " static") + "(" + string.Join(",", parameters) + ")";
    }

    private static string Normalize(TypeReference type) => type switch
    {
        GenericParameter => "T",
        GenericInstanceType generic => Normalize(generic.ElementType) + "<" + string.Join(",", generic.GenericArguments.Select(Normalize)) + ">",
        ByReferenceType byReference => Normalize(byReference.ElementType) + "&",
        _ => type.FullName,
    };

    private static Dictionary<string, string> CreateRedirectedMethods()
    {
        const string S = "System.String";
        const string C = "System.StringComparison";
        const string ROS = "System.ReadOnlySpan`1<T>";
        const string Span = "System.Span`1<T>";
        const string ROSChar = "System.ReadOnlySpan`1<System.Char>";
        const string M = "System.MemoryExtensions";

        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        Add(S, "op_Equality", false, null, [S, S], nameof(CmpLog.StringEquals));
        Add(S, "op_Inequality", false, null, [S, S], nameof(CmpLog.StringNotEquals));
        Add(S, "Equals", false, null, [S, S], nameof(CmpLog.StringEquals));
        Add(S, "Equals", false, null, [S, S, C], nameof(CmpLog.StringEqualsComparison));
        Add(S, "Equals", true, null, [S], nameof(CmpLog.StringInstanceEquals));
        Add(S, "Equals", true, null, [S, C], nameof(CmpLog.StringInstanceEqualsComparison));
        Add(S, "StartsWith", true, null, [S], nameof(CmpLog.StringStartsWith));
        Add(S, "StartsWith", true, null, [S, C], nameof(CmpLog.StringStartsWithComparison));
        Add(S, "EndsWith", true, null, [S], nameof(CmpLog.StringEndsWith));
        Add(S, "EndsWith", true, null, [S, C], nameof(CmpLog.StringEndsWithComparison));
        Add(S, "Contains", true, null, [S], nameof(CmpLog.StringContains));
        Add(S, "Contains", true, null, [S, C], nameof(CmpLog.StringContainsComparison));
        Add(S, "IndexOf", true, null, [S], nameof(CmpLog.StringIndexOf));
        Add(S, "IndexOf", true, null, [S, C], nameof(CmpLog.StringIndexOfComparison));
        Add(S, "Compare", false, null, [S, S], nameof(CmpLog.StringCompare));
        Add(S, "Compare", false, null, [S, S, C], nameof(CmpLog.StringCompareComparison));
        Add(S, "CompareOrdinal", false, null, [S, S], nameof(CmpLog.StringCompareOrdinal));
        Add(S, "CompareTo", true, null, [S], nameof(CmpLog.StringCompareTo));

        Add(M, "SequenceEqual", false, "System.Byte", [ROS, ROS], nameof(CmpLog.BytesSequenceEqual));
        Add(M, "SequenceEqual", false, "System.Byte", [Span, ROS], nameof(CmpLog.BytesSequenceEqualSpan));
        Add(M, "StartsWith", false, "System.Byte", [ROS, ROS], nameof(CmpLog.BytesStartsWith));
        Add(M, "StartsWith", false, "System.Byte", [Span, ROS], nameof(CmpLog.BytesStartsWithSpan));
        Add(M, "EndsWith", false, "System.Byte", [ROS, ROS], nameof(CmpLog.BytesEndsWith));
        Add(M, "EndsWith", false, "System.Byte", [Span, ROS], nameof(CmpLog.BytesEndsWithSpan));
        Add(M, "IndexOf", false, "System.Byte", [ROS, ROS], nameof(CmpLog.BytesIndexOf));
        Add(M, "IndexOf", false, "System.Byte", [Span, ROS], nameof(CmpLog.BytesIndexOfSpan));
        Add(M, "SequenceEqual", false, "System.Char", [ROS, ROS], nameof(CmpLog.CharsSequenceEqual));
        Add(M, "SequenceEqual", false, "System.Char", [Span, ROS], nameof(CmpLog.CharsSequenceEqualSpan));
        Add(M, "StartsWith", false, "System.Char", [ROS, ROS], nameof(CmpLog.CharsStartsWith));
        Add(M, "Equals", false, null, [ROSChar, ROSChar, C], nameof(CmpLog.CharsEqualsComparison));
        Add(M, "StartsWith", false, null, [ROSChar, ROSChar, C], nameof(CmpLog.CharsStartsWithComparison));

        Add("System.Linq.Enumerable", "SequenceEqual", false, "System.Byte", ["System.Collections.Generic.IEnumerable`1<T>", "System.Collections.Generic.IEnumerable`1<T>"], nameof(CmpLog.EnumerableBytesSequenceEqual));
        return result;

        void Add(string type, string name, bool hasThis, string? genericArgument, string[] parameters, string wrapper)
        {
            result.Add(GetKey(type, name, hasThis, genericArgument, parameters), wrapper);
        }
    }

    private MethodReference CreateWrapperReference(MethodReference called, string wrapperName)
    {
        var genericArgument = (called as GenericInstanceMethod)?.GenericArguments[0];
        var definition = called is GenericInstanceMethod genericInstance ? genericInstance.ElementMethod : called;

        var parameters = new List<TypeReference>();
        if (called.HasThis)
        {
            parameters.Add(called.DeclaringType);
        }

        foreach (var parameter in definition.Parameters)
        {
            parameters.Add(Substitute(parameter.ParameterType, genericArgument));
        }

        parameters.Add(_method.Module.TypeSystem.Int32);
        return _references.CreateCmpLogMethod(wrapperName, Substitute(definition.ReturnType, genericArgument), [.. parameters]);
    }

    /// <summary>Replaces the generic parameter of the method by its argument (ReadOnlySpan&lt;T&gt; → ReadOnlySpan&lt;byte&gt;).</summary>
    private static TypeReference Substitute(TypeReference type, TypeReference? genericArgument)
    {
        if (genericArgument is null)
            return type;

        if (type is GenericParameter)
            return genericArgument;

        if (type is GenericInstanceType generic)
        {
            var result = new GenericInstanceType(generic.ElementType);
            foreach (var argument in generic.GenericArguments)
            {
                result.GenericArguments.Add(Substitute(argument, genericArgument));
            }

            return result;
        }

        return type;
    }

    private MethodReference? GetCompareMethod(StackType type1, StackType type2)
    {
        return (type1, type2) switch
        {
            (StackType.Int32, StackType.Int32) => _references.Compare4,
            (StackType.Int64, StackType.Int64) => _references.Compare8,
            (StackType.NativeInt, StackType.NativeInt) or (StackType.NativeInt, StackType.Int32) or (StackType.Int32, StackType.NativeInt) => _references.CompareNative,
            _ => null,
        };
    }

    private (VariableDefinition First, VariableDefinition Second) GetTemporaries(StackType type)
    {
        if (!_temporaries.TryGetValue(type, out var temporaries))
        {
            var typeSystem = _method.Module.TypeSystem;
            var variableType = type switch
            {
                StackType.Int32 => typeSystem.Int32,
                StackType.Int64 => typeSystem.Int64,
                StackType.NativeInt => typeSystem.IntPtr,
                _ => throw new InvalidOperationException("Unexpected type " + type),
            };

            temporaries = (new VariableDefinition(variableType), new VariableDefinition(variableType));
            _method.Body.Variables.Add(temporaries.First);
            _method.Body.Variables.Add(temporaries.Second);
            _temporaries[type] = temporaries;
        }

        return temporaries;
    }

    private int CreateSite(InstrumentationMap map, int offset, string kind)
    {
        var id = InstrumentationIds.Create(_mvid, _method.MetadataToken.ToInt32(), offset, InstrumentationIds.ComparisonSalt);
        map.Comparisons.Add(_createPoint(id, offset, kind));
        return id;
    }

    private static bool IsPrefixed(Instruction instruction) => instruction.Previous?.OpCode.OpCodeType == OpCodeType.Prefix;

    /// <summary>"x != y" is compiled to "ceq; ldc.i4.0; ceq": the second comparison only negates a boolean.</summary>
    private static bool IsBooleanNegation(Instruction instruction)
    {
        if (instruction.OpCode.Code != Code.Ceq)
            return false;

        var previous = instruction.Previous;
        if (previous is null || previous.OpCode.Code != Code.Ldc_I4 || (int)previous.Operand != 0)
            return false;

        return previous.Previous?.OpCode.Code is Code.Ceq or Code.Cgt or Code.Cgt_Un or Code.Clt or Code.Clt_Un;
    }
}
