using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using Meziantou.FuzzTesting.Metadata.IL;

namespace Meziantou.FuzzTesting.Metadata;

/// <summary>Hooks called while an assembly is rewritten.</summary>
public interface IAssemblyRewriteHandler
{
    /// <summary>Called once, after the original references are copied and before the first method body. Add the references the bodies will use here.</summary>
    void OnModule(RewriteContext context);

    /// <summary>Called for each method body before it is encoded. Insert instructions or add locals here.</summary>
    void OnMethodBody(RewriteContext context, ILMethodBody body);
}

/// <summary>State of a rewrite: the original reader and the builder of the new metadata, plus helpers to add rows.</summary>
/// <remarks>
/// Original rows keep their row number, so every token of the original assembly is still valid in the new one.
/// Rows added here are appended after the original rows of their table.
/// </remarks>
public sealed class RewriteContext
{
    private readonly Dictionary<int, CallSignature> _addedSignatures = [];

    internal RewriteContext(MetadataReader reader, MetadataBuilder builder, MetadataTypeResolver? typeResolver, MetadataReader? pdbReader)
    {
        Reader = reader;
        Builder = builder;
        TypeResolver = typeResolver;
        PdbReader = pdbReader;
    }

    public MetadataReader Reader { get; }

    /// <summary>The original portable PDB (external or embedded), when it is rewritten with the assembly.</summary>
    public MetadataReader? PdbReader { get; }

    /// <summary>The original sequence points of a method (empty without a PDB).</summary>
    public IEnumerable<SequencePoint> GetSequencePoints(MethodDefinitionHandle method)
    {
        if (PdbReader is null || method.IsNil || MetadataTokens.GetRowNumber(method) > PdbReader.GetTableRowCount(TableIndex.MethodDebugInformation))
            return [];

        return PdbReader.GetMethodDebugInformation(method.ToDebugInformationHandle()).GetSequencePoints();
    }

    public MetadataBuilder Builder { get; }

    /// <summary>Resolver for the referenced assemblies, when one was given in the options.</summary>
    public MetadataTypeResolver? TypeResolver { get; }

    /// <summary>Finds an AssemblyRef of the original assembly by name.</summary>
    public AssemblyReferenceHandle FindAssemblyReference(string name)
    {
        foreach (var handle in Reader.AssemblyReferences)
        {
            if (Reader.StringComparer.Equals(Reader.GetAssemblyReference(handle).Name, name))
                return handle;
        }

        return default;
    }

    public AssemblyReferenceHandle AddAssemblyReference(string name, Version version, string? culture = null, byte[]? publicKeyOrToken = null, AssemblyFlags flags = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(version);
        return Builder.AddAssemblyReference(
            Builder.GetOrAddString(name),
            version,
            string.IsNullOrEmpty(culture) ? default : Builder.GetOrAddString(culture),
            publicKeyOrToken is null ? default : Builder.GetOrAddBlob(publicKeyOrToken),
            flags,
            hashValue: default);
    }

    public TypeReferenceHandle AddTypeReference(EntityHandle resolutionScope, string? ns, string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        return Builder.AddTypeReference(resolutionScope, string.IsNullOrEmpty(ns) ? default : Builder.GetOrAddString(ns), Builder.GetOrAddString(name));
    }

    /// <summary>Adds a MemberRef. Method signatures are remembered so the max stack of bodies calling it can be computed.</summary>
    public MemberReferenceHandle AddMemberReference(EntityHandle parent, string name, BlobBuilder signature)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(signature);
        var bytes = signature.ToArray();
        var handle = Builder.AddMemberReference(parent, Builder.GetOrAddString(name), Builder.GetOrAddBlob(bytes));
        if (bytes.Length > 0 && (bytes[0] & 0x0F) != 0x06) // not a FIELD signature
        {
            _addedSignatures[MetadataTokens.GetToken(handle)] = CallSignature.Decode(bytes);
        }

        return handle;
    }

    /// <summary>Adds a MethodSpec (generic method instantiation).</summary>
    public MethodSpecificationHandle AddMethodSpecification(EntityHandle method, BlobBuilder instantiation)
    {
        ArgumentNullException.ThrowIfNull(instantiation);
        var handle = Builder.AddMethodSpecification(method, Builder.GetOrAddBlob(instantiation));
        _addedSignatures[MetadataTokens.GetToken(handle)] = GetCallSignature(MetadataTokens.GetToken(method));
        return handle;
    }

    /// <summary>Adds a StandAloneSig (calli signature or local variable signature).</summary>
    public StandaloneSignatureHandle AddStandaloneSignature(BlobBuilder signature)
    {
        ArgumentNullException.ThrowIfNull(signature);
        var bytes = signature.ToArray();
        var handle = Builder.AddStandaloneSignature(Builder.GetOrAddBlob(bytes));
        if (bytes.Length > 0 && bytes[0] != 0x07) // not a LOCAL_SIG
        {
            _addedSignatures[MetadataTokens.GetToken(handle)] = CallSignature.Decode(bytes);
        }

        return handle;
    }

    public CustomAttributeHandle AddCustomAttribute(EntityHandle parent, EntityHandle constructor, BlobBuilder value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return Builder.AddCustomAttribute(parent, constructor, Builder.GetOrAddBlob(value));
    }

    /// <summary>Stack effect of the method referenced by a call/callvirt/newobj/calli token.</summary>
    public CallSignature GetCallSignature(int token)
    {
        if (_addedSignatures.TryGetValue(token, out var added))
            return added;

        var handle = MetadataTokens.EntityHandle(token);
        switch (handle.Kind)
        {
            case HandleKind.MethodDefinition:
                return CallSignature.Decode(Reader.GetBlobReader(Reader.GetMethodDefinition((MethodDefinitionHandle)handle).Signature));
            case HandleKind.MemberReference:
                return CallSignature.Decode(Reader.GetBlobReader(Reader.GetMemberReference((MemberReferenceHandle)handle).Signature));
            case HandleKind.MethodSpecification:
                return GetCallSignature(MetadataTokens.GetToken(Reader.GetMethodSpecification((MethodSpecificationHandle)handle).Method));
            case HandleKind.StandaloneSignature:
                return CallSignature.Decode(Reader.GetBlobReader(Reader.GetStandaloneSignature((StandaloneSignatureHandle)handle).Signature));
            default:
                throw new BadImageFormatException($"Token 0x{token:X8} isn't a method");
        }
    }
}
