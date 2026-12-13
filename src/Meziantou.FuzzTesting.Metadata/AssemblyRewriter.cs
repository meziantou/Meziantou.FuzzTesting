using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Meziantou.FuzzTesting.Metadata.IL;

namespace Meziantou.FuzzTesting.Metadata;

public sealed class RewriterOptions
{
    /// <summary>Hooks to modify the method bodies. <see langword="null"/> for a plain round trip.</summary>
    public IAssemblyRewriteHandler? Handler { get; init; }

    public MaxStackMode MaxStackMode { get; init; } = MaxStackMode.Compute;

    /// <summary>Rewrites the portable PDB (next to the input, or embedded). Default: <see langword="true"/>.</summary>
    public bool RewritePdb { get; init; } = true;

    /// <summary>Folders searched for the references of the target (in addition to its folder and the shared framework). When <see langword="null"/>, no type resolver is created.</summary>
    public IEnumerable<string>? TypeResolverSearchDirectories { get; init; }
}

public enum PdbKind
{
    None,
    External,
    Embedded,
}

public sealed class RewriteResult
{
    public int MethodBodyCount { get; internal set; }

    /// <summary>Bodies whose computed max stack differs from the original header (only relevant for a plain round trip).</summary>
    public int MaxStackDifferences { get; internal set; }

    /// <summary>Bodies whose computed max stack is above the original header.</summary>
    public int MaxStackHigherThanOriginal { get; internal set; }

    public PdbKind Pdb { get; internal set; }

    public bool Win32ResourcesCopied { get; internal set; }

    public bool WasReadyToRun { get; internal set; }

    public bool WasStrongNameSigned { get; internal set; }

    /// <summary>What was dropped or couldn't be copied as is.</summary>
    public List<string> Warnings { get; } = [];

    public Dictionary<MethodDefinitionHandle, EncodedMethodBody> Bodies { get; } = [];
}

/// <summary>Copies a managed assembly and its portable PDB with System.Reflection.Metadata only. Every row keeps its number, so tokens stay valid; every method body is decoded and re-encoded.</summary>
public static class AssemblyRewriter
{
    private static readonly Guid AsyncMethodSteppingInformation = new("54FD2AC5-E925-401A-9C2A-F94F171072F8");
    private static readonly Guid StateMachineHoistedLocalScopes = new("6DA9A61E-F8C7-4874-BE62-68BC5630DF71");
    private static readonly Guid EncLocalSlotMap = new("755F52A8-91C5-45BE-B4B8-209571E552BD");
    private static readonly Guid EncLambdaAndClosureMap = new("A643004C-0240-496F-A783-30D64F4979DE");
    private static readonly Guid EncStateMachineStateMap = new("8B78CD68-2EDE-420B-980B-E15884B8AAA3");

    private static readonly TableIndex[] UnsupportedTables =
    [
        TableIndex.FieldPtr, TableIndex.MethodPtr, TableIndex.ParamPtr, TableIndex.EventPtr, TableIndex.PropertyPtr,
        TableIndex.EncLog, TableIndex.EncMap, TableIndex.AssemblyProcessor, TableIndex.AssemblyOS,
        TableIndex.AssemblyRefProcessor, TableIndex.AssemblyRefOS,
    ];

    public static RewriteResult Rewrite(string inputPath, string outputPath, RewriterOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(inputPath);
        ArgumentException.ThrowIfNullOrEmpty(outputPath);
        options ??= new RewriterOptions();
        inputPath = Path.GetFullPath(inputPath);
        outputPath = Path.GetFullPath(outputPath);

        // Read everything first so the input can be overwritten
        var image = ImmutableCollectionsMarshal.AsImmutableArray(File.ReadAllBytes(inputPath));
        using var peReader = new PEReader(image);
        using var typeResolver = options.TypeResolverSearchDirectories is { } directories
            ? new MetadataTypeResolver([Path.GetDirectoryName(inputPath)!, .. directories])
            : null;

        var result = new RewriteResult();
        var (pe, pdbImage, pdbKind) = RewriteCore(peReader, inputPath, options, typeResolver, result);
        File.WriteAllBytes(outputPath, pe);
        var pdbPath = Path.ChangeExtension(outputPath, ".pdb");
        if (pdbKind == PdbKind.External && pdbImage is not null)
        {
            File.WriteAllBytes(pdbPath, pdbImage);
        }
        else if (File.Exists(pdbPath) && !string.Equals(pdbPath, Path.ChangeExtension(inputPath, ".pdb"), StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(pdbPath); // a stale PDB would not match the new image
        }

        return result;
    }

    private static (byte[] Image, byte[]? Pdb, PdbKind PdbKind) RewriteCore(PEReader peReader, string inputPath, RewriterOptions options, MetadataTypeResolver? typeResolver, RewriteResult result)
    {
        if (!peReader.HasMetadata)
            throw new NotSupportedException($"'{inputPath}' isn't a managed assembly");

        var headers = peReader.PEHeaders;
        var corHeader = headers.CorHeader!;
        var isReadyToRun = corHeader.ManagedNativeHeaderDirectory.Size != 0;
        if (!corHeader.Flags.HasFlag(CorFlags.ILOnly) && !isReadyToRun)
            throw new NotSupportedException($"'{inputPath}' is a mixed-mode (C++/CLI) assembly: only IL-only assemblies can be rewritten");

        if (corHeader.Flags.HasFlag(CorFlags.NativeEntryPoint))
            throw new NotSupportedException($"'{inputPath}' has a native entry point");

        var reader = peReader.GetMetadataReader(MetadataReaderOptions.None);
        if (reader.MetadataKind != MetadataKind.Ecma335)
            throw new NotSupportedException($"'{inputPath}' is a Windows Runtime metadata file");

        foreach (var table in UnsupportedTables)
        {
            if (reader.GetTableRowCount(table) > 0)
                throw new NotSupportedException($"'{inputPath}' uses the {table} table (uncompressed or edit-and-continue metadata)");
        }

        result.WasReadyToRun = isReadyToRun;
        result.WasStrongNameSigned = corHeader.Flags.HasFlag(CorFlags.StrongNameSigned);
        typeResolver?.Register(reader);

        // The PDB is opened first, so the handler can read the sequence points
        var debugEntries = peReader.ReadDebugDirectory();
        MetadataReaderProvider? pdbProvider = null;
        var pdbKind = PdbKind.None;
        try
        {
            if (options.RewritePdb)
            {
                (pdbProvider, pdbKind) = OpenPdb(peReader, inputPath, debugEntries, result);
            }

            var metadata = new MetadataBuilder();
            var context = new RewriteContext(reader, metadata, typeResolver, pdbProvider?.GetMetadataReader());
            var copier = new Copier(peReader, reader, metadata);

            copier.CopyModuleAndReferences();
            options.Handler?.OnModule(context);
            copier.CopyDefinitions(context, options, result);
            copier.CopyRemainingTables();

            BlobBuilder? pdbBlob = null;
            BlobContentId pdbId = default;
            byte[]? pdbChecksum = null;
            var checksumAlgorithm = HashAlgorithmName.SHA256;
            foreach (var entry in debugEntries)
            {
                if (entry.Type == DebugDirectoryEntryType.PdbChecksum)
                {
                    var name = peReader.ReadPdbChecksumDebugDirectoryData(entry).AlgorithmName;
                    checksumAlgorithm = new HashAlgorithmName(name);
                }
            }

            if (pdbProvider is not null)
            {
                var pdbReader = pdbProvider.GetMetadataReader();
                var pdbMetadata = PdbCopier.Copy(pdbReader, result.Bodies, result.Warnings);
                var pdbBuilder = new PortablePdbBuilder(pdbMetadata, metadata.GetRowCounts(), pdbReader.DebugMetadataHeader!.EntryPoint, blobs =>
                {
                    pdbChecksum = Hash(checksumAlgorithm, blobs);
                    return BlobContentId.FromHash(pdbChecksum.Length >= 20 ? pdbChecksum : SHA256.HashData(pdbChecksum));
                });
                pdbBlob = new BlobBuilder();
                pdbId = pdbBuilder.Serialize(pdbBlob);
                result.Pdb = pdbKind;
            }

            // Debug directory, in the original order
            var debugDirectory = new DebugDirectoryBuilder();
            var hasDebugEntries = false;
            foreach (var entry in debugEntries)
            {
                switch (entry.Type)
                {
                    case DebugDirectoryEntryType.CodeView:
                        if (pdbBlob is null)
                        {
                            result.Warnings.Add("CodeView entry dropped: the PDB wasn't rewritten");
                            break;
                        }

                        var codeView = peReader.ReadCodeViewDebugDirectoryData(entry);
                        debugDirectory.AddCodeViewEntry(codeView.Path, pdbId, entry.MajorVersion, age: 1);
                        hasDebugEntries = true;
                        break;
                    case DebugDirectoryEntryType.PdbChecksum:
                        if (pdbBlob is not null && pdbChecksum is not null)
                        {
                            debugDirectory.AddPdbChecksumEntry(checksumAlgorithm.Name!, [.. pdbChecksum]);
                            hasDebugEntries = true;
                        }

                        break;
                    case DebugDirectoryEntryType.Reproducible:
                        debugDirectory.AddReproducibleEntry();
                        hasDebugEntries = true;
                        break;
                    case DebugDirectoryEntryType.EmbeddedPortablePdb:
                        if (pdbBlob is not null && pdbKind == PdbKind.Embedded)
                        {
                            debugDirectory.AddEmbeddedPortablePdbEntry(pdbBlob, entry.MajorVersion);
                            hasDebugEntries = true;
                        }
                        else
                        {
                            result.Warnings.Add("Embedded PDB dropped");
                        }

                        break;
                    default:
                        result.Warnings.Add($"Debug directory entry {entry.Type} dropped");
                        break;
                }
            }

            // PE
            Win32ResourceSectionBuilder? nativeResources = null;
            try
            {
                nativeResources = Win32ResourceSectionBuilder.TryCreate(peReader);
                result.Win32ResourcesCopied = nativeResources is not null;
            }
            catch (BadImageFormatException ex)
            {
                result.Warnings.Add("Win32 resources dropped: " + ex.Message);
            }

            var entryPoint = default(MethodDefinitionHandle);
            if (corHeader.EntryPointTokenOrRelativeVirtualAddress != 0)
            {
                var entryPointHandle = MetadataTokens.EntityHandle(corHeader.EntryPointTokenOrRelativeVirtualAddress);
                if (entryPointHandle.Kind != HandleKind.MethodDefinition)
                    throw new NotSupportedException($"'{inputPath}' has an entry point in another module");

                entryPoint = (MethodDefinitionHandle)entryPointHandle;
            }

            // ReadyToRun images clear ILOnly: the copy has no native code, so it is IL-only again
            var flags = (corHeader.Flags & ~(CorFlags.StrongNameSigned | CorFlags.ILLibrary)) | CorFlags.ILOnly;
            var peBuilder = new ManagedPEBuilder(
                CreatePEHeader(headers, result.WasReadyToRun),
                new MetadataRootBuilder(metadata, reader.MetadataVersion),
                copier.ILStream,
                copier.MappedFieldData,
                copier.ManagedResources,
                nativeResources,
                hasDebugEntries ? debugDirectory : null,
                strongNameSignatureSize: 0,
                entryPoint,
                flags,
                deterministicIdProvider: blobs => BlobContentId.FromHash(Hash(HashAlgorithmName.SHA256, blobs)));

            var peBlob = new BlobBuilder();
            peBuilder.Serialize(peBlob);
            return (peBlob.ToArray(), pdbKind == PdbKind.External ? pdbBlob?.ToArray() : null, pdbKind);
        }
        finally
        {
            pdbProvider?.Dispose();
        }
    }

    private static (MetadataReaderProvider? Provider, PdbKind Kind) OpenPdb(PEReader peReader, string inputPath, ImmutableArray<DebugDirectoryEntry> entries, RewriteResult result)
    {
        foreach (var entry in entries)
        {
            if (entry.Type == DebugDirectoryEntryType.EmbeddedPortablePdb)
                return (peReader.ReadEmbeddedPortablePdbDebugDirectoryData(entry), PdbKind.Embedded);
        }

        foreach (var entry in entries)
        {
            if (entry.Type != DebugDirectoryEntryType.CodeView)
                continue;

            if (!entry.IsPortableCodeView)
            {
                result.Warnings.Add("Windows (non-portable) PDB: not rewritten");
                return (null, PdbKind.None);
            }

            // Next to the assembly first, then the path in the CodeView entry
            var codeView = peReader.ReadCodeViewDebugDirectoryData(entry);
            var candidates = new[] { Path.ChangeExtension(inputPath, ".pdb"), Path.Combine(Path.GetDirectoryName(inputPath)!, Path.GetFileName(codeView.Path.Replace('\\', Path.DirectorySeparatorChar))) };
            foreach (var candidate in candidates)
            {
                if (!File.Exists(candidate))
                    continue;

                var bytes = ImmutableCollectionsMarshal.AsImmutableArray(File.ReadAllBytes(candidate));
                var provider = MetadataReaderProvider.FromPortablePdbImage(bytes);
                var id = new BlobContentId(provider.GetMetadataReader().DebugMetadataHeader!.Id);
                if (id.Guid == codeView.Guid)
                    return (provider, PdbKind.External);

                provider.Dispose();
                result.Warnings.Add($"'{candidate}' doesn't match the assembly: not rewritten");
            }

            result.Warnings.Add("No PDB found next to the assembly");
        }

        return (null, PdbKind.None);
    }

    private static PEHeaderBuilder CreatePEHeader(PEHeaders headers, bool readyToRun)
    {
        var pe = headers.PEHeader!;
        var coff = headers.CoffHeader;
        if (readyToRun)
        {
            // ReadyToRun images target one platform (machine with an OS mask). The IL-only copy is AnyCPU.
            return new PEHeaderBuilder(
                machine: Machine.I386,
                imageCharacteristics: coff.Characteristics & ~Characteristics.LargeAddressAware,
                subsystem: pe.Subsystem,
                dllCharacteristics: pe.DllCharacteristics,
                majorSubsystemVersion: pe.MajorSubsystemVersion,
                minorSubsystemVersion: pe.MinorSubsystemVersion);
        }

        return new PEHeaderBuilder(
            machine: coff.Machine,
            sectionAlignment: pe.SectionAlignment,
            fileAlignment: pe.FileAlignment,
            imageBase: pe.ImageBase,
            majorLinkerVersion: pe.MajorLinkerVersion,
            minorLinkerVersion: pe.MinorLinkerVersion,
            majorOperatingSystemVersion: pe.MajorOperatingSystemVersion,
            minorOperatingSystemVersion: pe.MinorOperatingSystemVersion,
            majorImageVersion: pe.MajorImageVersion,
            minorImageVersion: pe.MinorImageVersion,
            majorSubsystemVersion: pe.MajorSubsystemVersion,
            minorSubsystemVersion: pe.MinorSubsystemVersion,
            subsystem: pe.Subsystem,
            dllCharacteristics: pe.DllCharacteristics,
            imageCharacteristics: coff.Characteristics,
            sizeOfStackReserve: pe.SizeOfStackReserve,
            sizeOfStackCommit: pe.SizeOfStackCommit,
            sizeOfHeapReserve: pe.SizeOfHeapReserve,
            sizeOfHeapCommit: pe.SizeOfHeapCommit);
    }

    private static byte[] Hash(HashAlgorithmName algorithm, IEnumerable<Blob> blobs)
    {
        using var hash = IncrementalHash.CreateHash(algorithm);
        foreach (var blob in blobs)
        {
            var segment = blob.GetBytes();
            hash.AppendData(segment.Array!, segment.Offset, segment.Count);
        }

        return hash.GetHashAndReset();
    }

    /// <summary>Copies the metadata tables, heaps, method bodies, field data and resources.</summary>
    private sealed class Copier(PEReader peReader, MetadataReader reader, MetadataBuilder metadata)
    {
        public BlobBuilder ILStream { get; } = new();
        public BlobBuilder MappedFieldData { get; } = new();
        public BlobBuilder ManagedResources { get; } = new();

        private StringHandle S(StringHandle handle) => handle.IsNil ? default : metadata.GetOrAddString(reader.GetString(handle));

        private BlobHandle B(BlobHandle handle) => handle.IsNil ? default : metadata.GetOrAddBlob(reader.GetBlobBytes(handle));

        private GuidHandle G(GuidHandle handle) => handle.IsNil ? default : metadata.GetOrAddGuid(reader.GetGuid(handle));

        private int Rows(TableIndex table) => reader.GetTableRowCount(table);

        /// <summary>Module, assembly and all the reference tables: everything a handler may want to look up or extend before bodies are encoded.</summary>
        public void CopyModuleAndReferences()
        {
            var module = reader.GetModuleDefinition();
            metadata.AddModule(module.Generation, S(module.Name), G(module.Mvid), G(module.GenerationId), G(module.BaseGenerationId));

            if (reader.IsAssembly)
            {
                var assembly = reader.GetAssemblyDefinition();
                metadata.AddAssembly(S(assembly.Name), assembly.Version, S(assembly.Culture), B(assembly.PublicKey), assembly.Flags, assembly.HashAlgorithm);
            }

            for (var row = 1; row <= Rows(TableIndex.AssemblyRef); row++)
            {
                var reference = reader.GetAssemblyReference(MetadataTokens.AssemblyReferenceHandle(row));
                metadata.AddAssemblyReference(S(reference.Name), reference.Version, S(reference.Culture), B(reference.PublicKeyOrToken), reference.Flags, B(reference.HashValue));
            }

            for (var row = 1; row <= Rows(TableIndex.ModuleRef); row++)
            {
                metadata.AddModuleReference(S(reader.GetModuleReference(MetadataTokens.ModuleReferenceHandle(row)).Name));
            }

            for (var row = 1; row <= Rows(TableIndex.TypeRef); row++)
            {
                var reference = reader.GetTypeReference(MetadataTokens.TypeReferenceHandle(row));
                metadata.AddTypeReference(reference.ResolutionScope, S(reference.Namespace), S(reference.Name));
            }

            for (var row = 1; row <= Rows(TableIndex.TypeSpec); row++)
            {
                metadata.AddTypeSpecification(B(reader.GetTypeSpecification(MetadataTokens.TypeSpecificationHandle(row)).Signature));
            }

            for (var row = 1; row <= Rows(TableIndex.MemberRef); row++)
            {
                var reference = reader.GetMemberReference(MetadataTokens.MemberReferenceHandle(row));
                metadata.AddMemberReference(reference.Parent, S(reference.Name), B(reference.Signature));
            }

            for (var row = 1; row <= Rows(TableIndex.MethodSpec); row++)
            {
                var specification = reader.GetMethodSpecification(MetadataTokens.MethodSpecificationHandle(row));
                metadata.AddMethodSpecification(specification.Method, B(specification.Signature));
            }

            for (var row = 1; row <= Rows(TableIndex.StandAloneSig); row++)
            {
                metadata.AddStandaloneSignature(B(reader.GetStandaloneSignature(MetadataTokens.StandaloneSignatureHandle(row)).Signature));
            }
        }

        /// <summary>TypeDef, Field, MethodDef (with bodies) and Param.</summary>
        public void CopyDefinitions(RewriteContext context, RewriterOptions options, RewriteResult result)
        {
            // Fields
            var fieldRvas = new List<(FieldDefinitionHandle Field, int Rva)>();
            for (var row = 1; row <= Rows(TableIndex.Field); row++)
            {
                var handle = MetadataTokens.FieldDefinitionHandle(row);
                var field = reader.GetFieldDefinition(handle);
                metadata.AddFieldDefinition(field.Attributes, S(field.Name), B(field.Signature));
                var rva = field.GetRelativeVirtualAddress();
                if (rva != 0)
                {
                    fieldRvas.Add((handle, rva));
                }
            }

            CopyFieldData(fieldRvas);

            for (var row = 1; row <= Rows(TableIndex.Param); row++)
            {
                var parameter = reader.GetParameter(MetadataTokens.ParameterHandle(row));
                metadata.AddParameter(parameter.Attributes, S(parameter.Name), parameter.SequenceNumber);
            }

            // Types: the field and method lists are the first row of the range (or the start of the next range when empty)
            var typeCount = Rows(TableIndex.TypeDef);
            var fieldLists = new int[typeCount + 1];
            var methodLists = new int[typeCount + 1];
            var nextField = Rows(TableIndex.Field) + 1;
            var nextMethod = Rows(TableIndex.MethodDef) + 1;
            for (var row = typeCount; row >= 1; row--)
            {
                var type = reader.GetTypeDefinition(MetadataTokens.TypeDefinitionHandle(row));
                var fields = type.GetFields();
                if (fields.Count > 0)
                {
                    nextField = MetadataTokens.GetRowNumber(fields.First());
                }

                var methods = type.GetMethods();
                if (methods.Count > 0)
                {
                    nextMethod = MetadataTokens.GetRowNumber(methods.First());
                }

                fieldLists[row] = nextField;
                methodLists[row] = nextMethod;
            }

            for (var row = 1; row <= typeCount; row++)
            {
                var type = reader.GetTypeDefinition(MetadataTokens.TypeDefinitionHandle(row));
                metadata.AddTypeDefinition(type.Attributes, S(type.Namespace), S(type.Name), type.BaseType, MetadataTokens.FieldDefinitionHandle(fieldLists[row]), MetadataTokens.MethodDefinitionHandle(methodLists[row]));
            }

            // Methods
            var methodCount = Rows(TableIndex.MethodDef);
            var paramLists = new int[methodCount + 1];
            var nextParam = Rows(TableIndex.Param) + 1;
            for (var row = methodCount; row >= 1; row--)
            {
                var parameters = reader.GetMethodDefinition(MetadataTokens.MethodDefinitionHandle(row)).GetParameters();
                if (parameters.Count > 0)
                {
                    nextParam = MetadataTokens.GetRowNumber(parameters.First());
                }

                paramLists[row] = nextParam;
            }

            var bodyStream = new MethodBodyStreamEncoder(ILStream);
            for (var row = 1; row <= methodCount; row++)
            {
                var handle = MetadataTokens.MethodDefinitionHandle(row);
                var method = reader.GetMethodDefinition(handle);
                var bodyOffset = -1;
                if (method.RelativeVirtualAddress != 0)
                {
                    if ((method.ImplAttributes & MethodImplAttributes.CodeTypeMask) != MethodImplAttributes.IL)
                        throw new NotSupportedException($"Method 0x{MetadataTokens.GetToken(handle):X8} has a native body");

                    var block = peReader.GetMethodBody(method.RelativeVirtualAddress);
                    var body = ILMethodBody.Decode(reader, handle, block);
                    options.Handler?.OnMethodBody(context, body);
                    var returnsValue = CallSignature.Decode(reader.GetBlobReader(method.Signature)).ReturnsValue;
                    var encoded = ILMethodBodyEncoder.Encode(body, bodyStream, metadata, context.GetCallSignature, returnsValue, options.MaxStackMode);
                    bodyOffset = encoded.BodyOffset;
                    result.Bodies[handle] = encoded;
                    result.MethodBodyCount++;
                    if (encoded.MaxStack != block.MaxStack)
                    {
                        result.MaxStackDifferences++;
                        if (encoded.MaxStack > block.MaxStack)
                        {
                            result.MaxStackHigherThanOriginal++;
                        }
                    }
                }

                metadata.AddMethodDefinition(method.Attributes, method.ImplAttributes, S(method.Name), B(method.Signature), bodyOffset, MetadataTokens.ParameterHandle(paramLists[row]));
            }
        }

        public void CopyRemainingTables()
        {
            var typeCount = Rows(TableIndex.TypeDef);

            // InterfaceImpl: the class is only known from the type side
            var interfaceImpls = new List<(int Row, TypeDefinitionHandle Class, EntityHandle Interface)>();
            for (var row = 1; row <= typeCount; row++)
            {
                var typeHandle = MetadataTokens.TypeDefinitionHandle(row);
                foreach (var implementation in reader.GetTypeDefinition(typeHandle).GetInterfaceImplementations())
                {
                    interfaceImpls.Add((MetadataTokens.GetRowNumber(implementation), typeHandle, reader.GetInterfaceImplementation(implementation).Interface));
                }
            }

            EnsureCount(TableIndex.InterfaceImpl, interfaceImpls.Count);
            foreach (var (_, type, @interface) in interfaceImpls.OrderBy(item => item.Row))
            {
                metadata.AddInterfaceImplementation(type, @interface);
            }

            for (var row = 1; row <= Rows(TableIndex.Constant); row++)
            {
                var constant = reader.GetConstant(MetadataTokens.ConstantHandle(row));
                metadata.AddConstant(constant.Parent, ReadConstant(constant));
            }

            for (var row = 1; row <= Rows(TableIndex.CustomAttribute); row++)
            {
                var attribute = reader.GetCustomAttribute(MetadataTokens.CustomAttributeHandle(row));
                metadata.AddCustomAttribute(attribute.Parent, attribute.Constructor, B(attribute.Value));
            }

            // FieldMarshal: sorted by HasFieldMarshal coded index (Field = 0, Param = 1)
            var marshals = new List<(int Key, EntityHandle Parent, BlobHandle Descriptor)>();
            for (var row = 1; row <= Rows(TableIndex.Field); row++)
            {
                var descriptor = reader.GetFieldDefinition(MetadataTokens.FieldDefinitionHandle(row)).GetMarshallingDescriptor();
                if (!descriptor.IsNil)
                {
                    marshals.Add((row << 1, MetadataTokens.FieldDefinitionHandle(row), descriptor));
                }
            }

            for (var row = 1; row <= Rows(TableIndex.Param); row++)
            {
                var descriptor = reader.GetParameter(MetadataTokens.ParameterHandle(row)).GetMarshallingDescriptor();
                if (!descriptor.IsNil)
                {
                    marshals.Add(((row << 1) | 1, MetadataTokens.ParameterHandle(row), descriptor));
                }
            }

            EnsureCount(TableIndex.FieldMarshal, marshals.Count);
            foreach (var (_, parent, descriptor) in marshals.OrderBy(item => item.Key))
            {
                metadata.AddMarshallingDescriptor(parent, B(descriptor));
            }

            for (var row = 1; row <= Rows(TableIndex.DeclSecurity); row++)
            {
                var attribute = reader.GetDeclarativeSecurityAttribute(MetadataTokens.DeclarativeSecurityAttributeHandle(row));
                metadata.AddDeclarativeSecurityAttribute(attribute.Parent, attribute.Action, B(attribute.PermissionSet));
            }

            CopyClassLayout();

            var fieldLayouts = 0;
            for (var row = 1; row <= Rows(TableIndex.Field); row++)
            {
                var offset = reader.GetFieldDefinition(MetadataTokens.FieldDefinitionHandle(row)).GetOffset();
                if (offset != -1)
                {
                    metadata.AddFieldLayout(MetadataTokens.FieldDefinitionHandle(row), offset);
                    fieldLayouts++;
                }
            }

            EnsureCount(TableIndex.FieldLayout, fieldLayouts);

            // Events and properties keep their rows; the maps are rebuilt in TypeDef order
            for (var row = 1; row <= Rows(TableIndex.Event); row++)
            {
                var definition = reader.GetEventDefinition(MetadataTokens.EventDefinitionHandle(row));
                metadata.AddEvent(definition.Attributes, S(definition.Name), definition.Type);
            }

            for (var row = 1; row <= Rows(TableIndex.Property); row++)
            {
                var definition = reader.GetPropertyDefinition(MetadataTokens.PropertyDefinitionHandle(row));
                metadata.AddProperty(definition.Attributes, S(definition.Name), B(definition.Signature));
            }

            var eventMaps = 0;
            var propertyMaps = 0;
            var lastEvent = 0;
            var lastProperty = 0;
            for (var row = 1; row <= typeCount; row++)
            {
                var type = reader.GetTypeDefinition(MetadataTokens.TypeDefinitionHandle(row));
                var events = type.GetEvents();
                if (events.Count > 0)
                {
                    var first = MetadataTokens.GetRowNumber(events.First());
                    if (first <= lastEvent)
                        throw new NotSupportedException("The EventMap table isn't in TypeDef order");

                    lastEvent = first;
                    metadata.AddEventMap(MetadataTokens.TypeDefinitionHandle(row), (EventDefinitionHandle)events.First());
                    eventMaps++;
                }

                var properties = type.GetProperties();
                if (properties.Count > 0)
                {
                    var first = MetadataTokens.GetRowNumber(properties.First());
                    if (first <= lastProperty)
                        throw new NotSupportedException("The PropertyMap table isn't in TypeDef order");

                    lastProperty = first;
                    metadata.AddPropertyMap(MetadataTokens.TypeDefinitionHandle(row), (PropertyDefinitionHandle)properties.First());
                    propertyMaps++;
                }
            }

            EnsureCount(TableIndex.EventMap, eventMaps);
            EnsureCount(TableIndex.PropertyMap, propertyMaps);

            // MethodSemantics: sorted by HasSemantics coded index (Event = 0, Property = 1)
            var semantics = new List<(int Key, EntityHandle Association, MethodSemanticsAttributes Semantics, MethodDefinitionHandle Method)>();
            for (var row = 1; row <= Rows(TableIndex.Property); row++)
            {
                var handle = MetadataTokens.PropertyDefinitionHandle(row);
                var accessors = reader.GetPropertyDefinition(handle).GetAccessors();
                Add((row << 1) | 1, handle, MethodSemanticsAttributes.Getter, accessors.Getter);
                Add((row << 1) | 1, handle, MethodSemanticsAttributes.Setter, accessors.Setter);
                foreach (var other in accessors.Others)
                {
                    Add((row << 1) | 1, handle, MethodSemanticsAttributes.Other, other);
                }
            }

            for (var row = 1; row <= Rows(TableIndex.Event); row++)
            {
                var handle = MetadataTokens.EventDefinitionHandle(row);
                var accessors = reader.GetEventDefinition(handle).GetAccessors();
                Add(row << 1, handle, MethodSemanticsAttributes.Adder, accessors.Adder);
                Add(row << 1, handle, MethodSemanticsAttributes.Remover, accessors.Remover);
                Add(row << 1, handle, MethodSemanticsAttributes.Raiser, accessors.Raiser);
                foreach (var other in accessors.Others)
                {
                    Add(row << 1, handle, MethodSemanticsAttributes.Other, other);
                }
            }

            EnsureCount(TableIndex.MethodSemantics, semantics.Count);
            foreach (var (_, association, kind, method) in semantics.OrderBy(item => item.Key))
            {
                metadata.AddMethodSemantics(association, kind, method);
            }

            for (var row = 1; row <= Rows(TableIndex.MethodImpl); row++)
            {
                var implementation = reader.GetMethodImplementation(MetadataTokens.MethodImplementationHandle(row));
                metadata.AddMethodImplementation(implementation.Type, implementation.MethodBody, implementation.MethodDeclaration);
            }

            var imports = 0;
            for (var row = 1; row <= Rows(TableIndex.MethodDef); row++)
            {
                var handle = MetadataTokens.MethodDefinitionHandle(row);
                var import = reader.GetMethodDefinition(handle).GetImport();
                if (!import.Module.IsNil)
                {
                    metadata.AddMethodImport(handle, import.Attributes, S(import.Name), import.Module);
                    imports++;
                }
            }

            EnsureCount(TableIndex.ImplMap, imports);

            var nested = 0;
            for (var row = 1; row <= typeCount; row++)
            {
                var declaring = reader.GetTypeDefinition(MetadataTokens.TypeDefinitionHandle(row)).GetDeclaringType();
                if (!declaring.IsNil)
                {
                    metadata.AddNestedType(MetadataTokens.TypeDefinitionHandle(row), declaring);
                    nested++;
                }
            }

            EnsureCount(TableIndex.NestedClass, nested);

            for (var row = 1; row <= Rows(TableIndex.GenericParam); row++)
            {
                var parameter = reader.GetGenericParameter(MetadataTokens.GenericParameterHandle(row));
                metadata.AddGenericParameter(parameter.Parent, parameter.Attributes, S(parameter.Name), parameter.Index);
            }

            for (var row = 1; row <= Rows(TableIndex.GenericParamConstraint); row++)
            {
                var constraint = reader.GetGenericParameterConstraint(MetadataTokens.GenericParameterConstraintHandle(row));
                metadata.AddGenericParameterConstraint(constraint.Parameter, constraint.Type);
            }

            for (var row = 1; row <= Rows(TableIndex.File); row++)
            {
                var file = reader.GetAssemblyFile(MetadataTokens.AssemblyFileHandle(row));
                metadata.AddAssemblyFile(S(file.Name), B(file.HashValue), file.ContainsMetadata);
            }

            for (var row = 1; row <= Rows(TableIndex.ExportedType); row++)
            {
                var exported = reader.GetExportedType(MetadataTokens.ExportedTypeHandle(row));
                metadata.AddExportedType(exported.Attributes, S(exported.Namespace), S(exported.Name), exported.Implementation, exported.GetTypeDefinitionId());
            }

            CopyManifestResources();

            void Add(int key, EntityHandle association, MethodSemanticsAttributes kind, MethodDefinitionHandle method)
            {
                if (!method.IsNil)
                {
                    semantics.Add((key, association, kind, method));
                }
            }
        }

        private void EnsureCount(TableIndex table, int copied)
        {
            if (Rows(table) != copied)
                throw new NotSupportedException($"The {table} table has {Rows(table)} rows but {copied} were found through the type system");
        }

        /// <summary>ClassLayout is read from the raw table: a row with packing 0 and size 0 is not visible through <see cref="TypeDefinition.GetLayout"/>.</summary>
        private unsafe void CopyClassLayout()
        {
            var count = Rows(TableIndex.ClassLayout);
            if (count == 0)
                return;

            var rowSize = reader.GetTableRowSize(TableIndex.ClassLayout);
            var start = reader.MetadataPointer + reader.GetTableMetadataOffset(TableIndex.ClassLayout);
            for (var row = 0; row < count; row++)
            {
                var span = new ReadOnlySpan<byte>(start + (row * rowSize), rowSize);
                var packingSize = BinaryPrimitives.ReadUInt16LittleEndian(span);
                var classSize = BinaryPrimitives.ReadUInt32LittleEndian(span[2..]);
                var parent = rowSize - 6 == 2 ? BinaryPrimitives.ReadUInt16LittleEndian(span[6..]) : (int)BinaryPrimitives.ReadUInt32LittleEndian(span[6..]);
                metadata.AddTypeLayout(MetadataTokens.TypeDefinitionHandle(parent), packingSize, classSize);
            }
        }

        private object? ReadConstant(Constant constant)
        {
            var blob = reader.GetBlobReader(constant.Value);
            return constant.TypeCode switch
            {
                ConstantTypeCode.NullReference => null,
                ConstantTypeCode.String when blob.Length == 0 => string.Empty,
                _ => blob.ReadConstant(constant.TypeCode),
            };
        }

        /// <summary>Copies the data of the fields with an RVA. Offsets are aligned on 8 bytes, as the compilers do.</summary>
        private void CopyFieldData(List<(FieldDefinitionHandle Field, int Rva)> fields)
        {
            if (fields.Count == 0)
                return;

            var sortedRvas = fields.Select(f => f.Rva).Distinct().Order().ToArray();
            var newOffsets = new Dictionary<int, int>();
            foreach (var (field, rva) in fields)
            {
                if (!newOffsets.TryGetValue(rva, out var offset))
                {
                    var section = peReader.GetSectionData(rva);
                    var size = GetFieldDataSize(reader.GetFieldDefinition(field));
                    if (size is null || size > section.Length)
                    {
                        // Unknown size: up to the next field data or the end of the section
                        var index = Array.BinarySearch(sortedRvas, rva);
                        size = index + 1 < sortedRvas.Length ? Math.Min(section.Length, sortedRvas[index + 1] - rva) : section.Length;
                    }

                    MappedFieldData.Align(8);
                    offset = MappedFieldData.Count;
                    MappedFieldData.WriteBytes(section.GetContent(0, size.Value));
                    newOffsets.Add(rva, offset);
                }

                metadata.AddFieldRelativeVirtualAddress(field, offset);
            }
        }

        private int? GetFieldDataSize(FieldDefinition field)
        {
            var signature = reader.GetBlobReader(field.Signature);
            if (signature.ReadSignatureHeader().Kind != SignatureKind.Field)
                return null;

            SignatureTypeCode typeCode;
            do
            {
                typeCode = signature.ReadSignatureTypeCode();
                if (typeCode is SignatureTypeCode.RequiredModifier or SignatureTypeCode.OptionalModifier)
                {
                    signature.ReadTypeHandle();
                }
            }
            while (typeCode is SignatureTypeCode.RequiredModifier or SignatureTypeCode.OptionalModifier);

            switch (typeCode)
            {
                case SignatureTypeCode.Boolean or SignatureTypeCode.SByte or SignatureTypeCode.Byte:
                    return 1;
                case SignatureTypeCode.Char or SignatureTypeCode.Int16 or SignatureTypeCode.UInt16:
                    return 2;
                case SignatureTypeCode.Int32 or SignatureTypeCode.UInt32 or SignatureTypeCode.Single:
                    return 4;
                case SignatureTypeCode.Int64 or SignatureTypeCode.UInt64 or SignatureTypeCode.Double:
                    return 8;
                case SignatureTypeCode.TypeHandle:
                    var type = signature.ReadTypeHandle();
                    if (type.Kind == HandleKind.TypeDefinition)
                    {
                        var layout = reader.GetTypeDefinition((TypeDefinitionHandle)type).GetLayout();
                        if (layout.Size > 0)
                            return layout.Size;
                    }

                    return null;
                default:
                    return null;
            }
        }

        private void CopyManifestResources()
        {
            var directory = peReader.PEHeaders.CorHeader!.ResourcesDirectory;
            for (var row = 1; row <= Rows(TableIndex.ManifestResource); row++)
            {
                var resource = reader.GetManifestResource(MetadataTokens.ManifestResourceHandle(row));
                var offset = resource.Offset;
                if (resource.Implementation.IsNil)
                {
                    var data = peReader.GetSectionData(directory.RelativeVirtualAddress + (int)resource.Offset);
                    var length = data.GetReader().ReadInt32();
                    ManagedResources.Align(8);
                    offset = ManagedResources.Count;
                    ManagedResources.WriteInt32(length);
                    ManagedResources.WriteBytes(data.GetContent(4, length));
                }

                metadata.AddManifestResource(resource.Attributes, S(resource.Name), resource.Implementation, checked((uint)offset));
            }
        }
    }

    /// <summary>Rebuilds the portable PDB tables, remapping IL offsets through the encoded bodies.</summary>
    private static class PdbCopier
    {
        public static MetadataBuilder Copy(MetadataReader pdb, Dictionary<MethodDefinitionHandle, EncodedMethodBody> bodies, List<string> warnings)
        {
            var builder = new MetadataBuilder();

            foreach (var handle in pdb.Documents)
            {
                var document = pdb.GetDocument(handle);
                builder.AddDocument(builder.GetOrAddDocumentName(pdb.GetString(document.Name)), G(document.HashAlgorithm), B(document.Hash), G(document.Language));
            }

            for (var row = 1; row <= pdb.GetTableRowCount(TableIndex.MethodDebugInformation); row++)
            {
                var information = pdb.GetMethodDebugInformation(MetadataTokens.MethodDebugInformationHandle(row));
                if (information.SequencePointsBlob.IsNil)
                {
                    builder.AddMethodDebugInformation(information.Document, default);
                    continue;
                }

                bodies.TryGetValue(MetadataTokens.MethodDefinitionHandle(row), out var body);
                builder.AddMethodDebugInformation(information.Document, builder.GetOrAddBlob(EncodeSequencePoints(information, body, row, warnings)));
            }

            // Local scopes: the variable and constant lists are the first row of the range (or the next range when empty)
            var scopeCount = pdb.GetTableRowCount(TableIndex.LocalScope);
            var variableLists = new int[scopeCount + 1];
            var constantLists = new int[scopeCount + 1];
            var nextVariable = pdb.GetTableRowCount(TableIndex.LocalVariable) + 1;
            var nextConstant = pdb.GetTableRowCount(TableIndex.LocalConstant) + 1;
            for (var row = scopeCount; row >= 1; row--)
            {
                var scope = pdb.GetLocalScope(MetadataTokens.LocalScopeHandle(row));
                var variables = scope.GetLocalVariables();
                if (variables.Count > 0)
                {
                    nextVariable = MetadataTokens.GetRowNumber(variables.First());
                }

                var constants = scope.GetLocalConstants();
                if (constants.Count > 0)
                {
                    nextConstant = MetadataTokens.GetRowNumber(constants.First());
                }

                variableLists[row] = nextVariable;
                constantLists[row] = nextConstant;
            }

            for (var row = 1; row <= scopeCount; row++)
            {
                var scope = pdb.GetLocalScope(MetadataTokens.LocalScopeHandle(row));
                var start = scope.StartOffset;
                var end = scope.EndOffset;
                if (bodies.TryGetValue(scope.Method, out var body))
                {
                    start = body.MapOffset(start);
                    end = body.MapOffset(end);
                }

                builder.AddLocalScope(scope.Method, scope.ImportScope, MetadataTokens.LocalVariableHandle(variableLists[row]), MetadataTokens.LocalConstantHandle(constantLists[row]), start, end - start);
            }

            for (var row = 1; row <= pdb.GetTableRowCount(TableIndex.LocalVariable); row++)
            {
                var variable = pdb.GetLocalVariable(MetadataTokens.LocalVariableHandle(row));
                builder.AddLocalVariable(variable.Attributes, variable.Index, S(variable.Name));
            }

            for (var row = 1; row <= pdb.GetTableRowCount(TableIndex.LocalConstant); row++)
            {
                var constant = pdb.GetLocalConstant(MetadataTokens.LocalConstantHandle(row));
                builder.AddLocalConstant(S(constant.Name), B(constant.Signature));
            }

            for (var row = 1; row <= pdb.GetTableRowCount(TableIndex.ImportScope); row++)
            {
                var scope = pdb.GetImportScope(MetadataTokens.ImportScopeHandle(row));
                builder.AddImportScope(scope.Parent, scope.ImportsBlob.IsNil ? default : builder.GetOrAddBlob(EncodeImports(scope)));
            }

            var stateMachines = 0;
            for (var row = 1; row <= pdb.GetTableRowCount(TableIndex.MethodDebugInformation); row++)
            {
                var kickoff = pdb.GetMethodDebugInformation(MetadataTokens.MethodDebugInformationHandle(row)).GetStateMachineKickoffMethod();
                if (!kickoff.IsNil)
                {
                    builder.AddStateMachineMethod(MetadataTokens.MethodDefinitionHandle(row), kickoff);
                    stateMachines++;
                }
            }

            if (stateMachines != pdb.GetTableRowCount(TableIndex.StateMachineMethod))
                throw new NotSupportedException("The StateMachineMethod table has rows that aren't visible through MethodDebugInformation");

            var dropped = 0;
            for (var row = 1; row <= pdb.GetTableRowCount(TableIndex.CustomDebugInformation); row++)
            {
                var information = pdb.GetCustomDebugInformation(MetadataTokens.CustomDebugInformationHandle(row));
                var kind = pdb.GetGuid(information.Kind);
                if (kind == EncLocalSlotMap || kind == EncLambdaAndClosureMap || kind == EncStateMachineStateMap)
                {
                    dropped++;
                    continue;
                }

                var value = pdb.GetBlobBytes(information.Value);
                if (information.Parent.Kind == HandleKind.MethodDefinition && bodies.TryGetValue((MethodDefinitionHandle)information.Parent, out var body))
                {
                    if (kind == AsyncMethodSteppingInformation)
                    {
                        value = RemapAsyncStepping(value, body, bodies);
                    }
                    else if (kind == StateMachineHoistedLocalScopes)
                    {
                        value = RemapHoistedLocalScopes(value, body);
                    }
                }

                builder.AddCustomDebugInformation(information.Parent, builder.GetOrAddGuid(kind), builder.GetOrAddBlob(value));
            }

            if (dropped > 0)
            {
                warnings.Add($"{dropped} edit-and-continue custom debug information entries dropped");
            }

            return builder;

            StringHandle S(StringHandle handle) => handle.IsNil ? default : builder.GetOrAddString(pdb.GetString(handle));
            BlobHandle B(BlobHandle handle) => handle.IsNil ? default : builder.GetOrAddBlob(pdb.GetBlobBytes(handle));
            GuidHandle G(GuidHandle handle) => handle.IsNil ? default : builder.GetOrAddGuid(pdb.GetGuid(handle));

            BlobBuilder EncodeImports(ImportScope scope)
            {
                var blob = new BlobBuilder();
                foreach (var import in scope.GetImports())
                {
                    blob.WriteCompressedInteger((int)import.Kind);
                    switch (import.Kind)
                    {
                        case ImportDefinitionKind.ImportNamespace:
                            WriteBlob(import.TargetNamespace);
                            break;
                        case ImportDefinitionKind.ImportAssemblyNamespace:
                            blob.WriteCompressedInteger(MetadataTokens.GetRowNumber(import.TargetAssembly));
                            WriteBlob(import.TargetNamespace);
                            break;
                        case ImportDefinitionKind.ImportType:
                            blob.WriteCompressedInteger(CodedIndex.TypeDefOrRefOrSpec(import.TargetType));
                            break;
                        case ImportDefinitionKind.ImportXmlNamespace:
                            WriteBlob(import.Alias);
                            WriteBlob(import.TargetNamespace);
                            break;
                        case ImportDefinitionKind.ImportAssemblyReferenceAlias:
                            WriteBlob(import.Alias);
                            break;
                        case ImportDefinitionKind.AliasAssemblyReference:
                            WriteBlob(import.Alias);
                            blob.WriteCompressedInteger(MetadataTokens.GetRowNumber(import.TargetAssembly));
                            break;
                        case ImportDefinitionKind.AliasNamespace:
                            WriteBlob(import.Alias);
                            WriteBlob(import.TargetNamespace);
                            break;
                        case ImportDefinitionKind.AliasAssemblyNamespace:
                            WriteBlob(import.Alias);
                            blob.WriteCompressedInteger(MetadataTokens.GetRowNumber(import.TargetAssembly));
                            WriteBlob(import.TargetNamespace);
                            break;
                        case ImportDefinitionKind.AliasType:
                            WriteBlob(import.Alias);
                            blob.WriteCompressedInteger(CodedIndex.TypeDefOrRefOrSpec(import.TargetType));
                            break;
                        default:
                            throw new NotSupportedException($"Import kind {import.Kind}");
                    }
                }

                return blob;

                void WriteBlob(BlobHandle handle) => blob.WriteCompressedInteger(MetadataTokens.GetHeapOffset(B(handle)));
            }
        }

        private static BlobBuilder EncodeSequencePoints(MethodDebugInformation information, EncodedMethodBody? body, int methodRow, List<string> warnings)
        {
            var blob = new BlobBuilder();
            var localSignature = body?.LocalSignature ?? information.LocalSignature;
            blob.WriteCompressedInteger(localSignature.IsNil ? 0 : MetadataTokens.GetRowNumber(localSignature));

            var points = information.GetSequencePoints().ToList();
            if (points.Count == 0)
                return blob;

            var currentDocument = points[0].Document;
            if (information.Document.IsNil)
            {
                blob.WriteCompressedInteger(MetadataTokens.GetRowNumber(currentDocument));
            }

            var previousOffset = -1;
            var previousStartLine = -1;
            var previousStartColumn = -1;
            foreach (var point in points)
            {
                var offset = body?.MapOffset(point.Offset) ?? point.Offset;
                if (offset <= previousOffset)
                {
                    warnings.Add($"Method 0x{0x06000000 | methodRow:X8}: sequence point at IL_{point.Offset:X4} dropped (offsets aren't increasing)");
                    continue;
                }

                if (point.Document != currentDocument)
                {
                    blob.WriteCompressedInteger(0);
                    blob.WriteCompressedInteger(MetadataTokens.GetRowNumber(point.Document));
                    currentDocument = point.Document;
                }

                blob.WriteCompressedInteger(previousOffset < 0 ? offset : offset - previousOffset);
                previousOffset = offset;
                if (point.IsHidden)
                {
                    blob.WriteCompressedInteger(0);
                    blob.WriteCompressedInteger(0);
                    continue;
                }

                var deltaLines = point.EndLine - point.StartLine;
                var deltaColumns = point.EndColumn - point.StartColumn;
                blob.WriteCompressedInteger(deltaLines);
                if (deltaLines == 0)
                {
                    blob.WriteCompressedInteger(deltaColumns);
                }
                else
                {
                    blob.WriteCompressedSignedInteger(deltaColumns);
                }

                if (previousStartLine < 0)
                {
                    blob.WriteCompressedInteger(point.StartLine);
                    blob.WriteCompressedInteger(point.StartColumn);
                }
                else
                {
                    blob.WriteCompressedSignedInteger(point.StartLine - previousStartLine);
                    blob.WriteCompressedSignedInteger(point.StartColumn - previousStartColumn);
                }

                previousStartLine = point.StartLine;
                previousStartColumn = point.StartColumn;
            }

            return blob;
        }

        /// <summary>catch handler offset + 1 (uint32), then (yield offset uint32, resume offset uint32, resume method compressed row) entries.</summary>
        private static byte[] RemapAsyncStepping(byte[] value, EncodedMethodBody body, Dictionary<MethodDefinitionHandle, EncodedMethodBody> bodies)
        {
            var result = (byte[])value.Clone();
            var catchHandler = BinaryPrimitives.ReadUInt32LittleEndian(result);
            if (catchHandler != 0)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(result, (uint)body.MapOffset((int)catchHandler - 1) + 1);
            }

            var position = 4;
            while (position < result.Length)
            {
                var yieldOffset = BinaryPrimitives.ReadInt32LittleEndian(result.AsSpan(position));
                var resumeOffset = BinaryPrimitives.ReadInt32LittleEndian(result.AsSpan(position + 4));
                var methodRow = ReadCompressedInteger(result, position + 8, out var methodSize);
                var resumeBody = bodies.GetValueOrDefault(MetadataTokens.MethodDefinitionHandle(methodRow), body);
                BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(position), body.MapOffset(yieldOffset));
                BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(position + 4), resumeBody.MapOffset(resumeOffset));
                position += 8 + methodSize;
            }

            return result;
        }

        /// <summary>(start offset uint32, length uint32) per hoisted local; 0/0 means no scope.</summary>
        private static byte[] RemapHoistedLocalScopes(byte[] value, EncodedMethodBody body)
        {
            var result = (byte[])value.Clone();
            for (var position = 0; position + 8 <= result.Length; position += 8)
            {
                var start = BinaryPrimitives.ReadInt32LittleEndian(result.AsSpan(position));
                var length = BinaryPrimitives.ReadInt32LittleEndian(result.AsSpan(position + 4));
                if (start == 0 && length == 0)
                    continue;

                var newStart = body.MapOffset(start);
                var newEnd = body.MapOffset(start + length);
                BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(position), newStart);
                BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(position + 4), newEnd - newStart);
            }

            return result;
        }

        private static int ReadCompressedInteger(byte[] data, int position, out int size)
        {
            var first = data[position];
            if ((first & 0x80) == 0)
            {
                size = 1;
                return first;
            }

            if ((first & 0xC0) == 0x80)
            {
                size = 2;
                return ((first & 0x3F) << 8) | data[position + 1];
            }

            size = 4;
            return ((first & 0x1F) << 24) | (data[position + 1] << 16) | (data[position + 2] << 8) | data[position + 3];
        }
    }
}
