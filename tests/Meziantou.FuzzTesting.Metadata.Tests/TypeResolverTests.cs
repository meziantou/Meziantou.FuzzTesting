using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace Meziantou.FuzzTesting.Metadata.Tests;

/// <summary>
/// The resolver must answer the questions of the instrumenters like an independent implementation:
/// <see cref="MetadataLoadContext"/>, searching the same directories in the same order.
/// </summary>
public sealed class TypeResolverTests(ITestOutputHelper output)
{
    public static TheoryData<string> Assemblies => TestAssemblies.All();

    [Theory]
    [MemberData(nameof(Assemblies))]
    public void SameAnswersAsMetadataLoadContext(string name)
    {
        var assembly = TestAssemblies.Get(name);
        string[] directories = [Path.GetDirectoryName(assembly.Path)!, .. assembly.ProbeDirectories, TestEnvironment.FrameworkDirectory];

        using var context = new MetadataLoadContext(new DirectoryAssemblyResolver(directories), coreAssemblyName: "System.Private.CoreLib");
        var loaded = context.LoadFromAssemblyPath(assembly.Path);
        using var resolver = new MetadataTypeResolver([Path.GetDirectoryName(assembly.Path)!, .. assembly.ProbeDirectories]);
        using var peReader = new PEReader(File.OpenRead(assembly.Path));
        var reader = peReader.GetMetadataReader(MetadataReaderOptions.None);
        resolver.Register(reader);
        var loadContextTypes = new LoadContextTypes(context, loaded, reader);

        // "Is this type a value type, and if it's an enum, what is its underlying type?" (StackTypeAnalyzer.FromValueType)
        var types = new List<EntityHandle>();
        types.AddRange(reader.TypeDefinitions.Select(h => (EntityHandle)h));
        types.AddRange(reader.TypeReferences.Select(h => (EntityHandle)h));
        for (var row = 1; row <= reader.GetTableRowCount(TableIndex.TypeSpec); row++)
        {
            var handle = MetadataTokens.TypeSpecificationHandle(row);
            if (reader.GetBlobReader(reader.GetTypeSpecification(handle).Signature).ReadSignatureTypeCode() == SignatureTypeCode.GenericTypeInstance)
            {
                types.Add(handle);
            }
        }

        var mismatches = new List<string>();
        var resolved = 0;
        foreach (var handle in types)
        {
            var expected = Describe(loadContextTypes.Resolve(handle));
            var info = resolver.GetValueTypeInfo(reader, handle);
            var actual = info is null ? "unresolved" : info.Value.IsEnum ? "enum " + info.Value.EnumUnderlyingType!.Value : info.Value.IsValueType ? "valuetype" : "class";
            if (info is not null)
            {
                resolved++;
            }

            if (expected != actual)
            {
                mismatches.Add($"type 0x{MetadataTokens.GetToken(handle):X8} {Name(reader, handle)}: MetadataLoadContext={expected} resolver={actual}");
            }
        }

        // "Is the declaring type of this field a value type?" (SymbolicInstrumenter.IsReferenceTypeField)
        var fields = new List<EntityHandle>();
        fields.AddRange(reader.FieldDefinitions.Select(h => (EntityHandle)h));
        foreach (var handle in reader.MemberReferences)
        {
            var reference = reader.GetMemberReference(handle);
            if (reference.GetKind() == MemberReferenceKind.Field && reference.Parent.Kind is HandleKind.TypeDefinition or HandleKind.TypeReference or HandleKind.TypeSpecification)
            {
                fields.Add(handle);
            }
        }

        foreach (var handle in fields)
        {
            var declaringType = handle.Kind == HandleKind.FieldDefinition
                ? reader.GetFieldDefinition((FieldDefinitionHandle)handle).GetDeclaringType()
                : reader.GetMemberReference((MemberReferenceHandle)handle).Parent;
            var type = loadContextTypes.Resolve(declaringType);
            var expected = type is null ? "unresolved" : type.IsValueType.ToString();
            var actual = resolver.IsDeclaringTypeValueType(reader, handle)?.ToString() ?? "unresolved";
            if (expected != actual)
            {
                mismatches.Add($"field 0x{MetadataTokens.GetToken(handle):X8} of {Name(reader, declaringType)}: MetadataLoadContext={expected} resolver={actual}");
            }
        }

        output.WriteLine($"{types.Count} types ({resolved} resolved), {fields.Count} fields");
        Assert.True(mismatches.Count == 0, $"{mismatches.Count} mismatches:{Environment.NewLine}{string.Join(Environment.NewLine, mismatches.Take(50))}");
    }

    /// <summary>
    /// Finds the type definition of a TypeDef/TypeRef, or of the generic type of a TypeSpec, by name (a MetadataLoadContext
    /// doesn't resolve tokens). <see langword="null"/> when it can't be loaded.
    /// </summary>
    private sealed class LoadContextTypes(MetadataLoadContext context, Assembly assembly, MetadataReader reader)
    {
        private readonly Dictionary<Assembly, Dictionary<(string Namespace, string Name), Type>> _topLevelTypes = [];
        private Dictionary<int, Type>? _definitions;

        public Type? Resolve(EntityHandle handle)
        {
            try
            {
                return ResolveCore(handle);
            }
            catch (Exception ex) when (ex is FileNotFoundException or FileLoadException or TypeLoadException or BadImageFormatException)
            {
                return null;
            }
        }

        private Type? ResolveCore(EntityHandle handle)
        {
            switch (handle.Kind)
            {
                case HandleKind.TypeDefinition:
                    // Assembly.GetTypes() leaves out <Module>, the first row
                    _definitions ??= GetTypes(assembly.GetTypes).Append(assembly.ManifestModule.GetType("<Module>", throwOnError: true, ignoreCase: false)!).ToDictionary(type => type.MetadataToken);
                    return _definitions.GetValueOrDefault(MetadataTokens.GetToken(handle));

                case HandleKind.TypeReference:
                    var reference = reader.GetTypeReference((TypeReferenceHandle)handle);
                    var name = reader.GetString(reference.Name);
                    var scope = reference.ResolutionScope;
                    switch (scope.Kind)
                    {
                        case HandleKind.TypeReference:
                            return ResolveCore(scope)?.GetNestedType(name, BindingFlags.Public | BindingFlags.NonPublic);

                        case HandleKind.AssemblyReference:
                            var assemblyName = reader.GetAssemblyReference((AssemblyReferenceHandle)scope).GetAssemblyName();
                            return FindTopLevelType(context.LoadFromAssemblyName(assemblyName), reader.GetString(reference.Namespace), name);

                        case HandleKind.ModuleDefinition:
                            return FindTopLevelType(assembly, reader.GetString(reference.Namespace), name);

                        default:
                            return null; // other module, or exported type: not resolved by the resolver either
                    }

                case HandleKind.TypeSpecification:
                    var blob = reader.GetBlobReader(reader.GetTypeSpecification((TypeSpecificationHandle)handle).Signature);
                    if (blob.ReadSignatureTypeCode() != SignatureTypeCode.GenericTypeInstance)
                        return null;

                    blob.ReadSignatureTypeCode(); // CLASS or VALUETYPE
                    return ResolveCore(blob.ReadTypeHandle());

                default:
                    return null;
            }
        }

        /// <summary>A top-level type defined in the assembly, or forwarded by it.</summary>
        private Type? FindTopLevelType(Assembly scope, string ns, string name)
        {
            if (!_topLevelTypes.TryGetValue(scope, out var types))
            {
                types = [];
                foreach (var type in GetTypes(scope.GetTypes).Concat(GetTypes(scope.GetForwardedTypes)))
                {
                    if (!type.IsNested)
                    {
                        types.TryAdd((type.Namespace ?? "", type.Name), type);
                    }
                }

                _topLevelTypes.Add(scope, types);
            }

            return types.GetValueOrDefault((ns, name));
        }

        private static IEnumerable<Type> GetTypes(Func<Type[]> getTypes)
        {
            try
            {
                return getTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                return ex.Types.OfType<Type>();
            }
        }
    }

    private static string Describe(Type? type)
    {
        if (type is null)
            return "unresolved";

        if (type.IsEnum)
        {
            // The type of the first instance field (an enum without instance field is "Unknown" for the instrumenters)
            var valueField = type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).FirstOrDefault();
            if (valueField is null)
                return "unresolved";

            return "enum " + (PrimitiveTypes.TryGetValue(valueField.FieldType.FullName ?? "", out var typeCode) ? typeCode.ToString() : valueField.FieldType.FullName);
        }

        return type.IsValueType ? "valuetype" : "class";
    }

    private static readonly Dictionary<string, SignatureTypeCode> PrimitiveTypes = new(StringComparer.Ordinal)
    {
        ["System.Boolean"] = SignatureTypeCode.Boolean,
        ["System.Char"] = SignatureTypeCode.Char,
        ["System.SByte"] = SignatureTypeCode.SByte,
        ["System.Byte"] = SignatureTypeCode.Byte,
        ["System.Int16"] = SignatureTypeCode.Int16,
        ["System.UInt16"] = SignatureTypeCode.UInt16,
        ["System.Int32"] = SignatureTypeCode.Int32,
        ["System.UInt32"] = SignatureTypeCode.UInt32,
        ["System.Int64"] = SignatureTypeCode.Int64,
        ["System.UInt64"] = SignatureTypeCode.UInt64,
        ["System.Single"] = SignatureTypeCode.Single,
        ["System.Double"] = SignatureTypeCode.Double,
        ["System.IntPtr"] = SignatureTypeCode.IntPtr,
        ["System.UIntPtr"] = SignatureTypeCode.UIntPtr,
    };

    private static string Name(MetadataReader reader, EntityHandle handle) => handle.Kind switch
    {
        HandleKind.TypeDefinition => reader.GetString(reader.GetTypeDefinition((TypeDefinitionHandle)handle).Namespace) + "." + reader.GetString(reader.GetTypeDefinition((TypeDefinitionHandle)handle).Name),
        HandleKind.TypeReference => reader.GetString(reader.GetTypeReference((TypeReferenceHandle)handle).Namespace) + "." + reader.GetString(reader.GetTypeReference((TypeReferenceHandle)handle).Name),
        _ => handle.Kind.ToString(),
    };

    /// <summary>Loads the first <c>name.dll</c> found in the directories, in order (the version is ignored, like the resolver does).</summary>
    private sealed class DirectoryAssemblyResolver(string[] directories) : MetadataAssemblyResolver
    {
        public override Assembly? Resolve(MetadataLoadContext context, AssemblyName assemblyName)
        {
            foreach (var directory in directories)
            {
                var path = Path.Combine(directory, assemblyName.Name + ".dll");
                if (File.Exists(path))
                    return context.LoadFromAssemblyPath(path);
            }

            return null;
        }
    }
}
