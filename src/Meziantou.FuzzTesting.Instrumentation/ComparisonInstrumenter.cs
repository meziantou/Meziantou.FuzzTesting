using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using Meziantou.FuzzTesting.Metadata.IL;
using Meziantou.FuzzTesting.Runtime;

namespace Meziantou.FuzzTesting.Instrumentation;

/// <summary>
/// Records the operands of comparisons in the cmp log: integer comparisons (branches and <c>ceq</c>/<c>clt</c>/<c>cgt</c>),
/// switches, and calls to string/span comparison methods (redirected to wrappers that log then call the original).
/// </summary>
internal sealed class ComparisonInstrumenter(InstrumentedMethod method, ISet<string>? isolatedAssemblies = null)
{
    private const string RegexType = "System.Text.RegularExpressions.Regex";

    /// <summary>The first type argument, in the keys, of the collections whose keys are one of <see cref="ValueKeyTypes"/>.</summary>
    private const string ValueKey = "System.ValueType";

    private static readonly HashSet<string> ValueKeyTypes = new(StringComparer.Ordinal) { "System.Byte", "System.SByte", "System.Int16", "System.UInt16", "System.Char", "System.Int32", "System.UInt32", "System.Int64", "System.UInt64", "System.Guid" };

    private static readonly Dictionary<string, Wrapper> RedirectedMethods = CreateRedirectedMethods();
    private static readonly HashSet<string> RedirectedTypes = [.. RedirectedMethods.Keys.Select(key => key[..key.IndexOf("::", StringComparison.Ordinal)])];
    private static readonly Dictionary<string, string[]> WrapperAssemblies = new(StringComparer.Ordinal);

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
        var calls = new List<(ILInstruction Instruction, CalledMethod Called, Wrapper Wrapper)>();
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
            else if (code is ILOpCode.Call or ILOpCode.Callvirt or ILOpCode.Newobj && CalledMethod.Get(method.Reader, instruction.TokenHandle) is { } called)
            {
                var wrapper = GetWrapper(method.Reader, called);
                // A constructor is also called on an existing object ("call Guid::.ctor"): only "newobj" returns the object
                if (wrapper is not null && (wrapper.Kind == WrapperKind.Constructor) == (code == ILOpCode.Newobj) && !UsesIsolatedAssembly(wrapper, isolatedAssemblies))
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

        foreach (var (instruction, called, wrapperInfo) in calls)
        {
            var site = CreateSite(map, instruction, GetSimpleName(method.Reader, called.DeclaringType) + "." + called.Name);
            var wrapper = CreateWrapperReference(called, wrapperInfo);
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

    /// <summary>
    /// The assemblies of the types in the signatures of the wrappers of the shared runtime (e.g. <c>System.Text.RegularExpressions</c>).
    /// The JSON wrappers are not shared: they are loaded in the context of the target and bind to its System.Text.Json.
    /// </summary>
    internal static IEnumerable<string> GetWrapperAssemblies() => RedirectedMethods.Values.Where(wrapper => !wrapper.Json).SelectMany(wrapper => GetWrapperAssemblies(wrapper.Name)).Distinct(StringComparer.OrdinalIgnoreCase);

    private static bool UsesIsolatedAssembly(Wrapper wrapper, ISet<string>? isolatedAssemblies)
    {
        if (wrapper.Json || isolatedAssemblies is null || isolatedAssemblies.Count == 0)
            return false;

        foreach (var assembly in GetWrapperAssemblies(wrapper.Name))
        {
            if (isolatedAssemblies.Contains(assembly))
                return true;
        }

        return false;
    }

    private static string[] GetWrapperAssemblies(string wrapperName)
    {
        lock (WrapperAssemblies)
        {
            if (WrapperAssemblies.TryGetValue(wrapperName, out var result))
                return result;

            var assemblies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var wrapper in typeof(CmpLog).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static).Where(m => m.Name == wrapperName))
            {
                AddType(wrapper.ReturnType);
                foreach (var parameter in wrapper.GetParameters())
                {
                    AddType(parameter.ParameterType);
                }
            }

            result = [.. assemblies];
            WrapperAssemblies[wrapperName] = result;
            return result;

            void AddType(Type type)
            {
                if (type.HasElementType)
                {
                    AddType(type.GetElementType()!);
                    return;
                }

                if (type.IsGenericParameter)
                    return;

                if (type.Assembly.GetName().Name is { } name)
                {
                    assemblies.Add(name);
                }

                if (type.IsGenericType)
                {
                    foreach (var argument in type.GetGenericArguments())
                    {
                        AddType(argument);
                    }
                }
            }
        }
    }

    internal static Wrapper? GetWrapper(MetadataReader reader, CalledMethod method)
    {
        var declaringType = GetDeclaringTypeKey(reader, method.DeclaringType);
        if (declaringType is null || !RedirectedTypes.Contains(declaringType))
            return null;

        string? genericArgument = null;
        var signature = method.DecodeSignature(reader, TypeNameProvider.Instance);
        if (!method.Instantiation.IsNil)
        {
            var arguments = method.DecodeInstantiation(reader, TypeNameProvider.Instance);
            if (arguments.Length is not (1 or 2))
                return null;

            // With two type arguments (the key and the value), only the first one selects the wrapper
            genericArgument = arguments.Length == 1 ? arguments[0] : (ValueKeyTypes.Contains(arguments[0]) ? ValueKey : arguments[0]) + ",*";
        }
        else if (signature.GenericParameterCount > 0)
        {
            return null;
        }

        // A wrapper generic over the type argument of the method is registered with "*"
        return RedirectedMethods.GetValueOrDefault(GetKey(declaringType, method.Name, signature.Header.IsInstance, genericArgument, signature.ParameterTypes))
            ?? (genericArgument is null ? null : RedirectedMethods.GetValueOrDefault(GetKey(declaringType, method.Name, signature.Header.IsInstance, "*", signature.ParameterTypes)));
    }

    /// <summary>
    /// The name of the declaring type in the keys: its full name, or for an instantiated generic type, the name of the
    /// generic type with its first argument when it is a string (<c>Dictionary`2&lt;System.String,*&gt;</c>): the hooks
    /// depend on the type of the keys, whatever the type of the values is (<c>Dictionary&lt;string, string&gt;</c> too).
    /// </summary>
    private static string? GetDeclaringTypeKey(MetadataReader reader, EntityHandle type)
    {
        if (type.Kind != HandleKind.TypeSpecification)
            return TypeNameProvider.GetFullName(reader, type);

        var blob = reader.GetBlobReader(reader.GetTypeSpecification((TypeSpecificationHandle)type).Signature);
        if (blob.ReadByte() != 0x15) // GENERICINST
            return null;

        blob.ReadByte(); // CLASS or VALUETYPE
        var genericType = blob.ReadTypeHandle();
        var count = blob.ReadCompressedInteger();
        var decoder = new SignatureDecoder<string, object?>(TypeNameProvider.Instance, reader, genericContext: null);
        var arguments = new string[count];
        for (var i = 0; i < count; i++)
        {
            var argument = decoder.DecodeType(ref blob);
            arguments[i] = i > 0 ? "*" : argument == "System.String" ? argument : ValueKeyTypes.Contains(argument) ? ValueKey : "*";
        }

        return TypeNameProvider.GetFullName(reader, genericType) + "<" + string.Join(",", arguments) + ">";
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
        return RedirectedMethods.GetValueOrDefault(key)?.Name;
    }

    private static string GetKey(string declaringType, string name, bool hasThis, string? genericArgument, IEnumerable<string> parameters)
    {
        return declaringType + "::" + name + (genericArgument is null ? "" : "<" + genericArgument + ">") + (hasThis ? " instance" : " static") + "(" + string.Join(",", parameters) + ")";
    }

    private static Dictionary<string, Wrapper> CreateRedirectedMethods()
    {
        const string S = "System.String";
        const string C = "System.StringComparison";
        const string ROS = "System.ReadOnlySpan`1<T>";
        const string Span = "System.Span`1<T>";
        const string ROSChar = "System.ReadOnlySpan`1<System.Char>";
        const string M = "System.MemoryExtensions";

        var result = new Dictionary<string, Wrapper>(StringComparer.Ordinal);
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

        const string R = RegexType;
        const string Options = "System.Text.RegularExpressions.RegexOptions";
        const string Timeout = "System.TimeSpan";
        Add(R, "IsMatch", false, null, [S, S], nameof(CmpLog.RegexIsMatch));
        Add(R, "IsMatch", false, null, [S, S, Options], nameof(CmpLog.RegexIsMatchOptions));
        Add(R, "IsMatch", false, null, [S, S, Options, Timeout], nameof(CmpLog.RegexIsMatchOptionsTimeout));
        Add(R, "IsMatch", false, null, [ROSChar, S], nameof(CmpLog.RegexIsMatchSpan));
        Add(R, "IsMatch", false, null, [ROSChar, S, Options], nameof(CmpLog.RegexIsMatchSpanOptions));
        Add(R, "IsMatch", false, null, [ROSChar, S, Options, Timeout], nameof(CmpLog.RegexIsMatchSpanOptionsTimeout));
        Add(R, "IsMatch", true, null, [S], nameof(CmpLog.RegexInstanceIsMatch));
        Add(R, "IsMatch", true, null, [ROSChar], nameof(CmpLog.RegexInstanceIsMatchSpan));
        Add(R, "Match", false, null, [S, S], nameof(CmpLog.RegexMatch));
        Add(R, "Match", false, null, [S, S, Options], nameof(CmpLog.RegexMatchOptions));
        Add(R, "Match", false, null, [S, S, Options, Timeout], nameof(CmpLog.RegexMatchOptionsTimeout));
        Add(R, "Match", true, null, [S], nameof(CmpLog.RegexInstanceMatch));

        // More string and span overloads, comparers
        const string Culture = "System.Globalization.CultureInfo";
        const string CompareOptions = "System.Globalization.CompareOptions";
        const string I = "System.Int32";
        const string B = "System.Boolean";
        Add(S, "Compare", false, null, [S, S, B], nameof(CmpLog.StringCompareIgnoreCase));
        Add(S, "Compare", false, null, [S, S, Culture, CompareOptions], nameof(CmpLog.StringCompareCultureOptions));
        Add(S, "IndexOf", true, null, [S, I], nameof(CmpLog.StringIndexOfStart));
        Add(S, "LastIndexOf", true, null, [S], nameof(CmpLog.StringLastIndexOf));
        Add(S, "LastIndexOf", true, null, [S, C], nameof(CmpLog.StringLastIndexOfComparison));
        Add(M, "EndsWith", false, "System.Char", [ROS, ROS], nameof(CmpLog.CharsEndsWith));
        Add(M, "EndsWith", false, "System.Char", [Span, ROS], nameof(CmpLog.CharsEndsWithSpan));
        Add(M, "StartsWith", false, "System.Char", [Span, ROS], nameof(CmpLog.CharsStartsWithSpan));
        Add(M, "IndexOf", false, "System.Char", [ROS, ROS], nameof(CmpLog.CharsIndexOf));
        Add(M, "IndexOf", false, "System.Char", [Span, ROS], nameof(CmpLog.CharsIndexOfSpan));
        Add(M, "SequenceCompareTo", false, "System.Char", [ROS, ROS], nameof(CmpLog.CharsSequenceCompareTo));
        Add(M, "SequenceCompareTo", false, "System.Byte", [ROS, ROS], nameof(CmpLog.BytesSequenceCompareTo));
        Add(M, "EndsWith", false, null, [ROSChar, ROSChar, C], nameof(CmpLog.CharsEndsWithComparison));
        Add(M, "Contains", false, null, [ROSChar, ROSChar, C], nameof(CmpLog.CharsContainsComparison));
        Add(M, "IndexOf", false, null, [ROSChar, ROSChar, C], nameof(CmpLog.CharsIndexOfComparison));
        Add("System.StringComparer", "Equals", true, null, [S, S], nameof(CmpLog.StringComparerEquals));
        Add("System.StringComparer", "Compare", true, null, [S, S], nameof(CmpLog.StringComparerCompare));
        Add("System.Collections.Generic.IEqualityComparer`1<System.String>", "Equals", true, null, ["T", "T"], nameof(CmpLog.EqualityComparerInterfaceEquals), WrapperKind.GenericType);
        Add("System.Collections.Generic.EqualityComparer`1<System.String>", "Equals", true, null, ["T", "T"], nameof(CmpLog.EqualityComparerEquals), WrapperKind.GenericType);

        // More regex overloads
        const string ROSByte = "System.ReadOnlySpan`1<System.Byte>";
        Add(R, "IsMatch", true, null, [S, I], nameof(CmpLog.RegexInstanceIsMatchStart));
        Add(R, "Match", true, null, [S, I], nameof(CmpLog.RegexInstanceMatchStart));
        Add(R, "Count", true, null, [S], nameof(CmpLog.RegexInstanceCount));
        Add(R, "Count", true, null, [ROSChar], nameof(CmpLog.RegexInstanceCountSpan));
        Add(R, "Count", false, null, [S, S], nameof(CmpLog.RegexCount));
        Add(R, "Count", false, null, [S, S, Options], nameof(CmpLog.RegexCountOptions));
        Add(R, "Matches", true, null, [S], nameof(CmpLog.RegexInstanceMatches));
        Add(R, "Matches", false, null, [S, S], nameof(CmpLog.RegexMatches));
        Add(R, "Matches", false, null, [S, S, Options], nameof(CmpLog.RegexMatchesOptions));
        Add(R, "EnumerateMatches", true, null, [ROSChar], nameof(CmpLog.RegexInstanceEnumerateMatches));
        Add(R, "EnumerateMatches", false, null, [ROSChar, S], nameof(CmpLog.RegexEnumerateMatches));

        // Lookups of string keys in collections (wrappers generic over the type arguments of the collection)
        const string Generic = "System.Collections.Generic.";
        const string Immutable = "System.Collections.Immutable.";
        foreach (var key in new[] { S, ValueKey })
        {
            foreach (var (type, prefix) in new[]
            {
                (Generic + "Dictionary`2", "Dictionary"),
                (Generic + "IDictionary`2", "IDictionary"),
                (Generic + "IReadOnlyDictionary`2", "IReadOnlyDictionary"),
                (Generic + "SortedDictionary`2", "SortedDictionary"),
                (Generic + "SortedList`2", "SortedList"),
                (Generic + "OrderedDictionary`2", "OrderedDictionary"),
                (Immutable + "ImmutableDictionary`2", "ImmutableDictionary"),
                (Immutable + "ImmutableSortedDictionary`2", "ImmutableSortedDictionary"),
                ("System.Collections.Concurrent.ConcurrentDictionary`2", "ConcurrentDictionary"),
                ("System.Collections.Frozen.FrozenDictionary`2", "FrozenDictionary"),
            })
            {
                var dictionary = type + "<" + key + ",*>";
                Add(dictionary, "TryGetValue", true, null, ["T", "T&"], prefix + "TryGetValue", WrapperKind.GenericType);
                Add(dictionary, "ContainsKey", true, null, ["T"], prefix + "ContainsKey", WrapperKind.GenericType);
                if (prefix != "FrozenDictionary") // It returns a reference
                {
                    Add(dictionary, "get_Item", true, null, ["T"], prefix + "GetItem", WrapperKind.GenericType);
                }

                if (prefix is "Dictionary" or "IDictionary" or "SortedDictionary")
                {
                    Add(dictionary, "Remove", true, null, ["T"], prefix + "Remove", WrapperKind.GenericType);
                }
            }

            Add(Generic + "Dictionary`2<" + key + ",*>", "Remove", true, null, ["T", "T&"], nameof(CmpLog.DictionaryRemove), WrapperKind.GenericType);
            Add("System.Collections.Concurrent.ConcurrentDictionary`2<" + key + ",*>", "TryRemove", true, null, ["T", "T&"], nameof(CmpLog.ConcurrentDictionaryTryRemove), WrapperKind.GenericType);
            const string ReadOnlyDictionary = Generic + "IReadOnlyDictionary`2<T,T>";
            Add(Generic + "CollectionExtensions", "GetValueOrDefault", false, key + ",*", [ReadOnlyDictionary, "T"], nameof(CmpLog.GetValueOrDefault), WrapperKind.GenericMethod);
            Add(Generic + "CollectionExtensions", "GetValueOrDefault", false, key + ",*", [ReadOnlyDictionary, "T", "T"], nameof(CmpLog.GetValueOrDefault), WrapperKind.GenericMethod);

            foreach (var (type, name, wrapper, valueType) in new[]
            {
                (Generic + "HashSet`1", "Contains", nameof(CmpLog.HashSetContains), false),
                (Generic + "ISet`1", "Contains", nameof(CmpLog.ISetContains), false),
                (Generic + "IReadOnlySet`1", "Contains", nameof(CmpLog.IReadOnlySetContains), false),
                (Generic + "ICollection`1", "Contains", nameof(CmpLog.ICollectionContains), false),
                (Generic + "List`1", "Contains", nameof(CmpLog.ListContains), false),
                (Generic + "SortedSet`1", "Contains", nameof(CmpLog.SortedSetContains), false),
                ("System.Collections.Frozen.FrozenSet`1", "Contains", nameof(CmpLog.FrozenSetContains), false),
                (Immutable + "ImmutableHashSet`1", "Contains", nameof(CmpLog.ImmutableHashSetContains), false),
                (Immutable + "ImmutableSortedSet`1", "Contains", nameof(CmpLog.ImmutableSortedSetContains), false),
                (Immutable + "ImmutableList`1", "Contains", nameof(CmpLog.ImmutableListContains), false),
                (Immutable + "ImmutableArray`1", "Contains", nameof(CmpLog.ImmutableArrayContains), true),
                (Immutable + "ImmutableArray`1", "IndexOf", nameof(CmpLog.ImmutableArrayIndexOf), true),
                (Generic + "HashSet`1", "Remove", nameof(CmpLog.HashSetRemove), false),
                (Generic + "ICollection`1", "Remove", nameof(CmpLog.ICollectionRemove), false),
                (Generic + "List`1", "Remove", nameof(CmpLog.ListRemove), false),
                (Generic + "List`1", "IndexOf", nameof(CmpLog.ListIndexOf), false),
                (Generic + "IList`1", "IndexOf", nameof(CmpLog.IListIndexOf), false),
            })
            {
                Add(type + "<" + key + ">", name, true, null, ["T"], wrapper, WrapperKind.GenericType, valueType: valueType);
            }
        }

        const string O = "System.Object";
        Add("System.Collections.Hashtable", "get_Item", true, null, [O], nameof(CmpLog.HashtableGetItem));
        Add("System.Collections.Hashtable", "Contains", true, null, [O], nameof(CmpLog.HashtableContains));
        Add("System.Collections.Hashtable", "ContainsKey", true, null, [O], nameof(CmpLog.HashtableContainsKey));
        Add("System.Collections.IDictionary", "get_Item", true, null, [O], nameof(CmpLog.ObjectDictionaryGetItem));
        Add("System.Collections.IDictionary", "Contains", true, null, [O], nameof(CmpLog.ObjectDictionaryContains));
        Add("System.Collections.Specialized.NameValueCollection", "get_Item", true, null, [S], nameof(CmpLog.NameValueCollectionGetItem));

        const string IEnumerableT = "System.Collections.Generic.IEnumerable`1<T>";
        Add("System.Linq.Enumerable", "Contains", false, S, [IEnumerableT, "T"], nameof(CmpLog.EnumerableContainsString));
        Add("System.Linq.Enumerable", "Contains", false, S, [IEnumerableT, "T", "System.Collections.Generic.IEqualityComparer`1<T>"], nameof(CmpLog.EnumerableContainsStringComparer));
        Add("System.Array", "IndexOf", false, S, ["T[]", "T"], nameof(CmpLog.ArrayIndexOfString));

        // C# 14 binds array.Contains(value) to MemoryExtensions
        Add(M, "Contains", false, S, [ROS, "T"], nameof(CmpLog.SpanContainsString));
        Add(M, "Contains", false, S, [Span, "T"], nameof(CmpLog.SpanContainsStringSpan));
        Add(M, "IndexOf", false, S, [ROS, "T"], nameof(CmpLog.SpanIndexOfString));
        Add(M, "IndexOf", false, S, [Span, "T"], nameof(CmpLog.SpanIndexOfStringSpan));

        const string E = "System.Enum";
        const string TypeName = "System.Type";
        Add(E, "Parse", false, null, [TypeName, S], nameof(CmpLog.EnumParse));
        Add(E, "Parse", false, null, [TypeName, S, B], nameof(CmpLog.EnumParseIgnoreCase));
        Add(E, "TryParse", false, null, [TypeName, S, "System.Object&"], nameof(CmpLog.EnumTryParse));
        Add(E, "TryParse", false, null, [TypeName, S, B, "System.Object&"], nameof(CmpLog.EnumTryParseIgnoreCase));
        Add(E, "Parse", false, "*", [S], nameof(CmpLog.EnumParseGeneric), WrapperKind.GenericMethod);
        Add(E, "Parse", false, "*", [S, B], nameof(CmpLog.EnumParseGenericIgnoreCase), WrapperKind.GenericMethod);
        Add(E, "TryParse", false, "*", [S, "T&"], nameof(CmpLog.EnumTryParseGeneric), WrapperKind.GenericMethod);
        Add(E, "TryParse", false, "*", [S, B, "T&"], nameof(CmpLog.EnumTryParseGenericIgnoreCase), WrapperKind.GenericMethod);

        Add(E, "IsDefined", false, null, [TypeName, O], nameof(CmpLog.EnumIsDefined));
        Add(E, "IsDefined", false, "*", ["T"], nameof(CmpLog.EnumIsDefinedGeneric), WrapperKind.GenericMethod);
        Add(E, "Parse", false, "*", [ROSChar], nameof(CmpLog.EnumParseChars), WrapperKind.GenericMethod);
        Add(E, "Parse", false, "*", [ROSChar, B], nameof(CmpLog.EnumParseCharsIgnoreCase), WrapperKind.GenericMethod);
        Add(E, "TryParse", false, "*", [ROSChar, "T&"], nameof(CmpLog.EnumTryParseChars), WrapperKind.GenericMethod);
        Add(E, "TryParse", false, "*", [ROSChar, B, "T&"], nameof(CmpLog.EnumTryParseCharsIgnoreCase), WrapperKind.GenericMethod);

        // System.Text.Json: wrappers in Meziantou.FuzzTesting.Runtime.Json, loaded with the System.Text.Json of the target
        const string Reader = "System.Text.Json.Utf8JsonReader";
        const string Element = "System.Text.Json.JsonElement";
        Add(Reader, "ValueTextEquals", true, null, [S], nameof(CmpLogJson.JsonReaderValueTextEquals), valueType: true, json: true);
        Add(Reader, "ValueTextEquals", true, null, [ROSChar], nameof(CmpLogJson.JsonReaderValueTextEqualsChars), valueType: true, json: true);
        Add(Reader, "ValueTextEquals", true, null, [ROSByte], nameof(CmpLogJson.JsonReaderValueTextEqualsBytes), valueType: true, json: true);
        Add(Element, "TryGetProperty", true, null, [S, Element + "&"], nameof(CmpLogJson.JsonElementTryGetProperty), valueType: true, json: true);
        Add(Element, "TryGetProperty", true, null, [ROSChar, Element + "&"], nameof(CmpLogJson.JsonElementTryGetPropertyChars), valueType: true, json: true);
        Add(Element, "TryGetProperty", true, null, [ROSByte, Element + "&"], nameof(CmpLogJson.JsonElementTryGetPropertyBytes), valueType: true, json: true);
        Add(Element, "GetProperty", true, null, [S], nameof(CmpLogJson.JsonElementGetProperty), valueType: true, json: true);
        Add(Element, "GetProperty", true, null, [ROSChar], nameof(CmpLogJson.JsonElementGetPropertyChars), valueType: true, json: true);
        Add(Element, "GetProperty", true, null, [ROSByte], nameof(CmpLogJson.JsonElementGetPropertyBytes), valueType: true, json: true);
        const string Property = "System.Text.Json.JsonProperty";
        Add(Property, "NameEquals", true, null, [S], nameof(CmpLogJson.JsonPropertyNameEquals), valueType: true, json: true);
        Add(Property, "NameEquals", true, null, [ROSChar], nameof(CmpLogJson.JsonPropertyNameEqualsChars), valueType: true, json: true);
        Add(Property, "NameEquals", true, null, [ROSByte], nameof(CmpLogJson.JsonPropertyNameEqualsBytes), valueType: true, json: true);
        Add("System.Text.Json.Nodes.JsonNode", "get_Item", true, null, [S], nameof(CmpLogJson.JsonNodeGetItem), json: true);
        Add("System.Text.Json.Nodes.JsonObject", "TryGetPropertyValue", true, null, [S, "System.Text.Json.Nodes.JsonNode&"], nameof(CmpLogJson.JsonObjectTryGetPropertyValue), json: true);
        Add("System.Text.Json.Nodes.JsonObject", "ContainsKey", true, null, [S], nameof(CmpLogJson.JsonObjectContainsKey), json: true);
        const string Serializer = "System.Text.Json.JsonSerializer";
        const string JsonOptions = "System.Text.Json.JsonSerializerOptions";
        const string JsonTypeInfo = "System.Text.Json.Serialization.Metadata.JsonTypeInfo`1<T>";
        Add(Serializer, "Deserialize", false, "*", [S, JsonOptions], nameof(CmpLogJson.JsonDeserialize), WrapperKind.GenericMethod, json: true);
        Add(Serializer, "Deserialize", false, "*", [ROSByte, JsonOptions], nameof(CmpLogJson.JsonDeserializeBytes), WrapperKind.GenericMethod, json: true);
        Add(Serializer, "Deserialize", false, "*", [S, JsonTypeInfo], nameof(CmpLogJson.JsonDeserializeTypeInfo), WrapperKind.GenericMethod, json: true);
        Add(Serializer, "Deserialize", false, "*", [ROSByte, JsonTypeInfo], nameof(CmpLogJson.JsonDeserializeBytesTypeInfo), WrapperKind.GenericMethod, json: true);

        // Parsing with formats
        const string Provider = "System.IFormatProvider";
        const string DateStyles = "System.Globalization.DateTimeStyles";
        const string NumberStyles = "System.Globalization.NumberStyles";
        foreach (var name in new[] { "DateTime", "DateTimeOffset" })
        {
            var type = "System." + name;
            var output = type + "&";
            Add(type, "Parse", false, null, [S], name + "Parse");
            Add(type, "Parse", false, null, [S, Provider], name + "ParseProvider");
            Add(type, "TryParse", false, null, [S, output], name + "TryParse");
            Add(type, "TryParse", false, null, [S, Provider, DateStyles, output], name + "TryParseStyles");
            Add(type, "ParseExact", false, null, [S, S, Provider], name + "ParseExact");
            Add(type, "ParseExact", false, null, [S, S, Provider, DateStyles], name + "ParseExactStyles");
            Add(type, "TryParseExact", false, null, [S, S, Provider, DateStyles, output], name + "TryParseExact");
            Add(type, "TryParseExact", false, null, [S, "System.String[]", Provider, DateStyles, output], name + "TryParseExactFormats");
        }

        foreach (var name in new[] { "DateOnly", "TimeOnly" })
        {
            var type = "System." + name;
            Add(type, "Parse", false, null, [S], name + "Parse");
            Add(type, "TryParse", false, null, [S, type + "&"], name + "TryParse");
            Add(type, "ParseExact", false, null, [S, S], name + "ParseExact");
            Add(type, "TryParseExact", false, null, [S, S, type + "&"], name + "TryParseExact");
        }

        Add("System.DateOnly", "TryParseExact", false, null, [S, S, Provider, DateStyles, "System.DateOnly&"], nameof(CmpLog.DateOnlyTryParseExactStyles));
        Add("System.TimeSpan", "Parse", false, null, [S], nameof(CmpLog.TimeSpanParse));
        Add("System.TimeSpan", "TryParse", false, null, [S, "System.TimeSpan&"], nameof(CmpLog.TimeSpanTryParse));
        Add("System.TimeSpan", "ParseExact", false, null, [S, S, Provider], nameof(CmpLog.TimeSpanParseExact));
        Add("System.TimeSpan", "TryParseExact", false, null, [S, S, Provider, "System.TimeSpan&"], nameof(CmpLog.TimeSpanTryParseExact));
        Add("System.Guid", "Parse", false, null, [S], nameof(CmpLog.GuidParse));
        Add("System.Guid", "TryParse", false, null, [S, "System.Guid&"], nameof(CmpLog.GuidTryParse));
        Add("System.Guid", "ParseExact", false, null, [S, S], nameof(CmpLog.GuidParseExact));
        Add("System.Guid", "TryParseExact", false, null, [S, S, "System.Guid&"], nameof(CmpLog.GuidTryParseExact));
        Add("System.Boolean", "Parse", false, null, [S], nameof(CmpLog.BooleanParse));
        Add("System.Boolean", "TryParse", false, null, [S, "System.Boolean&"], nameof(CmpLog.BooleanTryParse));
        Add("System.Version", "Parse", false, null, [S], nameof(CmpLog.VersionParse));
        Add("System.Version", "TryParse", false, null, [S, "System.Version&"], nameof(CmpLog.VersionTryParse));
        Add("System.Net.IPAddress", "Parse", false, null, [S], nameof(CmpLog.IPAddressParse));
        Add("System.Net.IPAddress", "TryParse", false, null, [S, "System.Net.IPAddress&"], nameof(CmpLog.IPAddressTryParse));
        Add("System.Uri", "TryCreate", false, null, [S, "System.UriKind", "System.Uri&"], nameof(CmpLog.UriTryCreate));

        // Numbers: one wrapper per overload, generic over the number (string, UTF-16 and UTF-8 text)
        foreach (var type in new[] { "System.Byte", "System.SByte", "System.Int16", "System.UInt16", "System.Int32", "System.UInt32", "System.Int64", "System.UInt64", "System.Int128", "System.UInt128", "System.Half", "System.Single", "System.Double", "System.Decimal", "System.Numerics.BigInteger" })
        {
            var output = type + "&";
            Add(type, "Parse", false, null, [S], nameof(CmpLog.NumberParse), WrapperKind.DeclaringType, valueType: true);
            Add(type, "TryParse", false, null, [S, output], nameof(CmpLog.NumberTryParse), WrapperKind.DeclaringType, valueType: true);
            Add(type, "TryParse", false, null, [ROSChar, output], nameof(CmpLog.NumberTryParse), WrapperKind.DeclaringType, valueType: true);
            Add(type, "TryParse", false, null, [ROSByte, output], nameof(CmpLog.NumberTryParse), WrapperKind.DeclaringType, valueType: true);
            Add(type, "Parse", false, null, [S, NumberStyles], nameof(CmpLog.NumberParse), WrapperKind.DeclaringType, valueType: true);
            foreach (var text in new[] { S, ROSChar, ROSByte })
            {
                Add(type, "Parse", false, null, [text, Provider], nameof(CmpLog.NumberParse), WrapperKind.DeclaringType, valueType: true);
                Add(type, "Parse", false, null, [text, NumberStyles, Provider], nameof(CmpLog.NumberParse), WrapperKind.DeclaringType, valueType: true);
                Add(type, "TryParse", false, null, [text, Provider, output], nameof(CmpLog.NumberTryParse), WrapperKind.DeclaringType, valueType: true);
                Add(type, "TryParse", false, null, [text, NumberStyles, Provider, output], nameof(CmpLog.NumberTryParse), WrapperKind.DeclaringType, valueType: true);
            }
        }

        // Comparisons of values whose operators are methods (wrappers generic over the value)
        foreach (var type in new[] { "System.Guid", "System.DateTime", "System.DateTimeOffset", "System.DateOnly", "System.TimeOnly", "System.TimeSpan", "System.Decimal", "System.Version" })
        {
            var valueType = type != "System.Version";
            Add(type, "op_Equality", false, null, [type, type], nameof(CmpLog.ValueEquality), WrapperKind.DeclaringType, valueType);
            Add(type, "op_Inequality", false, null, [type, type], nameof(CmpLog.ValueInequality), WrapperKind.DeclaringType, valueType);
            Add(type, "op_LessThan", false, null, [type, type], nameof(CmpLog.ValueLessThan), WrapperKind.DeclaringType, valueType);
            Add(type, "op_LessThanOrEqual", false, null, [type, type], nameof(CmpLog.ValueLessThanOrEqual), WrapperKind.DeclaringType, valueType);
            Add(type, "op_GreaterThan", false, null, [type, type], nameof(CmpLog.ValueGreaterThan), WrapperKind.DeclaringType, valueType);
            Add(type, "op_GreaterThanOrEqual", false, null, [type, type], nameof(CmpLog.ValueGreaterThanOrEqual), WrapperKind.DeclaringType, valueType);
            Add(type, "Equals", true, null, [type], valueType ? nameof(CmpLog.ValueEquals) : nameof(CmpLog.ObjectValueEquals), WrapperKind.DeclaringType, valueType);
            Add(type, "CompareTo", true, null, [type], valueType ? nameof(CmpLog.ValueCompareTo) : nameof(CmpLog.ObjectValueCompareTo), WrapperKind.DeclaringType, valueType);
        }

        Add("System.Uri", "op_Equality", false, null, ["System.Uri", "System.Uri"], nameof(CmpLog.UriEquality));
        Add("System.Uri", "op_Inequality", false, null, ["System.Uri", "System.Uri"], nameof(CmpLog.UriInequality));
        Add("System.Linq.Enumerable", "SequenceEqual", false, "System.Byte", ["System.Collections.Generic.IEnumerable`1<T>", "System.Collections.Generic.IEnumerable`1<T>"], nameof(CmpLog.EnumerableBytesSequenceEqual));

        // Parts of strings, and more spans
        Add(S, "Compare", false, null, [S, I, S, I, I], nameof(CmpLog.StringCompareParts));
        Add(S, "Compare", false, null, [S, I, S, I, I, B], nameof(CmpLog.StringComparePartsIgnoreCase));
        Add(S, "Compare", false, null, [S, I, S, I, I, C], nameof(CmpLog.StringComparePartsComparison));
        Add(S, "CompareOrdinal", false, null, [S, I, S, I, I], nameof(CmpLog.StringCompareOrdinalParts));
        Add(S, "IndexOf", true, null, [S, I, C], nameof(CmpLog.StringIndexOfStartComparison));
        Add(S, "IndexOf", true, null, [S, I, I], nameof(CmpLog.StringIndexOfStartCount));
        Add(S, "IndexOf", true, null, [S, I, I, C], nameof(CmpLog.StringIndexOfStartCountComparison));
        Add(S, "LastIndexOf", true, null, [S, I], nameof(CmpLog.StringLastIndexOfStart));
        Add(S, "LastIndexOf", true, null, [S, I, C], nameof(CmpLog.StringLastIndexOfStartComparison));
        Add(M, "LastIndexOf", false, "System.Char", [ROS, ROS], nameof(CmpLog.CharsLastIndexOf));
        Add(M, "LastIndexOf", false, "System.Byte", [ROS, ROS], nameof(CmpLog.BytesLastIndexOf));
        Add(M, "CompareTo", false, null, [ROSChar, ROSChar, C], nameof(CmpLog.CharsCompareToComparison));
        Add("System.Security.Cryptography.CryptographicOperations", "FixedTimeEquals", false, null, [ROSByte, ROSByte], nameof(CmpLog.BytesFixedTimeEquals));

        // Parsing of spans, with providers and styles
        foreach (var type in new[] { "System.DateTime", "System.DateTimeOffset", "System.DateOnly", "System.TimeOnly", "System.TimeSpan", "System.Guid", "System.Boolean", "System.Net.IPAddress" })
        {
            var valueType = type != "System.Net.IPAddress";
            var output = type + "&";
            Add(type, "TryParse", false, null, [ROSChar, output], nameof(CmpLog.ParsableTryParse), WrapperKind.DeclaringType, valueType);
            if (type is "System.Guid" or "System.Boolean" or "System.Net.IPAddress")
            {
                Add(type, "Parse", false, null, [ROSChar], nameof(CmpLog.ParsableParse), WrapperKind.DeclaringType, valueType);
            }

            if (type is "System.Boolean" or "System.Net.IPAddress") // No public overload with a provider
                continue;

            Add(type, "Parse", false, null, [ROSChar, Provider], nameof(CmpLog.ParsableParse), WrapperKind.DeclaringType, valueType);
            Add(type, "TryParse", false, null, [ROSChar, Provider, output], nameof(CmpLog.ParsableTryParse), WrapperKind.DeclaringType, valueType);
            Add(type, "TryParse", false, null, [S, Provider, output], nameof(CmpLog.ParsableTryParse), WrapperKind.DeclaringType, valueType);
            if (type is not ("System.DateTime" or "System.DateTimeOffset")) // They have their own wrapper
            {
                Add(type, "Parse", false, null, [S, Provider], nameof(CmpLog.ParsableParse), WrapperKind.DeclaringType, valueType);
            }
        }

        foreach (var name in new[] { "DateTime", "DateTimeOffset" })
        {
            var type = "System." + name;
            Add(type, "Parse", false, null, [S, Provider, DateStyles], name + "ParseStyles");
            Add(type, "Parse", false, null, [ROSChar, Provider, DateStyles], name + "ParseChars");
            Add(type, "TryParse", false, null, [ROSChar, Provider, DateStyles, type + "&"], name + "TryParseChars");
            Add(type, "ParseExact", false, null, [ROSChar, ROSChar, Provider, DateStyles], name + "ParseExactChars");
            Add(type, "TryParseExact", false, null, [ROSChar, ROSChar, Provider, DateStyles, type + "&"], name + "TryParseExactChars");
        }

        Add("System.Version", "Parse", false, null, [ROSChar], nameof(CmpLog.VersionParseChars));
        Add("System.Version", "TryParse", false, null, [ROSChar, "System.Version&"], nameof(CmpLog.VersionTryParseChars));
        Add("System.Guid", ".ctor", true, null, [S], nameof(CmpLog.NewGuid), WrapperKind.Constructor, valueType: true);
        Add("System.Version", ".ctor", true, null, [S], nameof(CmpLog.NewVersion), WrapperKind.Constructor);
        Add("System.Uri", ".ctor", true, null, [S], nameof(CmpLog.NewUri), WrapperKind.Constructor);
        Add("System.Uri", ".ctor", true, null, [S, "System.UriKind"], nameof(CmpLog.NewUriKind), WrapperKind.Constructor);

        const string Convert = "System.Convert";
        foreach (var name in new[] { "Byte", "SByte", "Int16", "UInt16", "Int32", "UInt32", "Int64", "UInt64", "Single", "Double", "Decimal" })
        {
            Add(Convert, "To" + name, false, null, [S], "ConvertTo" + name);
            Add(Convert, "To" + name, false, null, [S, Provider], "ConvertTo" + name + "Provider");
            if (name is not ("Single" or "Double" or "Decimal"))
            {
                Add(Convert, "To" + name, false, null, [S, I], "ConvertTo" + name + "Base");
            }
        }

        Add(Convert, "ToBoolean", false, null, [S], nameof(CmpLog.ConvertToBoolean));
        Add(Convert, "ToDateTime", false, null, [S], nameof(CmpLog.ConvertToDateTime));
        Add(Convert, "ToDateTime", false, null, [S, Provider], nameof(CmpLog.ConvertToDateTimeProvider));
        Add(Convert, "FromBase64String", false, null, [S], nameof(CmpLog.ConvertFromBase64String));
        Add(Convert, "TryFromBase64String", false, null, [S, "System.Span`1<System.Byte>", "System.Int32&"], nameof(CmpLog.ConvertTryFromBase64String));
        Add(Convert, "TryFromBase64Chars", false, null, [ROSChar, "System.Span`1<System.Byte>", "System.Int32&"], nameof(CmpLog.ConvertTryFromBase64Chars));
        Add(Convert, "FromHexString", false, null, [S], nameof(CmpLog.ConvertFromHexString));
        Add(Convert, "FromHexString", false, null, [ROSChar], nameof(CmpLog.ConvertFromHexStringChars));

        // Numbers whose operators are methods, and the comparison methods of the other numbers. Not the operators of Half:
        // Equals and CompareTo, that the wrappers use, don't have the same result for NaN.
        foreach (var type in new[] { "System.Int128", "System.UInt128", "System.Numerics.BigInteger" })
        {
            Add(type, "op_Equality", false, null, [type, type], nameof(CmpLog.ValueEquality), WrapperKind.DeclaringType, valueType: true);
            Add(type, "op_Inequality", false, null, [type, type], nameof(CmpLog.ValueInequality), WrapperKind.DeclaringType, valueType: true);
            Add(type, "op_LessThan", false, null, [type, type], nameof(CmpLog.ValueLessThan), WrapperKind.DeclaringType, valueType: true);
            Add(type, "op_LessThanOrEqual", false, null, [type, type], nameof(CmpLog.ValueLessThanOrEqual), WrapperKind.DeclaringType, valueType: true);
            Add(type, "op_GreaterThan", false, null, [type, type], nameof(CmpLog.ValueGreaterThan), WrapperKind.DeclaringType, valueType: true);
            Add(type, "op_GreaterThanOrEqual", false, null, [type, type], nameof(CmpLog.ValueGreaterThanOrEqual), WrapperKind.DeclaringType, valueType: true);
        }

        foreach (var name in new[] { "Byte", "SByte", "Int16", "UInt16", "Int32", "UInt32", "Int64", "UInt64", "Single", "Double", "Int128", "UInt128", "Half", "Numerics.BigInteger" })
        {
            var type = "System." + name;
            Add(type, "Equals", true, null, [type], nameof(CmpLog.ValueEquals), WrapperKind.DeclaringType, valueType: true);
            Add(type, "CompareTo", true, null, [type], nameof(CmpLog.ValueCompareTo), WrapperKind.DeclaringType, valueType: true);
        }

        foreach (var type in new[] { "System.DateTime", "System.DateTimeOffset", "System.TimeSpan", "System.Decimal", "System.Numerics.BigInteger" })
        {
            Add(type, "Compare", false, null, [type, type], nameof(CmpLog.ValueCompare), WrapperKind.DeclaringType, valueType: true);
        }

        // Names in XML
        const string Xml = "System.Xml.";
        const string XName = "System.Xml.Linq.XName";
        Add(Xml + "XmlReader", "GetAttribute", true, null, [S], nameof(CmpLog.XmlReaderGetAttribute));
        Add(Xml + "XmlReader", "MoveToAttribute", true, null, [S], nameof(CmpLog.XmlReaderMoveToAttribute));
        Add(Xml + "XmlReader", "IsStartElement", true, null, [S], nameof(CmpLog.XmlReaderIsStartElement));
        Add(Xml + "XmlReader", "IsStartElement", true, null, [S, S], nameof(CmpLog.XmlReaderIsStartElementNamespace));
        Add(Xml + "XmlElement", "GetAttribute", true, null, [S], nameof(CmpLog.XmlElementGetAttribute));
        Add(Xml + "XmlElement", "HasAttribute", true, null, [S], nameof(CmpLog.XmlElementHasAttribute));
        Add(Xml + "XmlNode", "get_Item", true, null, [S], nameof(CmpLog.XmlNodeGetItem));
        Add(Xml + "XmlAttributeCollection", "get_ItemOf", true, null, [S], nameof(CmpLog.XmlAttributeCollectionGetItem));
        Add(Xml + "Linq.XContainer", "Element", true, null, [XName], nameof(CmpLog.XContainerElement));
        Add(Xml + "Linq.XContainer", "Elements", true, null, [XName], nameof(CmpLog.XContainerElements));
        Add(Xml + "Linq.XContainer", "Descendants", true, null, [XName], nameof(CmpLog.XContainerDescendants));
        Add(Xml + "Linq.XElement", "Attribute", true, null, [XName], nameof(CmpLog.XElementAttribute));
        Add(XName, "op_Equality", false, null, [XName, XName], nameof(CmpLog.XNameEquality));
        Add(XName, "op_Inequality", false, null, [XName, XName], nameof(CmpLog.XNameInequality));
        return result;

        void Add(string type, string name, bool hasThis, string? genericArgument, string[] parameters, string wrapper, WrapperKind kind = WrapperKind.Simple, bool valueType = false, bool json = false)
        {
            result.Add(GetKey(type, name, hasThis, genericArgument, parameters), new Wrapper(wrapper, kind, valueType, json));
        }
    }

    /// <summary>
    /// The static wrapper of CmpLog for a call: same parameters (plus the instance for an instance method, by reference
    /// for a value type) and the site id.
    /// <list type="bullet">
    /// <item><see cref="WrapperKind.Simple"/>: the generic parameter of the method is replaced by its argument (<c>ReadOnlySpan&lt;T&gt;</c> → <c>ReadOnlySpan&lt;byte&gt;</c>).</item>
    /// <item><see cref="WrapperKind.GenericType"/>: the wrapper has the generic parameters of the declaring type (<c>!0</c> → <c>!!0</c>) and is instantiated with its arguments.</item>
    /// <item><see cref="WrapperKind.GenericMethod"/>: the wrapper has the generic parameters of the method and is instantiated with its arguments.</item>
    /// <item><see cref="WrapperKind.Constructor"/>: the wrapper returns the new object.</item>
    /// <item><see cref="WrapperKind.DeclaringType"/>: the wrapper is generic over the declaring type, and is instantiated with it (<c>out int</c> → <c>out !!0</c>).</item>
    /// </list>
    /// </summary>
    private EntityHandle CreateWrapperReference(CalledMethod called, Wrapper wrapper)
    {
        var reader = method.Reader;
        var blob = reader.GetBlobReader(called.Signature);
        var header = blob.ReadSignatureHeader();
        var methodGenericCount = header.IsGeneric ? blob.ReadCompressedInteger() : 0;
        var parameterCount = blob.ReadCompressedInteger();

        byte[]? genericArgument = null;
        var wrapperGenericCount = 0;
        byte[]? instantiation = null;
        var typeParametersAsMethod = false;
        string? declaringType = null;
        switch (wrapper.Kind)
        {
            case WrapperKind.Simple:
                genericArgument = called.Instantiation.IsNil ? null : SignatureBlob.GetFirstTypeArgument(reader, called.Instantiation);
                break;

            case WrapperKind.GenericMethod:
                wrapperGenericCount = methodGenericCount;
                instantiation = reader.GetBlobBytes(called.Instantiation);
                break;

            case WrapperKind.GenericType:
                {
                    // TypeSpec: GENERICINST (CLASS|VALUETYPE) type count args...
                    var typeBlob = reader.GetBlobReader(reader.GetTypeSpecification((TypeSpecificationHandle)called.DeclaringType).Signature);
                    typeBlob.ReadByte();
                    typeBlob.ReadByte();
                    typeBlob.ReadCompressedInteger();
                    wrapperGenericCount = typeBlob.ReadCompressedInteger();
                    var builder = new BlobBuilder();
                    builder.WriteByte(0x0A); // GENERICINST of a MethodSpec
                    builder.WriteCompressedInteger(wrapperGenericCount);
                    builder.WriteBytes(typeBlob.ReadBytes(typeBlob.RemainingBytes));
                    instantiation = builder.ToArray();
                    typeParametersAsMethod = true;
                    break;
                }

            case WrapperKind.DeclaringType:
                {
                    declaringType = TypeNameProvider.GetFullName(reader, called.DeclaringType);
                    wrapperGenericCount = 1;
                    var builder = new BlobBuilder();
                    builder.WriteByte(0x0A); // GENERICINST of a MethodSpec
                    builder.WriteCompressedInteger(1);
                    WriteDeclaringType(builder, declaringType, called, wrapper);
                    instantiation = builder.ToArray();
                    break;
                }
        }

        var signature = new BlobBuilder();
        signature.WriteByte(wrapperGenericCount > 0 ? (byte)0x10 : (byte)0x00); // static, generic
        if (wrapperGenericCount > 0)
        {
            signature.WriteCompressedInteger(wrapperGenericCount);
        }

        var hasInstance = header.IsInstance && wrapper.Kind != WrapperKind.Constructor;
        signature.WriteCompressedInteger(parameterCount + (hasInstance ? 1 : 0) + 1);
        if (wrapper.Kind == WrapperKind.Constructor)
        {
            blob.ReadByte(); // void
            SignatureBlob.WriteType(reader, signature, called.DeclaringType, wrapper.ValueType);
        }
        else
        {
            CopyType(ref blob, isReturnType: true);
        }

        if (hasInstance)
        {
            WriteInstanceType(called, wrapper, signature, wrapperGenericCount);
        }

        for (var i = 0; i < parameterCount; i++)
        {
            CopyType(ref blob);
        }

        signature.WriteByte(SignatureBlob.ElementInt32);
        var reference = method.References.GetOrAddCmpLogMethod(wrapper.Name, signature, wrapper.Json);
        if (instantiation is null)
            return reference;

        return method.References.GetOrAddCmpLogMethodSpecification(reference, instantiation);

        void CopyType(ref BlobReader type, bool isReturnType = false)
        {
            // The declaring type is the generic parameter of the wrapper. Only Parse returns it: int.CompareTo returns an int
            // and bool.TryParse a bool, whatever the type is.
            if (declaringType is not null && (!isReturnType || called.Name == "Parse"))
            {
                var start = type.Offset;
                var name = new SignatureDecoder<string, object?>(TypeNameProvider.Instance, reader, genericContext: null).DecodeType(ref type);
                if (name == declaringType || name == declaringType + "&")
                {
                    if (name != declaringType)
                    {
                        signature.WriteByte(SignatureBlob.ElementByReference);
                    }

                    signature.WriteByte(0x1E); // MVAR
                    signature.WriteCompressedInteger(0);
                    return;
                }

                type.Offset = start;
            }

            SignatureBlob.CopyType(ref type, signature, genericArgument, typeParametersAsMethod);
        }
    }

    /// <summary>Writes the declaring type as the argument of a wrapper: the primitive types have their own code in signatures.</summary>
    private void WriteDeclaringType(BlobBuilder builder, string name, CalledMethod called, Wrapper wrapper)
    {
        if (name.StartsWith("System.", StringComparison.Ordinal) && Enum.TryParse<PrimitiveTypeCode>(name["System.".Length..], ignoreCase: false, out var primitive))
        {
            builder.WriteByte((byte)primitive);
            return;
        }

        SignatureBlob.WriteType(method.Reader, builder, called.DeclaringType, IsValueType(called, wrapper));
    }

    private bool IsValueType(CalledMethod called, Wrapper wrapper)
        => wrapper.ValueType || (method.Context.TypeResolver?.GetValueTypeInfo(method.Reader, called.DeclaringType)?.IsValueType ?? false);

    private void WriteInstanceType(CalledMethod called, Wrapper wrapper, BlobBuilder signature, int genericCount)
    {
        var reader = method.Reader;
        if (TypeNameProvider.GetFullName(reader, called.DeclaringType) == "System.String")
        {
            signature.WriteByte(SignatureBlob.ElementString);
            return;
        }

        var isValueType = IsValueType(called, wrapper);
        if (isValueType)
        {
            // The instance of a value type is passed by reference
            signature.WriteByte(0x10); // BYREF
        }

        if (wrapper.Kind == WrapperKind.DeclaringType)
        {
            signature.WriteByte(0x1E); // MVAR
            signature.WriteCompressedInteger(0);
            return;
        }

        if (wrapper.Kind != WrapperKind.GenericType)
        {
            SignatureBlob.WriteType(reader, signature, called.DeclaringType, isValueType);
            return;
        }

        // The generic type instantiated with the generic parameters of the wrapper: Dictionary`2<!!0, !!1>
        var typeBlob = reader.GetBlobReader(reader.GetTypeSpecification((TypeSpecificationHandle)called.DeclaringType).Signature);
        signature.WriteByte(typeBlob.ReadByte()); // GENERICINST
        signature.WriteByte(typeBlob.ReadByte()); // CLASS or VALUETYPE
        signature.WriteCompressedInteger(typeBlob.ReadCompressedInteger());
        signature.WriteCompressedInteger(genericCount);
        for (var i = 0; i < genericCount; i++)
        {
            signature.WriteByte(0x1E); // MVAR
            signature.WriteCompressedInteger(i);
        }
    }

    private static string GetSimpleName(MetadataReader reader, EntityHandle type) => type.Kind switch
    {
        HandleKind.TypeSpecification => GetSimpleName(reader, GetGenericType(reader, (TypeSpecificationHandle)type)),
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
            (StackType.Float, StackType.Float) => references.CompareFloat,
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
                StackType.Float => e => e.Double(),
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

    private static EntityHandle GetGenericType(MetadataReader reader, TypeSpecificationHandle type)
    {
        var blob = reader.GetBlobReader(reader.GetTypeSpecification(type).Signature);
        if (blob.ReadByte() != 0x15)
            return default;

        blob.ReadByte();
        return blob.ReadTypeHandle();
    }
}

internal enum WrapperKind
{
    /// <summary>A non-generic wrapper (the argument of a generic method is substituted).</summary>
    Simple,

    /// <summary>A wrapper with the generic parameters of the declaring type (<c>Dictionary&lt;TKey, TValue&gt;</c>).</summary>
    GenericType,

    /// <summary>A wrapper with the generic parameters of the method (<c>Enum.Parse&lt;TEnum&gt;</c>).</summary>
    GenericMethod,

    /// <summary>A wrapper generic over the declaring type itself (<c>int.Parse</c> becomes <c>CmpLog.NumberParse&lt;int&gt;</c>).</summary>
    DeclaringType,

    /// <summary>A wrapper that creates the object (<c>new Guid(text)</c>).</summary>
    Constructor,
}

/// <summary>A CmpLog wrapper. <paramref name="ValueType"/>: the declaring type is a value type (the instance is passed by reference).</summary>
/// <param name="Name">Name of the static wrapper method.</param>
/// <param name="Kind">How the wrapper is generic.</param>
/// <param name="ValueType">The declaring type is a value type (the instance is passed by reference).</param>
/// <param name="Json">The wrapper is a method of <c>CmpLogJson</c> (Meziantou.FuzzTesting.Runtime.Json) rather than <c>CmpLog</c>.</param>
internal sealed record Wrapper(string Name, WrapperKind Kind, bool ValueType, bool Json = false);
