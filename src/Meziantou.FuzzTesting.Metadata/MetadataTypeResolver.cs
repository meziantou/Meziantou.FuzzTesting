using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace Meziantou.FuzzTesting.Metadata;

/// <summary>A type definition in a loaded module.</summary>
public readonly record struct ResolvedType(MetadataReader Reader, TypeDefinitionHandle Handle)
{
    public TypeDefinition Definition => Reader.GetTypeDefinition(Handle);

    public string FullName
    {
        get
        {
            var definition = Definition;
            var name = Reader.GetString(definition.Name);
            var declaring = definition.GetDeclaringType();
            if (!declaring.IsNil)
                return new ResolvedType(Reader, declaring).FullName + "/" + name;

            var ns = Reader.GetString(definition.Namespace);
            return ns.Length == 0 ? name : ns + "." + name;
        }
    }
}

/// <summary>What the instrumenters need to know about a value type.</summary>
/// <param name="IsValueType">The type derives from System.ValueType or System.Enum.</param>
/// <param name="EnumUnderlyingType">Primitive type of the <c>value__</c> field of an enum; <see langword="null"/> otherwise.</param>
public readonly record struct ValueTypeInfo(bool IsValueType, SignatureTypeCode? EnumUnderlyingType)
{
    public bool IsEnum => EnumUnderlyingType is not null;
}

/// <summary>Minimal type resolver over System.Reflection.Metadata.</summary>
/// <remarks>
/// Referenced assemblies are loaded from the folder of the target, the extra folders, then the shared framework folder.
/// Type forwarders (ExportedType rows) are followed. Readers are cached and kept open until the resolver is disposed.
/// </remarks>
public sealed class MetadataTypeResolver : IDisposable
{
    private readonly List<string> _searchDirectories = [];
    private readonly ConcurrentDictionary<string, LoadedModule?> _modules = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<PEReader> _peReaders = [];
    private readonly Lock _lock = new();

    public MetadataTypeResolver(IEnumerable<string> searchDirectories)
    {
        ArgumentNullException.ThrowIfNull(searchDirectories);
        _searchDirectories.AddRange(searchDirectories);
        var frameworkDirectory = Path.GetDirectoryName(typeof(object).Assembly.Location);
        if (frameworkDirectory is not null)
        {
            _searchDirectories.Add(frameworkDirectory);
        }
    }

    /// <summary>Loads (and caches) an assembly by file, e.g. the target being rewritten.</summary>
    public MetadataReader LoadFile(string path)
    {
        var module = LoadModule(path) ?? throw new BadImageFormatException($"'{path}' has no metadata");
        var name = module.Reader.IsAssembly ? module.Reader.GetString(module.Reader.GetAssemblyDefinition().Name) : Path.GetFileNameWithoutExtension(path);
        _modules.TryAdd(name, module);
        return module.Reader;
    }

    /// <summary>Registers a reader that is owned by the caller (e.g. the reader of the assembly being rewritten).</summary>
    public void Register(MetadataReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (reader.IsAssembly)
        {
            _modules.TryAdd(reader.GetString(reader.GetAssemblyDefinition().Name), new LoadedModule(reader));
        }
    }

    /// <summary>Is this TypeDef/TypeRef/TypeSpec a value type, and if it's an enum, what is its underlying type? <see langword="null"/> when it can't be resolved.</summary>
    /// <remarks>Same answer as Mono.Cecil's <c>TypeReference.Resolve()</c> then <c>IsValueType</c>/<c>IsEnum</c>, which the instrumenters used before (see <c>StackTypeProvider.FromValueType</c>).</remarks>
    public ValueTypeInfo? GetValueTypeInfo(MetadataReader reader, EntityHandle type)
    {
        var resolved = Resolve(reader, type);
        if (resolved is null)
            return null;

        var (definitionReader, handle) = resolved.Value;
        var definition = definitionReader.GetTypeDefinition(handle);
        var baseType = GetFullName(definitionReader, definition.BaseType);
        var isEnum = baseType == "System.Enum";
        var isValueType = isEnum || (baseType == "System.ValueType" && resolved.Value.FullName != "System.Enum");
        if (!isEnum)
            return new ValueTypeInfo(isValueType, EnumUnderlyingType: null);

        foreach (var fieldHandle in definition.GetFields())
        {
            var field = definitionReader.GetFieldDefinition(fieldHandle);
            if ((field.Attributes & System.Reflection.FieldAttributes.Static) != 0)
                continue;

            var signature = definitionReader.GetBlobReader(field.Signature);
            if (signature.ReadSignatureHeader().Kind != SignatureKind.Field)
                return null;

            var typeCode = SkipCustomModifiers(ref signature);
            return new ValueTypeInfo(IsValueType: true, typeCode);
        }

        return null; // an enum without instance field is "Unknown" (as with Mono.Cecil)
    }

    /// <summary>Is the declaring type of this field (FieldDef or MemberRef) a value type? <see langword="null"/> when it can't be resolved.</summary>
    /// <remarks>Used by <c>SymbolicInstrumenter.IsReferenceTypeField</c>; same answer as Mono.Cecil's <c>field.DeclaringType.Resolve().IsValueType</c>.</remarks>
    public bool? IsDeclaringTypeValueType(MetadataReader reader, EntityHandle field)
    {
        ArgumentNullException.ThrowIfNull(reader);
        EntityHandle declaringType;
        switch (field.Kind)
        {
            case HandleKind.FieldDefinition:
                declaringType = reader.GetFieldDefinition((FieldDefinitionHandle)field).GetDeclaringType();
                break;
            case HandleKind.MemberReference:
                declaringType = reader.GetMemberReference((MemberReferenceHandle)field).Parent;
                break;
            default:
                throw new ArgumentException($"{field.Kind} isn't a field", nameof(field));
        }

        return GetValueTypeInfo(reader, declaringType)?.IsValueType;
    }

    /// <summary>Resolves a TypeDef, TypeRef or TypeSpec (generic instantiations resolve to the generic type definition).</summary>
    public ResolvedType? Resolve(MetadataReader reader, EntityHandle type)
    {
        ArgumentNullException.ThrowIfNull(reader);
        switch (type.Kind)
        {
            case HandleKind.TypeDefinition:
                return new ResolvedType(reader, (TypeDefinitionHandle)type);

            case HandleKind.TypeReference:
                return ResolveTypeReference(reader, (TypeReferenceHandle)type, depth: 0);

            case HandleKind.TypeSpecification:
                {
                    var signature = reader.GetBlobReader(reader.GetTypeSpecification((TypeSpecificationHandle)type).Signature);
                    var typeCode = signature.ReadSignatureTypeCode();
                    if (typeCode == SignatureTypeCode.GenericTypeInstance)
                    {
                        typeCode = signature.ReadSignatureTypeCode();
                    }

                    if (typeCode is SignatureTypeCode.TypeHandle)
                        return Resolve(reader, signature.ReadTypeHandle());

                    return null; // arrays, pointers, generic parameters...
                }

            default:
                return null;
        }
    }

    private ResolvedType? ResolveTypeReference(MetadataReader reader, TypeReferenceHandle handle, int depth)
    {
        if (depth > 32)
            return null;

        var reference = reader.GetTypeReference(handle);
        var name = reader.GetString(reference.Name);
        var ns = reader.GetString(reference.Namespace);
        var scope = reference.ResolutionScope;
        switch (scope.Kind)
        {
            case HandleKind.TypeReference:
                {
                    var declaring = ResolveTypeReference(reader, (TypeReferenceHandle)scope, depth + 1);
                    return declaring is null ? null : FindNestedType(declaring.Value, name);
                }

            case HandleKind.AssemblyReference:
                {
                    var assemblyReader = LoadAssembly(reader.GetString(reader.GetAssemblyReference((AssemblyReferenceHandle)scope).Name));
                    return assemblyReader is null ? null : FindTopLevelType(assemblyReader, ns, name, depth);
                }

            case HandleKind.ModuleDefinition:
                return FindTopLevelType(reader, ns, name, depth);

            default:
                // Nil (exported type lookup) or ModuleRef (multi-module assemblies): not supported by this spike
                return scope.IsNil ? FindTopLevelType(reader, ns, name, depth) : null;
        }
    }

    private ResolvedType? FindTopLevelType(MetadataReader reader, string ns, string name, int depth)
    {
        foreach (var handle in reader.TypeDefinitions)
        {
            var definition = reader.GetTypeDefinition(handle);
            if (definition.GetDeclaringType().IsNil && reader.StringComparer.Equals(definition.Name, name) && reader.StringComparer.Equals(definition.Namespace, ns))
                return new ResolvedType(reader, handle);
        }

        // Type forwarders
        foreach (var exportedHandle in reader.ExportedTypes)
        {
            var exported = reader.GetExportedType(exportedHandle);
            if (!reader.StringComparer.Equals(exported.Name, name) || !reader.StringComparer.Equals(exported.Namespace, ns))
                continue;

            if (exported.Implementation.Kind == HandleKind.AssemblyReference)
            {
                var target = LoadAssembly(reader.GetString(reader.GetAssemblyReference((AssemblyReferenceHandle)exported.Implementation).Name));
                return target is null || depth > 32 ? null : FindTopLevelType(target, ns, name, depth + 1);
            }
        }

        return null;
    }

    private static ResolvedType? FindNestedType(ResolvedType declaring, string name)
    {
        var reader = declaring.Reader;
        foreach (var nested in declaring.Definition.GetNestedTypes())
        {
            if (reader.StringComparer.Equals(reader.GetTypeDefinition(nested).Name, name))
                return new ResolvedType(reader, nested);
        }

        return null;
    }

    private MetadataReader? LoadAssembly(string name)
    {
        var module = _modules.GetOrAdd(name, static (name, self) =>
        {
            foreach (var directory in self._searchDirectories)
            {
                var path = Path.Combine(directory, name + ".dll");
                if (File.Exists(path))
                {
                    try
                    {
                        return self.LoadModule(path);
                    }
                    catch (BadImageFormatException)
                    {
                    }
                }
            }

            return null;
        }, this);
        return module?.Reader;
    }

    private LoadedModule? LoadModule(string path)
    {
        var peReader = new PEReader(ImmutableCollectionsMarshal.AsImmutableArray(File.ReadAllBytes(path)));
        if (!peReader.HasMetadata)
        {
            peReader.Dispose();
            return null;
        }

        lock (_lock)
        {
            _peReaders.Add(peReader);
        }

        return new LoadedModule(peReader.GetMetadataReader(MetadataReaderOptions.None));
    }

    private static string? GetFullName(MetadataReader reader, EntityHandle handle)
    {
        if (handle.IsNil)
            return null;

        switch (handle.Kind)
        {
            case HandleKind.TypeDefinition:
                return new ResolvedType(reader, (TypeDefinitionHandle)handle).FullName;
            case HandleKind.TypeReference:
                var reference = reader.GetTypeReference((TypeReferenceHandle)handle);
                var name = reader.GetString(reference.Name);
                if (reference.ResolutionScope.Kind == HandleKind.TypeReference)
                    return GetFullName(reader, reference.ResolutionScope) + "/" + name;

                var ns = reader.GetString(reference.Namespace);
                return ns.Length == 0 ? name : ns + "." + name;
            default:
                return null;
        }
    }

    private static SignatureTypeCode SkipCustomModifiers(ref BlobReader reader)
    {
        while (true)
        {
            var typeCode = reader.ReadSignatureTypeCode();
            if (typeCode is SignatureTypeCode.RequiredModifier or SignatureTypeCode.OptionalModifier)
            {
                reader.ReadTypeHandle();
                continue;
            }

            return typeCode;
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            foreach (var reader in _peReaders)
            {
                reader.Dispose();
            }

            _peReaders.Clear();
        }
    }

    private sealed record LoadedModule(MetadataReader Reader);
}
