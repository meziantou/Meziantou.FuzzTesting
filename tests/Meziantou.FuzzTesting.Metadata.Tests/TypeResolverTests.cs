using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using Mono.Cecil;
using ModuleDefinition = Mono.Cecil.ModuleDefinition;
using TypeDefinition = Mono.Cecil.TypeDefinition;
using TypeReference = Mono.Cecil.TypeReference;

namespace Meziantou.FuzzTesting.Metadata.Tests;

/// <summary>The SRM resolver must answer the questions of the instrumenters exactly like Cecil.</summary>
public sealed class TypeResolverTests(ITestOutputHelper output)
{
    public static TheoryData<string> Assemblies => TestAssemblies.All();

    [Theory]
    [MemberData(nameof(Assemblies))]
    public void SameAnswersAsCecil(string name)
    {
        var assembly = TestAssemblies.Get(name);
        string[] directories = [Path.GetDirectoryName(assembly.Path)!, .. assembly.ProbeDirectories, TestEnvironment.FrameworkDirectory];

        using var cecilResolver = new DefaultAssemblyResolver();
        foreach (var directory in cecilResolver.GetSearchDirectories())
        {
            cecilResolver.RemoveSearchDirectory(directory);
        }

        foreach (var directory in directories)
        {
            cecilResolver.AddSearchDirectory(directory);
        }

        using var module = ModuleDefinition.ReadModule(assembly.Path, new ReaderParameters { AssemblyResolver = cecilResolver });
        using var resolver = new MetadataTypeResolver([Path.GetDirectoryName(assembly.Path)!, .. assembly.ProbeDirectories]);
        using var peReader = new PEReader(File.OpenRead(assembly.Path));
        var reader = peReader.GetMetadataReader(MetadataReaderOptions.None);
        resolver.Register(reader);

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
            var token = MetadataTokens.GetToken(handle);
            var expected = Describe(Resolve((TypeReference)module.LookupToken(token)));
            var info = resolver.GetValueTypeInfo(reader, handle);
            var actual = info is null ? "unresolved" : info.Value.IsEnum ? "enum " + (int)info.Value.EnumUnderlyingType!.Value : info.Value.IsValueType ? "valuetype" : "class";
            if (info is not null)
            {
                resolved++;
            }

            if (expected != actual)
            {
                mismatches.Add($"type 0x{token:X8} {module.LookupToken(token)}: Cecil={expected} SRM={actual}");
            }
        }

        // "Is the declaring type of this field a value type?" (SymbolicInstrumenter.IsReferenceTypeField)
        var fields = new List<EntityHandle>();
        fields.AddRange(reader.FieldDefinitions.Select(h => (EntityHandle)h));
        foreach (var handle in reader.MemberReferences)
        {
            if (reader.GetMemberReference(handle).GetKind() == MemberReferenceKind.Field)
            {
                fields.Add(handle);
            }
        }

        foreach (var handle in fields)
        {
            var token = MetadataTokens.GetToken(handle);
            var field = (FieldReference)module.LookupToken(token);
            var definition = Resolve(field.DeclaringType);
            var expected = definition is null ? "unresolved" : definition.IsValueType.ToString();
            var actual = resolver.IsDeclaringTypeValueType(reader, handle)?.ToString() ?? "unresolved";
            if (expected != actual)
            {
                mismatches.Add($"field 0x{token:X8} {field}: Cecil={expected} SRM={actual}");
            }
        }

        output.WriteLine($"{types.Count} types ({resolved} resolved), {fields.Count} fields");
        Assert.True(mismatches.Count == 0, $"{mismatches.Count} mismatches:{Environment.NewLine}{string.Join(Environment.NewLine, mismatches.Take(50))}");
    }

    private static TypeDefinition? Resolve(TypeReference type)
    {
        try
        {
            return type.Resolve();
        }
        catch (AssemblyResolutionException)
        {
            return null;
        }
    }

    private static string Describe(TypeDefinition? definition)
    {
        if (definition is null)
            return "unresolved";

        if (definition.IsEnum)
        {
            var valueField = definition.Fields.FirstOrDefault(f => !f.IsStatic);
            return valueField is null ? "unresolved" : "enum " + (int)valueField.FieldType.MetadataType;
        }

        return definition.IsValueType ? "valuetype" : "class";
    }
}
