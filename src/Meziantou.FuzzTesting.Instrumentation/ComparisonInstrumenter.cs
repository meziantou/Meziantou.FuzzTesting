using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using Meziantou.FuzzTesting.Metadata.IL;
using Meziantou.FuzzTesting.Runtime;

namespace Meziantou.FuzzTesting.Instrumentation;

/// <summary>
/// Records the operands of comparisons in the cmp log: integer comparisons (branches and <c>ceq</c>/<c>clt</c>/<c>cgt</c>),
/// switches, and calls to string/span comparison methods (redirected to wrappers that log then call the original).
/// </summary>
internal sealed class ComparisonInstrumenter(InstrumentedMethod method)
{
    private static readonly Dictionary<string, string> RedirectedMethods = CreateRedirectedMethods();

    private readonly Dictionary<StackType, (int First, int Second)> _temporaries = [];

    /// <summary>Instruments the method. Must be called on the original body, before other changes.</summary>
    public void Instrument(InstrumentationMap map)
    {
        var body = method.Body;
        var references = method.References;
        var stackTypes = StackTypeAnalyzer.Analyze(method);

        // Decide everything on the original body, then rewrite
        var integerComparisons = new List<(ILInstruction Instruction, StackType Type1, StackType Type2, CmpKind Kind)>();
        var switches = new List<ILInstruction>();
        var calls = new List<(ILInstruction Instruction, CalledMethod Called, string Wrapper)>();
        foreach (var instruction in method.Original)
        {
            if (method.IsPrefixed(instruction))
                continue;

            var code = ILCode.Canonical(instruction);
            var kind = GetComparisonKind(code);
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
            else if (code == ILOpCode.Switch)
            {
                if (stackTypes is not null && stackTypes.TryGetValue(instruction, out var stack) && stack.Length >= 1 && stack[^1] == StackType.Int32)
                {
                    switches.Add(instruction);
                }
            }
            else if (code is ILOpCode.Call or ILOpCode.Callvirt && CalledMethod.Get(method.Reader, instruction.TokenHandle) is { } called)
            {
                var wrapper = GetWrapperName(method.Reader, called);
                if (wrapper is not null)
                {
                    calls.Add((instruction, called, wrapper));
                }
            }
        }

        foreach (var (instruction, type1, type2, kind) in integerComparisons)
        {
            var site = CreateSite(map, instruction, kind.ToString());
            var (local1, _) = GetTemporaries(type1);
            var local2 = type1 == type2 ? GetTemporaries(type2).Second : GetTemporaries(type2).First;
            var compareMethod = GetCompareMethod(type1, type2)!.Value;
            var widen = compareMethod == references.CompareNative;

            var instructions = new List<ILInstruction>
            {
                ILInstruction.StoreLocal(local2),
                ILInstruction.StoreLocal(local1),
                ILInstruction.LoadLocal(local1),
            };

            if (widen && type1 == StackType.Int32)
                instructions.Add(ILInstruction.Create(ILOpCode.Conv_i));

            instructions.Add(ILInstruction.LoadLocal(local2));
            if (widen && type2 == StackType.Int32)
                instructions.Add(ILInstruction.Create(ILOpCode.Conv_i));

            instructions.Add(ILCode.Ldc(site));
            instructions.Add(ILCode.Ldc((int)kind));
            instructions.Add(ILCode.Call(compareMethod));
            instructions.Add(ILInstruction.LoadLocal(local1));
            instructions.Add(ILInstruction.LoadLocal(local2));
            body.InsertBefore(instruction, redirectReferences: true, [.. instructions]);
        }

        foreach (var instruction in switches)
        {
            var site = CreateSite(map, instruction, "Switch");
            body.InsertBefore(instruction, redirectReferences: true, ILCode.Dup(), ILCode.Ldc(instruction.SwitchTargets.Length), ILCode.Ldc(site), ILCode.Call(references.Switch));
        }

        foreach (var (instruction, called, wrapperName) in calls)
        {
            var site = CreateSite(map, instruction, GetSimpleName(method.Reader, called.DeclaringType) + "." + called.Name);
            var wrapper = CreateWrapperReference(called, wrapperName);
            body.InsertBefore(instruction, redirectReferences: true, ILCode.Ldc(site));
            instruction.OpCode = ILOpCode.Call;
            instruction.Operand = System.Reflection.Metadata.Ecma335.MetadataTokens.GetToken(wrapper);
        }
    }

    internal static CmpKind GetComparisonKind(ILOpCode code) => code switch
    {
        ILOpCode.Beq or ILOpCode.Ceq => CmpKind.Equal,
        ILOpCode.Bne_un => CmpKind.NotEqual,
        ILOpCode.Blt or ILOpCode.Clt => CmpKind.LessThan,
        ILOpCode.Ble => CmpKind.LessThanOrEqual,
        ILOpCode.Bgt or ILOpCode.Cgt => CmpKind.GreaterThan,
        ILOpCode.Bge => CmpKind.GreaterThanOrEqual,
        ILOpCode.Blt_un or ILOpCode.Clt_un => CmpKind.LessThanUnsigned,
        ILOpCode.Ble_un => CmpKind.LessThanOrEqualUnsigned,
        ILOpCode.Bgt_un or ILOpCode.Cgt_un => CmpKind.GreaterThanUnsigned,
        ILOpCode.Bge_un => CmpKind.GreaterThanOrEqualUnsigned,
        _ => CmpKind.Unknown,
    };

    /// <summary>Returns the name of the CmpLog wrapper replacing a call, or <see langword="null"/>.</summary>
    internal static string? GetWrapperName(MetadataReader reader, CalledMethod method)
    {
        var declaringType = TypeNameProvider.GetFullName(reader, method.DeclaringType);
        if (declaringType is not ("System.String" or "System.MemoryExtensions" or "System.Linq.Enumerable"))
            return null;

        string? genericArgument = null;
        var signature = method.DecodeSignature(reader, TypeNameProvider.Instance);
        if (!method.Instantiation.IsNil)
        {
            var arguments = method.DecodeInstantiation(reader, TypeNameProvider.Instance);
            if (arguments.Length != 1)
                return null;

            genericArgument = arguments[0];
        }
        else if (signature.GenericParameterCount > 0)
        {
            return null;
        }

        return GetWrapperName(declaringType, method.Name, signature.Header.IsInstance, genericArgument, signature.ParameterTypes);
    }

    /// <summary>Returns the name of the CmpLog wrapper replacing a call, or <see langword="null"/>.</summary>
    /// <param name="declaringType">Full name of the declaring type (<c>System.String</c>).</param>
    /// <param name="name">Name of the method.</param>
    /// <param name="hasThis">The method is an instance method.</param>
    /// <param name="genericArgument">Full name of the type argument of a generic method instantiation (<c>System.Byte</c>).</param>
    /// <param name="parameters">Parameter types as formatted by <see cref="TypeNameProvider"/> (generic parameters are <c>T</c>).</param>
    internal static string? GetWrapperName(string declaringType, string name, bool hasThis, string? genericArgument, IEnumerable<string> parameters)
    {
        var key = GetKey(declaringType, name, hasThis, genericArgument, parameters);
        return RedirectedMethods.GetValueOrDefault(key);
    }

    private static string GetKey(string declaringType, string name, bool hasThis, string? genericArgument, IEnumerable<string> parameters)
    {
        return declaringType + "::" + name + (genericArgument is null ? "" : "<" + genericArgument + ">") + (hasThis ? " instance" : " static") + "(" + string.Join(",", parameters) + ")";
    }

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

    /// <summary>
    /// The static wrapper of CmpLog for a call: same parameters (plus the instance for an instance method) and the site id.
    /// The generic parameter of the method is replaced by its argument (<c>ReadOnlySpan&lt;T&gt;</c> → <c>ReadOnlySpan&lt;byte&gt;</c>).
    /// </summary>
    private MemberReferenceHandle CreateWrapperReference(CalledMethod called, string wrapperName)
    {
        var reader = method.Reader;
        var genericArgument = called.Instantiation.IsNil ? null : SignatureBlob.GetFirstTypeArgument(reader, called.Instantiation);
        var blob = reader.GetBlobReader(called.Signature);
        var header = blob.ReadSignatureHeader();
        if (header.IsGeneric)
        {
            blob.ReadCompressedInteger();
        }

        var parameterCount = blob.ReadCompressedInteger();
        var signature = new BlobBuilder();
        signature.WriteByte(0x00); // static
        signature.WriteCompressedInteger(parameterCount + (header.IsInstance ? 1 : 0) + 1);
        SignatureBlob.CopyType(ref blob, signature, genericArgument); // return type
        if (header.IsInstance)
        {
            if (TypeNameProvider.GetFullName(reader, called.DeclaringType) == "System.String")
            {
                signature.WriteByte(SignatureBlob.ElementString);
            }
            else
            {
                var isValueType = method.Context.TypeResolver?.GetValueTypeInfo(reader, called.DeclaringType)?.IsValueType ?? false;
                SignatureBlob.WriteType(reader, signature, called.DeclaringType, isValueType);
            }
        }

        for (var i = 0; i < parameterCount; i++)
        {
            SignatureBlob.CopyType(ref blob, signature, genericArgument);
        }

        signature.WriteByte(SignatureBlob.ElementInt32);
        return method.References.GetOrAddCmpLogMethod(wrapperName, signature);
    }

    private static string GetSimpleName(MetadataReader reader, EntityHandle type) => type.Kind switch
    {
        HandleKind.TypeReference => reader.GetString(reader.GetTypeReference((TypeReferenceHandle)type).Name),
        HandleKind.TypeDefinition => reader.GetString(reader.GetTypeDefinition((TypeDefinitionHandle)type).Name),
        _ => TypeNameProvider.GetFullName(reader, type),
    };

    private MemberReferenceHandle? GetCompareMethod(StackType type1, StackType type2)
    {
        var references = method.References;
        return (type1, type2) switch
        {
            (StackType.Int32, StackType.Int32) => references.Compare4,
            (StackType.Int64, StackType.Int64) => references.Compare8,
            (StackType.NativeInt, StackType.NativeInt) or (StackType.NativeInt, StackType.Int32) or (StackType.Int32, StackType.NativeInt) => references.CompareNative,
            _ => null,
        };
    }

    private (int First, int Second) GetTemporaries(StackType type)
    {
        if (!_temporaries.TryGetValue(type, out var temporaries))
        {
            Action<SignatureTypeEncoder> encode = type switch
            {
                StackType.Int32 => e => e.Int32(),
                StackType.Int64 => e => e.Int64(),
                StackType.NativeInt => e => e.IntPtr(),
                _ => throw new InvalidOperationException("Unexpected type " + type),
            };

            temporaries = (method.Body.AddLocal(encode), method.Body.AddLocal(encode));
            _temporaries[type] = temporaries;
        }

        return temporaries;
    }

    private int CreateSite(InstrumentationMap map, ILInstruction instruction, string kind)
    {
        var offset = instruction.OriginalOffset;
        var id = InstrumentationIds.Create(method.Mvid, method.Token, offset, InstrumentationIds.ComparisonSalt);
        map.Comparisons.Add(method.CreatePoint(id, offset, kind));
        return id;
    }

    /// <summary>"x != y" is compiled to "ceq; ldc.i4.0; ceq": the second comparison only negates a boolean.</summary>
    private bool IsBooleanNegation(ILInstruction instruction)
    {
        if (ILCode.Canonical(instruction) != ILOpCode.Ceq)
            return false;

        var previous = method.GetOriginalPrevious(instruction);
        if (previous is null || !ILCode.TryGetInt32(previous, out var value) || value != 0)
            return false;

        return method.GetOriginalPrevious(previous) is { } comparison && ILCode.Canonical(comparison) is ILOpCode.Ceq or ILOpCode.Cgt or ILOpCode.Cgt_un or ILOpCode.Clt or ILOpCode.Clt_un;
    }
}
