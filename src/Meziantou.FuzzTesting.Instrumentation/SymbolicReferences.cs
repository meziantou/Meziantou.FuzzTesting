using System.Reflection.Metadata;
using static Meziantou.FuzzTesting.Instrumentation.SignatureBlob;

namespace Meziantou.FuzzTesting.Instrumentation;

/// <summary>References to the hooks of <c>Meziantou.FuzzTesting.Runtime.Symbolic</c>, in the scope of the instrumented module.</summary>
internal sealed class SymbolicReferences
{
    private readonly RuntimeReferences _references;
    private readonly TypeReferenceHandle _type;
    private readonly Dictionary<string, MemberReferenceHandle> _readIntegers = new(StringComparer.Ordinal);

    public SymbolicReferences(RuntimeReferences references, TypeReferenceHandle type)
    {
        _references = references;
        _type = type;
        const byte i32 = ElementInt32;
        const byte i64 = ElementInt64;
        const byte obj = ElementObject;
        const byte v = ElementVoid;

        Enter = Create("Enter", i32, i32, i32, i32);
        Restore = Create("Restore", v, i32);
        Return = Create("Return", v, i32);
        Leave = Create("Leave", v);
        PrepareCall = Create("PrepareCall", v, i32, i32, i32);
        AfterCall = Create("AfterCall", v, i32, i32, i32);
        InputRead = Create("InputRead", v, i32, i32, i32, i32);
        InputBytes = Create("InputBytes", v, obj);
        InputString = Create("InputString", v, obj);
        StringChar = Create("StringChar", i32, ElementString, i32, i32);
        DeriveString = Create("DeriveString", v, obj);
        ParsedInt32 = Create("ParsedInt32", v, i32, i32);
        TryParsedInt32 = Create("TryParsedInt32", v, i32, i32, i32);
        Copy = Create("Copy", v, i32, i32);
        Clear = Create("Clear", v, i32);
        LoadField = Create("LoadField", v, obj, i32, i32);
        StoreField = Create("StoreField", v, obj, i32, i32);
        LoadStaticField = Create("LoadStaticField", v, i32, i32);
        StoreStaticField = Create("StoreStaticField", v, i32, i32);
        Binary32 = Create("Binary32", i32, i32, i32, i32, i32);
        Binary64 = Create("Binary64", i64, i64, i64, i32, i32);
        Shift32 = Create("Shift32", i32, i32, i32, i32, i32);
        Shift64 = Create("Shift64", i64, i64, i32, i32, i32);
        Unary32 = Create("Unary32", i32, i32, i32, i32);
        Unary64 = Create("Unary64", i64, i64, i32, i32);
        Compare32 = Create("Compare32", i32, i32, i32, i32, i32);
        Compare64 = Create("Compare64", i32, i64, i64, i32, i32);
        CompareBranch32 = Create("CompareBranch32", i32, i32, i32, i32, i32, i32);
        CompareBranch64 = Create("CompareBranch64", i32, i64, i64, i32, i32, i32);
        Branch32 = Create("Branch32", v, i32, i32, i32);
        Branch64 = Create("Branch64", v, i64, i32, i32);
        Switch32 = Create("Switch32", v, i32, i32, i32, i32);
        Conv32To32 = Create("Conv32To32", i32, i32, i32, i32);
        Conv32To64 = Create("Conv32To64", i64, i32, i32, i32);
        Conv64To32 = Create("Conv64To32", i32, i64, i32, i32);
        Conv64To64 = Create("Conv64To64", i64, i64, i32, i32);
        LoadElement32 = Create("LoadElement32", i32, obj, i32, i32, i32);
        LoadElement64 = Create("LoadElement64", i64, obj, i32, i32, i32);
        StoreElement32 = Create("StoreElement32", v, obj, i32, i32, i32, i32);
        StoreElement64 = Create("StoreElement64", v, obj, i32, i64, i32, i32);
        DeriveCreatedString = Create("DeriveCreatedString", v, obj);
        CharPredicate = Create("CharPredicate", i32, i32, i32, i32);
        CharCase = Create("CharCase", i32, i32, i32, i32, i32);
        Math32 = Create("Math32", i32, i32, i32, i32, i32, i32);
        Math64 = Create("Math64", i64, i64, i64, i32, i32, i32);
        Abs32 = Create("Abs32", i32, i32, i32, i32);
        Abs64 = Create("Abs64", i64, i64, i32, i32);
        Clamp32 = Create("Clamp32", i32, i32, i32, i32, i32, i32, i32);
        Clamp64 = Create("Clamp64", i64, i64, i64, i64, i32, i32, i32);

        // int LoadIndirect<Type>(ref <type> address, int slot, int instruction): one per type, so the code stays verifiable
        foreach (var (typeCode, name) in (ReadOnlySpan<(SignatureTypeCode, string)>)[(SignatureTypeCode.Boolean, "Boolean"), (SignatureTypeCode.Char, "Char"), (SignatureTypeCode.SByte, "SByte"), (SignatureTypeCode.Byte, "Byte"), (SignatureTypeCode.Int16, "Int16"), (SignatureTypeCode.UInt16, "UInt16"), (SignatureTypeCode.Int32, "Int32"), (SignatureTypeCode.UInt32, "UInt32")])
        {
            var signature = new BlobBuilder();
            signature.WriteByte(0x00);
            signature.WriteCompressedInteger(3);
            signature.WriteByte(i32);
            signature.WriteByte(ElementByReference);
            signature.WriteByte((byte)typeCode);
            signature.WriteByte(i32);
            signature.WriteByte(i32);
            LoadIndirect[typeCode] = references.CreateStatic(type, "LoadIndirect" + name, signature);
        }

        MemberReferenceHandle Create(string name, byte returnType, params byte[] parameterTypes) => references.CreateStatic(type, name, returnType, parameterTypes);
    }

    public MemberReferenceHandle Enter { get; }
    public MemberReferenceHandle Restore { get; }
    public MemberReferenceHandle Return { get; }
    public MemberReferenceHandle Leave { get; }
    public MemberReferenceHandle PrepareCall { get; }
    public MemberReferenceHandle AfterCall { get; }
    public MemberReferenceHandle InputRead { get; }
    public MemberReferenceHandle InputBytes { get; }
    public MemberReferenceHandle InputString { get; }
    public MemberReferenceHandle StringChar { get; }
    public MemberReferenceHandle DeriveString { get; }
    public MemberReferenceHandle ParsedInt32 { get; }
    public MemberReferenceHandle TryParsedInt32 { get; }
    public MemberReferenceHandle Copy { get; }
    public MemberReferenceHandle Clear { get; }
    public MemberReferenceHandle LoadField { get; }
    public MemberReferenceHandle StoreField { get; }
    public MemberReferenceHandle LoadStaticField { get; }
    public MemberReferenceHandle StoreStaticField { get; }
    public MemberReferenceHandle Binary32 { get; }
    public MemberReferenceHandle Binary64 { get; }
    public MemberReferenceHandle Shift32 { get; }
    public MemberReferenceHandle Shift64 { get; }
    public MemberReferenceHandle Unary32 { get; }
    public MemberReferenceHandle Unary64 { get; }
    public MemberReferenceHandle Compare32 { get; }
    public MemberReferenceHandle Compare64 { get; }
    public MemberReferenceHandle CompareBranch32 { get; }
    public MemberReferenceHandle CompareBranch64 { get; }
    public MemberReferenceHandle Branch32 { get; }
    public MemberReferenceHandle Branch64 { get; }
    public MemberReferenceHandle Switch32 { get; }
    public MemberReferenceHandle Conv32To32 { get; }
    public MemberReferenceHandle Conv32To64 { get; }
    public MemberReferenceHandle Conv64To32 { get; }
    public MemberReferenceHandle Conv64To64 { get; }
    public MemberReferenceHandle LoadElement32 { get; }
    public MemberReferenceHandle LoadElement64 { get; }
    public MemberReferenceHandle StoreElement32 { get; }
    public MemberReferenceHandle StoreElement64 { get; }
    public MemberReferenceHandle DeriveCreatedString { get; }
    public MemberReferenceHandle CharPredicate { get; }

    public MemberReferenceHandle CharCase { get; }

    public MemberReferenceHandle Math32 { get; }

    public MemberReferenceHandle Math64 { get; }

    public MemberReferenceHandle Abs32 { get; }

    public MemberReferenceHandle Abs64 { get; }

    public MemberReferenceHandle Clamp32 { get; }

    public MemberReferenceHandle Clamp64 { get; }

    /// <summary>The <c>LoadIndirect</c> hook of each type of value.</summary>
    public Dictionary<SignatureTypeCode, MemberReferenceHandle> LoadIndirect { get; } = [];

    /// <summary>
    /// The hook of a method that reads an integer from bytes (<c>BinaryPrimitives.ReadInt32LittleEndian</c>,
    /// <c>BitConverter.ToInt32</c>): same name and parameters, plus the slot.
    /// </summary>
    public MemberReferenceHandle GetReadInteger(MetadataReader reader, CalledMethod called)
    {
        var blob = reader.GetBlobReader(called.Signature);
        blob.ReadSignatureHeader();
        var count = blob.ReadCompressedInteger();
        var signature = new BlobBuilder();
        signature.WriteByte(0x00);
        signature.WriteCompressedInteger(count + 1);
        for (var i = 0; i < count + 1; i++) // The return type and the parameters
        {
            CopyType(ref blob, signature, methodParameter0: null);
        }

        signature.WriteByte(ElementInt32);
        var key = called.Name + ":" + Convert.ToHexString(signature.ToArray());
        if (!_readIntegers.TryGetValue(key, out var handle))
        {
            handle = _references.CreateStatic(_type, called.Name, signature);
            _readIntegers.Add(key, handle);
        }

        return handle;
    }
}
