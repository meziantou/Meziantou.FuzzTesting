using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using Meziantou.FuzzTesting;

namespace SelfFuzz;

/// <summary>The metadata of the generated assembly: a class <c>P</c>, an enum <c>E</c> and a struct <c>S</c>. The methods are generated from the input.</summary>
internal sealed class IlProgram
{
    public const string AssemblyName = "GeneratedProgram";

    /// <summary>The first methods call the next ones only, so there is no recursion.</summary>
    public const int FunctionCount = 2;

    private readonly MetadataBuilder _metadata = new();
    private readonly Dictionary<string, MemberReferenceHandle> _references = new(StringComparer.Ordinal);
    private readonly AssemblyReferenceHandle _runtime;
    private readonly List<string> _methods = [];

    private IlProgram()
    {
        var version = typeof(object).Assembly.GetName().Version!;
        _runtime = _metadata.AddAssemblyReference(_metadata.GetOrAddString("System.Runtime"), version, default, _metadata.GetOrAddBlob((byte[])[0xB0, 0x3F, 0x5F, 0x7F, 0x11, 0xD5, 0x0A, 0x3A]), default, default);
        Object = AddType("Object");
        Exception = AddType("Exception");
        DivideByZero = AddType("DivideByZeroException");
        Overflow = AddType("OverflowException");
        InvalidOperation = AddType("InvalidOperationException");
        String = AddType("String");
        Int32 = AddType("Int32");
        Math = AddType("Math");
        Char = AddType("Char");
    }

    public TypeReferenceHandle Object { get; }
    public TypeReferenceHandle Exception { get; }
    public TypeReferenceHandle DivideByZero { get; }
    public TypeReferenceHandle Overflow { get; }
    public TypeReferenceHandle InvalidOperation { get; }
    public TypeReferenceHandle String { get; }
    public TypeReferenceHandle Int32 { get; }
    public TypeReferenceHandle Math { get; }
    public TypeReferenceHandle Char { get; }

    // The rows of the tables, in the order of AddDefinitions
    public static TypeDefinitionHandle Enum => MetadataTokens.TypeDefinitionHandle(2);
    public static TypeDefinitionHandle Struct => MetadataTokens.TypeDefinitionHandle(3);
    public static FieldDefinitionHandle StructInt => MetadataTokens.FieldDefinitionHandle(2);
    public static FieldDefinitionHandle StructLong => MetadataTokens.FieldDefinitionHandle(3);
    public static FieldDefinitionHandle InstanceInt => MetadataTokens.FieldDefinitionHandle(4);
    public static FieldDefinitionHandle InstanceLong => MetadataTokens.FieldDefinitionHandle(5);
    public static FieldDefinitionHandle InstanceEnum => MetadataTokens.FieldDefinitionHandle(6);
    public static FieldDefinitionHandle StaticInt => MetadataTokens.FieldDefinitionHandle(7);
    public static FieldDefinitionHandle StaticLong => MetadataTokens.FieldDefinitionHandle(8);
    public static FieldDefinitionHandle StaticEnum => MetadataTokens.FieldDefinitionHandle(9);
    public static FieldDefinitionHandle StaticArray => MetadataTokens.FieldDefinitionHandle(10);
    public static FieldDefinitionHandle Hash => MetadataTokens.FieldDefinitionHandle(11);
    public static FieldDefinitionHandle Fuel => MetadataTokens.FieldDefinitionHandle(12);
    public static MethodDefinitionHandle Constructor => MetadataTokens.MethodDefinitionHandle(1);

    /// <summary><c>static T Id&lt;T&gt;(T)</c></summary>
    public static MethodDefinitionHandle Identity => MetadataTokens.MethodDefinitionHandle(2);

    /// <summary><c>static long Main(int, long, double, string)</c></summary>
    public static MethodDefinitionHandle Main => MetadataTokens.MethodDefinitionHandle(3);

    /// <summary><c>static int F1(int, long)</c>, and <c>int F2(int, long)</c> on an instance</summary>
    public static MethodDefinitionHandle GetFunction(int index) => MetadataTokens.MethodDefinitionHandle(4 + index);

    /// <summary>Generates an assembly, and the text of its methods.</summary>
    public static (byte[] Image, string Text) Generate(FuzzInput input)
    {
        var program = new IlProgram();
        var stream = new MethodBodyStreamEncoder(new BlobBuilder());
        program.AddDefinitions(stream, input);

        var pe = new ManagedPEBuilder(PEHeaderBuilder.CreateLibraryHeader(), new MetadataRootBuilder(program._metadata), stream.Builder,
            deterministicIdProvider: _ => new BlobContentId(new Guid("5B1F3F1B-7C0F-4B0E-9C37-0A1B2C3D4E5F"), 1));
        var image = new BlobBuilder();
        pe.Serialize(image);
        return (image.ToArray(), string.Join("\n\n", program._methods));
    }

    public int GetString(string value) => MetadataTokens.GetToken(_metadata.GetOrAddUserString(value));

    public MemberReferenceHandle GetMethod(TypeReferenceHandle type, string name, bool isInstance, Action<ReturnTypeEncoder> returnType, params Action<SignatureTypeEncoder>[] parameters)
    {
        var signature = CreateSignature(isInstance, 0, returnType, parameters);
        var key = MetadataTokens.GetToken(type) + name + Convert.ToHexString(signature.ToArray());
        if (!_references.TryGetValue(key, out var handle))
        {
            handle = _metadata.AddMemberReference(type, _metadata.GetOrAddString(name), _metadata.GetOrAddBlob(signature));
            _references.Add(key, handle);
        }

        return handle;
    }

    /// <summary><c>Id&lt;type&gt;</c></summary>
    public MethodSpecificationHandle GetIdentity(Action<SignatureTypeEncoder> type)
    {
        var blob = new BlobBuilder();
        type(new BlobEncoder(blob).MethodSpecificationSignature(1).AddArgument());
        return _metadata.AddMethodSpecification(Identity, _metadata.GetOrAddBlob(blob));
    }

    public StandaloneSignatureHandle GetLocals(IReadOnlyList<Action<SignatureTypeEncoder>> types)
    {
        var blob = new BlobBuilder();
        var encoder = new BlobEncoder(blob).LocalVariableSignature(types.Count);
        foreach (var type in types)
        {
            type(encoder.AddVariable().Type());
        }

        return _metadata.AddStandaloneSignature(_metadata.GetOrAddBlob(blob));
    }

    private void AddDefinitions(MethodBodyStreamEncoder stream, FuzzInput input)
    {
        _metadata.AddModule(0, _metadata.GetOrAddString(AssemblyName + ".dll"), _metadata.GetOrAddGuid(new Guid("0F8FAD5B-D9CB-469F-A165-70867728950E")), default, default);
        _metadata.AddAssembly(_metadata.GetOrAddString(AssemblyName), new Version(1, 0, 0, 0), default, default, default, default);

        const TypeAttributes PublicSealed = TypeAttributes.Public | TypeAttributes.Sealed;
        var firstMethod = MetadataTokens.MethodDefinitionHandle(1);
        _metadata.AddTypeDefinition(default, default, _metadata.GetOrAddString("<Module>"), default, MetadataTokens.FieldDefinitionHandle(1), firstMethod);
        _metadata.AddTypeDefinition(PublicSealed, default, _metadata.GetOrAddString("E"), AddType("Enum"), MetadataTokens.FieldDefinitionHandle(1), firstMethod);
        _metadata.AddTypeDefinition(PublicSealed | TypeAttributes.SequentialLayout, default, _metadata.GetOrAddString("S"), AddType("ValueType"), StructInt, firstMethod);
        _metadata.AddTypeDefinition(PublicSealed, default, _metadata.GetOrAddString("P"), Object, InstanceInt, firstMethod);

        AddField("value__", FieldAttributes.Public | FieldAttributes.SpecialName | FieldAttributes.RTSpecialName, IlTypes.Int32);
        AddField("X", FieldAttributes.Public, IlTypes.Int32);
        AddField("Y", FieldAttributes.Public, IlTypes.Int64);
        AddField("I", FieldAttributes.Public, IlTypes.Int32);
        AddField("L", FieldAttributes.Public, IlTypes.Int64);
        AddField("E", FieldAttributes.Public, IlTypes.Enum);
        AddField("SI", FieldAttributes.Public | FieldAttributes.Static, IlTypes.Int32);
        AddField("SL", FieldAttributes.Public | FieldAttributes.Static, IlTypes.Int64);
        AddField("SE", FieldAttributes.Public | FieldAttributes.Static, IlTypes.Enum);
        AddField("SA", FieldAttributes.Public | FieldAttributes.Static, IlTypes.Array);
        AddField("Hash", FieldAttributes.Public | FieldAttributes.Static, IlTypes.Int64);
        AddField("Fuel", FieldAttributes.Public | FieldAttributes.Static, IlTypes.Int32);

        var constructor = new IlMethodWriter();
        constructor.Emit(ILOpCode.Ldarg_0, 1);
        constructor.Emit(ILOpCode.Call, -1, MetadataTokens.GetToken(GetMethod(Object, ".ctor", isInstance: true, type => type.Void())));
        constructor.Emit(ILOpCode.Ret, 0);
        AddMethod(".ctor", MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName,
            CreateSignature(isInstance: true, 0, type => type.Void()), constructor.Write(stream, default));

        var identity = new IlMethodWriter();
        identity.Emit(ILOpCode.Ldarg_0, 1);
        identity.Emit(ILOpCode.Ret, -1);
        var identityHandle = AddMethod("Id", MethodAttributes.Public | MethodAttributes.Static, CreateSignature(isInstance: false, 1, type => type.Type().GenericMethodTypeParameter(0), type => type.GenericMethodTypeParameter(0)), identity.Write(stream, default));
        _metadata.AddGenericParameter(identityHandle, default, _metadata.GetOrAddString("T"), 0);

        AddGenerated("Main", isInstance: false, function: -1, CreateSignature(isInstance: false, 0, type => type.Type().Int64(), IlTypes.Int32, IlTypes.Int64, IlTypes.Double, IlTypes.String));
        for (var i = 0; i < FunctionCount; i++)
        {
            AddGenerated("F" + (i + 1), isInstance: i % 2 != 0, function: i, CreateSignature(isInstance: i % 2 != 0, 0, type => type.Type().Int32(), IlTypes.Int32, IlTypes.Int64));
        }

        void AddGenerated(string name, bool isInstance, int function, BlobBuilder signature)
        {
            var generator = new IlMethodGenerator(this, input, function);
            var writer = generator.Generate(out var locals);
            AddMethod(name, MethodAttributes.Public | MethodAttributes.HideBySig | (isInstance ? MethodAttributes.PrivateScope : MethodAttributes.Static), signature, writer.Write(stream, locals));
            _methods.Add(name + ":\n" + writer);
        }
    }

    private MethodDefinitionHandle AddMethod(string name, MethodAttributes attributes, BlobBuilder signature, int bodyOffset)
        => _metadata.AddMethodDefinition(attributes, MethodImplAttributes.IL, _metadata.GetOrAddString(name), _metadata.GetOrAddBlob(signature), bodyOffset, MetadataTokens.ParameterHandle(1));

    private void AddField(string name, FieldAttributes attributes, Action<SignatureTypeEncoder> type)
    {
        var signature = new BlobBuilder();
        type(new BlobEncoder(signature).Field().Type());
        _metadata.AddFieldDefinition(attributes, _metadata.GetOrAddString(name), _metadata.GetOrAddBlob(signature));
    }

    private TypeReferenceHandle AddType(string name) => _metadata.AddTypeReference(_runtime, _metadata.GetOrAddString("System"), _metadata.GetOrAddString(name));

    private static BlobBuilder CreateSignature(bool isInstance, int genericParameterCount, Action<ReturnTypeEncoder> returnType, params Action<SignatureTypeEncoder>[] parameters)
    {
        var signature = new BlobBuilder();
        new BlobEncoder(signature).MethodSignature(genericParameterCount: genericParameterCount, isInstanceMethod: isInstance).Parameters(parameters.Length, returnType, encoder =>
        {
            foreach (var parameter in parameters)
            {
                parameter(encoder.AddParameter().Type());
            }
        });
        return signature;
    }
}

/// <summary>The types of the signatures of the generated assembly.</summary>
internal static class IlTypes
{
    public static Action<SignatureTypeEncoder> Int32 { get; } = type => type.Int32();
    public static Action<SignatureTypeEncoder> Int32Reference { get; } = type =>
    {
        type.Builder.WriteByte((byte)SignatureTypeCode.ByReference);
        type.Int32();
    };
    public static Action<SignatureTypeEncoder> Int64 { get; } = type => type.Int64();
    public static Action<SignatureTypeEncoder> Double { get; } = type => type.Double();
    public static Action<SignatureTypeEncoder> String { get; } = type => type.String();
    public static Action<SignatureTypeEncoder> Char { get; } = type => type.Char();
    public static Action<SignatureTypeEncoder> Enum { get; } = type => type.Type(IlProgram.Enum, isValueType: true);
    public static Action<SignatureTypeEncoder> Struct { get; } = type => type.Type(IlProgram.Struct, isValueType: true);
    public static Action<SignatureTypeEncoder> Program { get; } = type => type.Type(MetadataTokens.TypeDefinitionHandle(4), isValueType: false);
    public static Action<SignatureTypeEncoder> Array { get; } = type => type.SZArray().Int32();
}
