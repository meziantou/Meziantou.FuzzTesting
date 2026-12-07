using System.Buffers.Binary;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using Meziantou.FuzzTesting.Metadata.IL;

namespace Meziantou.FuzzTesting.Metadata.Tests;

/// <summary>Dumps an assembly and its PDB as text lines that don't depend on heap offsets, so two images can be compared row by row.</summary>
internal static class MetadataDump
{
    private static readonly Guid[] EncKinds =
    [
        new("755F52A8-91C5-45BE-B4B8-209571E552BD"),
        new("A643004C-0240-496F-A783-30D64F4979DE"),
        new("8B78CD68-2EDE-420B-980B-E15884B8AAA3"),
    ];

    public static List<string> DumpMetadata(PEReader peReader)
    {
        var reader = peReader.GetMetadataReader(MetadataReaderOptions.None);
        var lines = new List<string>();
        for (var table = 0; table < MetadataTokens.TableCount; table++)
        {
            lines.Add($"rows {(TableIndex)table} {reader.GetTableRowCount((TableIndex)table)}");
        }

        var module = reader.GetModuleDefinition();
        lines.Add($"module {S(module.Name)} {reader.GetGuid(module.Mvid)} {module.Generation}");
        if (reader.IsAssembly)
        {
            var assembly = reader.GetAssemblyDefinition();
            lines.Add($"assembly {S(assembly.Name)} {assembly.Version} {S(assembly.Culture)} {B(assembly.PublicKey)} {assembly.Flags} {assembly.HashAlgorithm}");
        }

        foreach (var handle in reader.AssemblyReferences)
        {
            var reference = reader.GetAssemblyReference(handle);
            lines.Add($"assemblyref {S(reference.Name)} {reference.Version} {S(reference.Culture)} {B(reference.PublicKeyOrToken)} {reference.Flags} {B(reference.HashValue)}");
        }

        for (var row = 1; row <= reader.GetTableRowCount(TableIndex.ModuleRef); row++)
        {
            lines.Add($"moduleref {S(reader.GetModuleReference(MetadataTokens.ModuleReferenceHandle(row)).Name)}");
        }

        foreach (var handle in reader.TypeReferences)
        {
            var reference = reader.GetTypeReference(handle);
            lines.Add($"typeref {T(reference.ResolutionScope)} {S(reference.Namespace)} {S(reference.Name)}");
        }

        for (var row = 1; row <= reader.GetTableRowCount(TableIndex.TypeSpec); row++)
        {
            lines.Add($"typespec {B(reader.GetTypeSpecification(MetadataTokens.TypeSpecificationHandle(row)).Signature)}");
        }

        foreach (var handle in reader.MemberReferences)
        {
            var reference = reader.GetMemberReference(handle);
            lines.Add($"memberref {T(reference.Parent)} {S(reference.Name)} {B(reference.Signature)}");
        }

        for (var row = 1; row <= reader.GetTableRowCount(TableIndex.MethodSpec); row++)
        {
            var specification = reader.GetMethodSpecification(MetadataTokens.MethodSpecificationHandle(row));
            lines.Add($"methodspec {T(specification.Method)} {B(specification.Signature)}");
        }

        for (var row = 1; row <= reader.GetTableRowCount(TableIndex.StandAloneSig); row++)
        {
            lines.Add($"standalonesig {B(reader.GetStandaloneSignature(MetadataTokens.StandaloneSignatureHandle(row)).Signature)}");
        }

        foreach (var handle in reader.TypeDefinitions)
        {
            var type = reader.GetTypeDefinition(handle);
            var layout = type.GetLayout();
            lines.Add($"typedef {T(handle)} {type.Attributes} {S(type.Namespace)} {S(type.Name)} base={T(type.BaseType)} declaring={T(type.GetDeclaringType())} layout={layout.PackingSize}/{layout.Size}"
                + $" fields={string.Join(",", type.GetFields().Select(f => T(f)))} methods={string.Join(",", type.GetMethods().Select(m => T(m)))}"
                + $" interfaces={string.Join(",", type.GetInterfaceImplementations().Select(i => T(reader.GetInterfaceImplementation(i).Interface)))}"
                + $" events={string.Join(",", type.GetEvents().Select(e => T(e)))} properties={string.Join(",", type.GetProperties().Select(p => T(p)))}"
                + $" generic={string.Join(",", type.GetGenericParameters().Select(p => T(p)))}");
        }

        foreach (var handle in reader.FieldDefinitions)
        {
            var field = reader.GetFieldDefinition(handle);
            var rva = field.GetRelativeVirtualAddress();
            var data = rva == 0 ? "" : Convert.ToHexString(SHA256.HashData(peReader.GetSectionData(rva).GetContent(0, FieldDataSize(reader, field)).AsSpan()))[..16];
            lines.Add($"field {T(handle)} {field.Attributes} {S(field.Name)} {B(field.Signature)} offset={field.GetOffset()} marshal={B(field.GetMarshallingDescriptor())} default={T(field.GetDefaultValue())} rvadata={data}");
        }

        foreach (var handle in reader.MethodDefinitions)
        {
            var method = reader.GetMethodDefinition(handle);
            var import = method.GetImport();
            lines.Add($"method {T(handle)} {method.Attributes} {method.ImplAttributes} {S(method.Name)} {B(method.Signature)} hasbody={method.RelativeVirtualAddress != 0}"
                + $" params={string.Join(",", method.GetParameters().Select(p => T(p)))} import={S(import.Name)}/{import.Attributes}/{T(import.Module)}"
                + $" generic={string.Join(",", method.GetGenericParameters().Select(p => T(p)))}");
        }

        for (var row = 1; row <= reader.GetTableRowCount(TableIndex.Param); row++)
        {
            var parameter = reader.GetParameter(MetadataTokens.ParameterHandle(row));
            lines.Add($"param {parameter.Attributes} {S(parameter.Name)} {parameter.SequenceNumber} marshal={B(parameter.GetMarshallingDescriptor())} default={T(parameter.GetDefaultValue())}");
        }

        for (var row = 1; row <= reader.GetTableRowCount(TableIndex.Constant); row++)
        {
            var constant = reader.GetConstant(MetadataTokens.ConstantHandle(row));
            lines.Add($"constant {T(constant.Parent)} {constant.TypeCode} {B(constant.Value)}");
        }

        foreach (var handle in reader.CustomAttributes)
        {
            var attribute = reader.GetCustomAttribute(handle);
            lines.Add($"customattribute {T(attribute.Parent)} {T(attribute.Constructor)} {B(attribute.Value)}");
        }

        foreach (var handle in reader.DeclarativeSecurityAttributes)
        {
            var attribute = reader.GetDeclarativeSecurityAttribute(handle);
            lines.Add($"declsecurity {T(attribute.Parent)} {attribute.Action} {B(attribute.PermissionSet)}");
        }

        foreach (var handle in reader.EventDefinitions)
        {
            var definition = reader.GetEventDefinition(handle);
            var accessors = definition.GetAccessors();
            lines.Add($"event {definition.Attributes} {S(definition.Name)} {T(definition.Type)} {T(accessors.Adder)} {T(accessors.Remover)} {T(accessors.Raiser)} {string.Join(",", accessors.Others.Select(o => T(o)))}");
        }

        foreach (var handle in reader.PropertyDefinitions)
        {
            var definition = reader.GetPropertyDefinition(handle);
            var accessors = definition.GetAccessors();
            lines.Add($"property {definition.Attributes} {S(definition.Name)} {B(definition.Signature)} {T(accessors.Getter)} {T(accessors.Setter)} {string.Join(",", accessors.Others.Select(o => T(o)))}");
        }

        for (var row = 1; row <= reader.GetTableRowCount(TableIndex.MethodImpl); row++)
        {
            var implementation = reader.GetMethodImplementation(MetadataTokens.MethodImplementationHandle(row));
            lines.Add($"methodimpl {T(implementation.Type)} {T(implementation.MethodBody)} {T(implementation.MethodDeclaration)}");
        }

        for (var row = 1; row <= reader.GetTableRowCount(TableIndex.GenericParam); row++)
        {
            var parameter = reader.GetGenericParameter(MetadataTokens.GenericParameterHandle(row));
            lines.Add($"genericparam {T(parameter.Parent)} {parameter.Attributes} {S(parameter.Name)} {parameter.Index} {string.Join(",", parameter.GetConstraints().Select(c => T(reader.GetGenericParameterConstraint(c).Type)))}");
        }

        foreach (var handle in reader.AssemblyFiles)
        {
            var file = reader.GetAssemblyFile(handle);
            lines.Add($"file {S(file.Name)} {B(file.HashValue)} {file.ContainsMetadata}");
        }

        foreach (var handle in reader.ExportedTypes)
        {
            var exported = reader.GetExportedType(handle);
            lines.Add($"exportedtype {exported.Attributes} {S(exported.Namespace)} {S(exported.Name)} {T(exported.Implementation)} {exported.GetTypeDefinitionId()}");
        }

        var resources = peReader.PEHeaders.CorHeader!.ResourcesDirectory;
        foreach (var handle in reader.ManifestResources)
        {
            var resource = reader.GetManifestResource(handle);
            var data = "";
            if (resource.Implementation.IsNil)
            {
                var block = peReader.GetSectionData(resources.RelativeVirtualAddress + (int)resource.Offset);
                var length = block.GetReader().ReadInt32();
                data = Convert.ToHexString(SHA256.HashData(block.GetContent(4, length).AsSpan()));
            }

            lines.Add($"resource {resource.Attributes} {S(resource.Name)} {T(resource.Implementation)} {data}");
        }

        return lines;

        static int FieldDataSize(MetadataReader reader, FieldDefinition field)
        {
            var signature = reader.GetBlobReader(field.Signature);
            signature.ReadSignatureHeader();
            return signature.ReadSignatureTypeCode() switch
            {
                SignatureTypeCode.Boolean or SignatureTypeCode.SByte or SignatureTypeCode.Byte => 1,
                SignatureTypeCode.Char or SignatureTypeCode.Int16 or SignatureTypeCode.UInt16 => 2,
                SignatureTypeCode.Int32 or SignatureTypeCode.UInt32 or SignatureTypeCode.Single => 4,
                SignatureTypeCode.Int64 or SignatureTypeCode.UInt64 or SignatureTypeCode.Double => 8,
                SignatureTypeCode.TypeHandle when signature.ReadTypeHandle() is { Kind: HandleKind.TypeDefinition } type => reader.GetTypeDefinition((TypeDefinitionHandle)type).GetLayout().Size,
                _ => 0,
            };
        }

        string S(StringHandle handle) => handle.IsNil ? "<nil>" : "'" + reader.GetString(handle) + "'";
        string B(BlobHandle handle) => handle.IsNil ? "<nil>" : Convert.ToHexString(reader.GetBlobBytes(handle));
        static string T(EntityHandle handle) => handle.IsNil ? "<nil>" : $"0x{MetadataTokens.GetToken(handle):X8}";
    }

    /// <summary>One entry per method body: header values, instructions (offsets included) and regions.</summary>
    public static List<string> DumpBodies(PEReader peReader, bool includeMaxStack)
    {
        var reader = peReader.GetMetadataReader(MetadataReaderOptions.None);
        var lines = new List<string>();
        foreach (var handle in reader.MethodDefinitions)
        {
            var method = reader.GetMethodDefinition(handle);
            if (method.RelativeVirtualAddress == 0)
                continue;

            var block = peReader.GetMethodBody(method.RelativeVirtualAddress);
            var body = ILMethodBody.Decode(reader, handle, block);
            lines.Add($"body 0x{MetadataTokens.GetToken(handle):X8} size={body.OriginalCodeSize} initlocals={block.LocalVariablesInitialized && (!block.LocalSignature.IsNil || body.Instructions.Any(i => i.OpCode == ILOpCode.Localloc))} locals=0x{MetadataTokens.GetToken(block.LocalSignature):X8}" + (includeMaxStack ? $" maxstack={block.MaxStack}" : ""));
            foreach (var instruction in body.Instructions)
            {
                lines.Add("  " + instruction);
            }

            foreach (var region in block.ExceptionRegions)
            {
                lines.Add($"  region {region.Kind} try={region.TryOffset}+{region.TryLength} handler={region.HandlerOffset}+{region.HandlerLength} filter={region.FilterOffset} catch=0x{MetadataTokens.GetToken(region.CatchType):X8}");
            }
        }

        return lines;
    }

    /// <summary>All the debug tables, with blobs decoded.</summary>
    public static List<string> DumpPdb(MetadataReader pdb)
    {
        var lines = new List<string>();
        foreach (var handle in pdb.Documents)
        {
            var document = pdb.GetDocument(handle);
            lines.Add($"document {pdb.GetString(document.Name)} {pdb.GetGuid(document.Language)} {pdb.GetGuid(document.HashAlgorithm)} {B(document.Hash)}");
        }

        foreach (var handle in pdb.MethodDebugInformation)
        {
            var information = pdb.GetMethodDebugInformation(handle);
            lines.Add($"method 0x{MetadataTokens.GetToken(handle.ToDefinitionHandle()):X8} document={MetadataTokens.GetRowNumber(information.Document)} kickoff={MetadataTokens.GetToken(information.GetStateMachineKickoffMethod()):X8}");
            if (information.SequencePointsBlob.IsNil)
                continue;

            foreach (var point in information.GetSequencePoints())
            {
                lines.Add("  " + DescribeSequencePoint(pdb, point, point.Offset));
            }
        }

        foreach (var handle in pdb.LocalScopes)
        {
            var scope = pdb.GetLocalScope(handle);
            lines.Add($"scope 0x{MetadataTokens.GetToken(scope.Method):X8} import={MetadataTokens.GetRowNumber(scope.ImportScope)} {scope.StartOffset}+{scope.Length}");
            foreach (var variableHandle in scope.GetLocalVariables())
            {
                var variable = pdb.GetLocalVariable(variableHandle);
                lines.Add($"  variable {variable.Attributes} {variable.Index} {pdb.GetString(variable.Name)}");
            }

            foreach (var constantHandle in scope.GetLocalConstants())
            {
                var constant = pdb.GetLocalConstant(constantHandle);
                lines.Add($"  constant {pdb.GetString(constant.Name)} {B(constant.Signature)}");
            }
        }

        foreach (var handle in pdb.ImportScopes)
        {
            var scope = pdb.GetImportScope(handle);
            lines.Add($"importscope parent={MetadataTokens.GetRowNumber(scope.Parent)}");
            foreach (var import in scope.GetImports())
            {
                var isType = import.Kind is ImportDefinitionKind.ImportType or ImportDefinitionKind.AliasType;
                var hasNamespace = import.Kind is ImportDefinitionKind.ImportNamespace or ImportDefinitionKind.ImportAssemblyNamespace or ImportDefinitionKind.ImportXmlNamespace or ImportDefinitionKind.AliasNamespace or ImportDefinitionKind.AliasAssemblyNamespace;
                var target = isType ? $"type=0x{MetadataTokens.GetToken(import.TargetType):X8}" : hasNamespace ? $"ns={B(import.TargetNamespace)}" : "";
                lines.Add($"  import {import.Kind} alias={B(import.Alias)} assembly={MetadataTokens.GetRowNumber(import.TargetAssembly)} {target}");
            }
        }

        foreach (var handle in pdb.CustomDebugInformation)
        {
            var information = pdb.GetCustomDebugInformation(handle);
            var kind = pdb.GetGuid(information.Kind);
            if (EncKinds.Contains(kind))
                continue;

            lines.Add($"cdi 0x{MetadataTokens.GetToken(information.Parent):X8} {kind} {B(information.Value)}");
        }

        return lines;

        string B(BlobHandle handle) => handle.IsNil ? "<nil>" : Convert.ToHexString(pdb.GetBlobBytes(handle));
    }

    public static string DescribeSequencePoint(MetadataReader pdb, SequencePoint point, int offset)
    {
        var document = pdb.GetString(pdb.GetDocument(point.Document).Name);
        return point.IsHidden ? $"IL_{offset:X4} hidden {document}" : $"IL_{offset:X4} {point.StartLine}:{point.StartColumn}-{point.EndLine}:{point.EndColumn} {document}";
    }

    /// <summary>Native resources as (path, data hash) entries.</summary>
    public static List<string> DumpWin32Resources(PEReader peReader)
    {
        var lines = new List<string>();
        var directory = peReader.PEHeaders.PEHeader!.ResourceTableDirectory;
        if (directory.RelativeVirtualAddress == 0)
            return lines;

        var block = peReader.GetSectionData(directory.RelativeVirtualAddress);
        var data = block.GetContent().AsSpan().ToArray();
        Walk(0, "");
        return lines;

        void Walk(int offset, string path)
        {
            var named = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset + 12));
            var ids = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset + 14));
            for (var i = 0; i < named + ids; i++)
            {
                var entry = offset + 16 + (i * 8);
                var name = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(entry));
                var target = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(entry + 4));
                var entryPath = path + "/" + name.ToString("X", System.Globalization.CultureInfo.InvariantCulture);
                if ((target & 0x8000_0000) != 0)
                {
                    Walk((int)(target & 0x7FFF_FFFF), entryPath);
                }
                else
                {
                    var rva = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan((int)target));
                    var size = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan((int)target + 4));
                    var content = peReader.GetSectionData(rva).GetContent(0, size);
                    lines.Add($"{entryPath} {size} {Convert.ToHexString(SHA256.HashData(content.AsSpan()))}");
                }
            }
        }
    }

    public static MetadataReaderProvider? OpenPdb(PEReader peReader, string path)
    {
        foreach (var entry in peReader.ReadDebugDirectory())
        {
            if (entry.Type == DebugDirectoryEntryType.EmbeddedPortablePdb)
                return peReader.ReadEmbeddedPortablePdbDebugDirectoryData(entry);
        }

        var pdbPath = Path.ChangeExtension(path, ".pdb");
        if (!File.Exists(pdbPath))
            return null;

        var bytes = File.ReadAllBytes(pdbPath);
        if (bytes.Length < 4 || BinaryPrimitives.ReadUInt32LittleEndian(bytes) != 0x424A5342) // BSJB: portable PDB
            return null;

        return MetadataReaderProvider.FromPortablePdbImage(System.Runtime.InteropServices.ImmutableCollectionsMarshal.AsImmutableArray(bytes));
    }
}
