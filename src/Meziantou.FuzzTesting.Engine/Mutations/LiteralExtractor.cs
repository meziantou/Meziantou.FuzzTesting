using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;

namespace Meziantou.FuzzTesting.Engine.Mutations;

/// <summary>
/// Reads the constants of the instrumented assemblies to use them as a dictionary, like the "autodictionary" of AFL++:
/// the string literals (<c>ldstr</c>) and the UTF-8 literals (<c>"..."u8</c>, stored as static data). The comparisons
/// the fuzzer can't see, such as a lookup in a hash table of keywords or a comparison done by a library that is not
/// instrumented, often compare the input with one of them.
/// </summary>
internal static class LiteralExtractor
{
    /// <summary>Longer literals are messages, not tokens of the input format.</summary>
    public const int MaxLiteralLength = 32;

    /// <summary>The literals with a space longer than this are messages (exceptions, logs).</summary>
    private const int MaxLengthWithSpace = 16;

    /// <summary>Returns the literals of the assembly, encoded in UTF-8 (<see cref="LosslessUtf8Encoding"/>). Returns nothing for a file without metadata.</summary>
    public static List<byte[]> Extract(string assemblyPath)
    {
        var result = new List<byte[]>();
        using var stream = File.OpenRead(assemblyPath);
        using var peReader = new PEReader(stream);
        if (!peReader.HasMetadata)
            return result;

        var reader = peReader.GetMetadataReader();
        AddUserStrings(reader, result);
        AddStaticData(peReader, reader, result);
        return result;
    }

    private static void AddUserStrings(MetadataReader reader, List<byte[]> result)
    {
        // The #US heap starts with an empty entry
        if (reader.GetHeapSize(HeapIndex.UserString) <= 1)
            return;

        for (var handle = MetadataTokens.UserStringHandle(1); !handle.IsNil; handle = reader.GetNextHandle(handle))
        {
            var value = reader.GetUserString(handle);
            if (IsToken(value))
            {
                // An unpaired surrogate is encoded like LosslessUtf8Encoding decodes it: UTF-8 would replace it by U+FFFD
                result.Add(LosslessUtf8Encoding.Instance.GetBytes(value));
            }
        }
    }

    /// <summary>
    /// The UTF-8 literals: the C# compiler stores them as fields with initial data (<c>&lt;PrivateImplementationDetails&gt;</c>),
    /// typed by their size (<c>int</c> for 4 bytes, a struct with an explicit size otherwise), with a NUL after the
    /// text. Array initializers use the same storage: only the printable data is kept.
    /// </summary>
    private static void AddStaticData(PEReader peReader, MetadataReader reader, List<byte[]> result)
    {
        foreach (var handle in reader.FieldDefinitions)
        {
            var field = reader.GetFieldDefinition(handle);
            if (!field.Attributes.HasFlag(FieldAttributes.HasFieldRVA))
                continue;

            var size = GetFieldSize(reader, field);
            if (size is < 2 or > MaxLiteralLength)
                continue;

            var rva = field.GetRelativeVirtualAddress();
            var data = peReader.GetSectionData(rva);
            if (data.Length < size)
                continue;

            // A UTF-8 literal is followed by a NUL, not part of the span
            var bytes = data.GetContent(0, size).AsSpan();
            if (bytes[^1] == 0)
                bytes = bytes[..^1];

            if (bytes.Length > 0 && IsPrintableAscii(bytes))
            {
                result.Add(bytes.ToArray());
            }
        }
    }

    private static int GetFieldSize(MetadataReader reader, FieldDefinition field)
    {
        var blob = reader.GetBlobReader(field.Signature);
        if (blob.ReadSignatureHeader().Kind != SignatureKind.Field)
            return 0;

        var typeCode = blob.ReadSignatureTypeCode();
        switch (typeCode)
        {
            case SignatureTypeCode.Byte or SignatureTypeCode.SByte or SignatureTypeCode.Boolean:
                return 1;
            case SignatureTypeCode.Int16 or SignatureTypeCode.UInt16 or SignatureTypeCode.Char:
                return 2;
            case SignatureTypeCode.Int32 or SignatureTypeCode.UInt32 or SignatureTypeCode.Single:
                return 4;
            case SignatureTypeCode.Int64 or SignatureTypeCode.UInt64 or SignatureTypeCode.Double:
                return 8;
            case SignatureTypeCode.TypeHandle:
                var type = blob.ReadTypeHandle();
                if (type.Kind != HandleKind.TypeDefinition)
                    return 0;

                return reader.GetTypeDefinition((TypeDefinitionHandle)type).GetLayout().Size;
            default:
                return 0;
        }
    }

    /// <summary>Whether a string literal looks like a token of an input format (keyword, separator, magic value), not a message.</summary>
    internal static bool IsToken(string value)
    {
        if (value.Length == 0 || Encoding.UTF8.GetByteCount(value) > MaxLiteralLength)
            return false;

        var hasSpace = false;
        foreach (var c in value)
        {
            if (char.IsControl(c) && c is not ('\t' or '\r' or '\n'))
                return false;

            if (c == ' ')
                hasSpace = true;
        }

        return !hasSpace || value.Length <= MaxLengthWithSpace;
    }

    private static bool IsPrintableAscii(ReadOnlySpan<byte> data)
    {
        foreach (var b in data)
        {
            if (b is (< 0x20 or > 0x7E) and not ((byte)'\t' or (byte)'\r' or (byte)'\n'))
                return false;
        }

        return true;
    }
}
