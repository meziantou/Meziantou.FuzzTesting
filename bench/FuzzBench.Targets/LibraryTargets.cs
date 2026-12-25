using System.Collections.Immutable;
using System.Data;
using System.Formats.Asn1;
using System.Formats.Tar;
using System.Globalization;
using System.IO.Compression;
using System.Net.Mail;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Text.Json;
using System.Text.RegularExpressions;
using Meziantou.FuzzTesting;

namespace FuzzBench.Targets;

/// <summary>
/// Coverage targets: parsers of the shared framework, run with <c>--include</c> so the framework copy of the assembly is
/// instrumented and loaded instead. The benchmark measures the coverage reached in a fixed number of executions. Every
/// exception is caught: a bug of the library must not stop the measurement.
/// </summary>
/// <remarks>
/// No NuGet package: a vulnerability published for a parser (NU1903) would break the build of the repository. The assemblies
/// <c>System.Private.*</c> (XML, URI) are never instrumented, so they can't be used here.
/// </remarks>
public static class LibraryTargets
{
    // Text formats

    /// <summary>JSON, with the comments and the trailing commas (System.Text.Json).</summary>
    [FuzzTarget(MaxLength = 4096)]
    public static void Json(FuzzInput input)
    {
        try
        {
            using var document = JsonDocument.Parse(input.ReadRemainingString(), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            _ = JsonSerializer.Serialize(document.RootElement);
        }
        catch (Exception)
        {
        }
    }

    /// <summary>The pattern of a regular expression: parsed, optimized and compiled for the interpreter, but not matched (the backtracking would dominate the time).</summary>
    [FuzzTarget(MaxLength = 1024)]
    public static void RegexPattern(FuzzInput input)
    {
        try
        {
            _ = new Regex(input.ReadRemainingString(), RegexOptions.CultureInvariant, Regex.InfiniteMatchTimeout);
        }
        catch (Exception)
        {
        }
    }

    /// <summary>The expression language of <see cref="DataTable"/>: operators, functions, literals and columns (System.Data.Common).</summary>
    [FuzzTarget(MaxLength = 1024)]
    public static void DataExpression(FuzzInput input)
    {
        try
        {
            using var table = new DataTable { Locale = CultureInfo.InvariantCulture };
            table.Columns.Add("Id", typeof(int));
            table.Columns.Add("Name", typeof(string));
            table.Rows.Add(1, "a");
            _ = table.Select(input.ReadRemainingString());
        }
        catch (Exception)
        {
        }
    }

    /// <summary>The headers of an HTTP response, a header per line, then their typed values (System.Net.Http).</summary>
    [FuzzTarget(MaxLength = 4096)]
    public static void HttpHeaders(FuzzInput input)
    {
        try
        {
            using var response = new HttpResponseMessage { Content = new ByteArrayContent([]) };
            foreach (var line in input.ReadRemainingString().Split('\n'))
            {
                var separator = line.IndexOf(':', StringComparison.Ordinal);
                if (separator <= 0)
                    continue;

                var name = line[..separator];
                var value = line[(separator + 1)..];
                if (!response.Headers.TryAddWithoutValidation(name, value))
                    _ = response.Content.Headers.TryAddWithoutValidation(name, value);
            }

            // Enumerating the headers parses their values
            _ = response.Headers.Count() + response.Content.Headers.Count();
            _ = response.ToString();
        }
        catch (Exception)
        {
        }
    }

    /// <summary>A list of mail addresses, with display names, comments and quoted strings (System.Net.Mail).</summary>
    [FuzzTarget(MaxLength = 1024)]
    public static void MailAddresses(FuzzInput input)
    {
        try
        {
            var addresses = new MailAddressCollection();
            addresses.Add(input.ReadRemainingString());
            _ = addresses.ToString();
        }
        catch (Exception)
        {
        }
    }

    /// <summary>An assembly-qualified type name: generic arguments, arrays, pointers and nested types (System.Reflection.Metadata).</summary>
    [FuzzTarget(MaxLength = 1024)]
    public static void ReflectionTypeName(FuzzInput input)
    {
        try
        {
            if (TypeName.TryParse(input.ReadRemainingString(), out var name))
                _ = name.AssemblyQualifiedName;
        }
        catch (Exception)
        {
        }
    }

    // Binary formats: lengths, offsets and tags read from the input (input-to-state, the solver and concolic execution)

    /// <summary>
    /// ASN.1 BER, every value read with its tag (System.Formats.Asn1). The assembly comes from the shared framework: with
    /// <c>--include System.Formats.Asn1</c>, the framework copy is instrumented and loaded instead.
    /// </summary>
    [FuzzTarget(MaxLength = 1024)]
    [FuzzSeed(0x30, 0x13, 0x02, 0x01, 0x05, 0x06, 0x03, 0x2A, 0x03, 0x04, 0x0C, 0x03, 0x61, 0x62, 0x63, 0xA0, 0x04, 0x01, 0x01, 0xFF, 0x05, 0x00)]
    public static void Asn1(ReadOnlySpan<byte> data)
    {
        try
        {
            ReadAsn1(new AsnReader(data.ToArray(), AsnEncodingRules.BER), depth: 0);
        }
        catch (Exception)
        {
        }
    }

    private static void ReadAsn1(AsnReader reader, int depth)
    {
        while (reader.HasData)
        {
            var tag = reader.PeekTag();
            if (tag.TagClass != TagClass.Universal)
            {
                if (tag.IsConstructed && depth < 16)
                {
                    ReadAsn1(reader.ReadSequence(tag), depth + 1);
                }
                else
                {
                    _ = reader.ReadEncodedValue();
                }

                continue;
            }

            switch ((UniversalTagNumber)tag.TagValue)
            {
                case UniversalTagNumber.Sequence when depth < 16: ReadAsn1(reader.ReadSequence(), depth + 1); break;
                case UniversalTagNumber.Set when depth < 16: ReadAsn1(reader.ReadSetOf(skipSortOrderValidation: true), depth + 1); break;
                case UniversalTagNumber.Boolean: _ = reader.ReadBoolean(); break;
                case UniversalTagNumber.Integer: _ = reader.ReadInteger(); break;
                case UniversalTagNumber.Enumerated: _ = reader.ReadEnumeratedBytes(); break;
                case UniversalTagNumber.BitString: _ = reader.ReadBitString(out _); break;
                case UniversalTagNumber.OctetString: _ = reader.ReadOctetString(); break;
                case UniversalTagNumber.Null: reader.ReadNull(); break;
                case UniversalTagNumber.ObjectIdentifier: _ = reader.ReadObjectIdentifier(); break;
                case UniversalTagNumber.UtcTime: _ = reader.ReadUtcTime(); break;
                case UniversalTagNumber.GeneralizedTime: _ = reader.ReadGeneralizedTime(); break;
                case UniversalTagNumber.UTF8String or UniversalTagNumber.PrintableString or UniversalTagNumber.IA5String or UniversalTagNumber.BMPString
                    or UniversalTagNumber.T61String or UniversalTagNumber.VisibleString or UniversalTagNumber.NumericString or UniversalTagNumber.UniversalString:
                    _ = reader.ReadCharacterString((UniversalTagNumber)tag.TagValue);
                    break;
                default: _ = reader.ReadEncodedValue(); break;
            }
        }
    }

    /// <summary>ECMA-335 metadata: a header, streams at offsets, then tables of rows with indexes in the other streams (System.Reflection.Metadata).</summary>
    [FuzzTarget(MaxLength = 1024)]
    [FuzzSeedSource(nameof(GetEcmaMetadataSeeds))]
    public static void EcmaMetadata(ReadOnlySpan<byte> data)
    {
        try
        {
            using var provider = MetadataReaderProvider.FromMetadataImage(ImmutableArray.Create(data));
            var reader = provider.GetMetadataReader();
            foreach (var handle in reader.TypeDefinitions)
            {
                var type = reader.GetTypeDefinition(handle);
                _ = reader.GetString(type.Namespace);
                _ = reader.GetString(type.Name);
                foreach (var methodHandle in type.GetMethods())
                {
                    var method = reader.GetMethodDefinition(methodHandle);
                    _ = reader.GetString(method.Name);
                    _ = reader.GetBlobReader(method.Signature).ReadSignatureHeader();
                }
            }

            foreach (var handle in reader.MemberReferences)
                _ = reader.GetString(reader.GetMemberReference(handle).Name);

            foreach (var handle in reader.CustomAttributes)
                _ = reader.GetBlobBytes(reader.GetCustomAttribute(handle).Value);
        }
        catch (Exception)
        {
        }
    }

    /// <summary>A ZIP archive: a central directory found from the end of the input, and entries at offsets (System.IO.Compression).</summary>
    [FuzzTarget(MaxLength = 1024)]
    [FuzzSeedSource(nameof(GetZipSeeds))]
    public static void Zip(ReadOnlySpan<byte> data)
    {
        try
        {
            using var archive = new ZipArchive(new MemoryStream(data.ToArray()), ZipArchiveMode.Read);
            Span<byte> buffer = stackalloc byte[256];
            foreach (var entry in archive.Entries)
            {
                _ = entry.LastWriteTime;
                using var content = entry.Open();
                _ = content.Read(buffer);
            }
        }
        catch (Exception)
        {
        }
    }

    /// <summary>A TAR archive: blocks of 512 bytes, numbers in octal, and the extended attributes of PAX and GNU (System.Formats.Tar).</summary>
    [FuzzTarget(MaxLength = 4096)]
    [FuzzSeedSource(nameof(GetTarSeeds))]
    public static void Tar(ReadOnlySpan<byte> data)
    {
        try
        {
            using var reader = new TarReader(new MemoryStream(data.ToArray()));
            while (reader.GetNextEntry() is { } entry)
                _ = entry.ToString();
        }
        catch (Exception)
        {
        }
    }

    // Without a valid seed, most runs of these formats never get past the header, and the others do by luck: the
    // coverage would measure the luck. The seeds have fixed dates and identifiers, so every run starts from the same inputs.
    private static readonly DateTimeOffset SeedDate = new(2020, 1, 2, 3, 4, 6, TimeSpan.Zero);

    private static IEnumerable<byte[]> GetEcmaMetadataSeeds()
    {
        var metadata = new MetadataBuilder();
        metadata.AddModule(0, metadata.GetOrAddString("m"), metadata.GetOrAddGuid(new Guid(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11)), default, default);
        var signature = metadata.GetOrAddBlob((byte[])[0x00, 0x00, 0x01]); // static void M()
        var method = metadata.AddMethodDefinition(MethodAttributes.Public | MethodAttributes.Static, MethodImplAttributes.IL, metadata.GetOrAddString("M"), signature, bodyOffset: -1, parameterList: MetadataTokens.ParameterHandle(1));
        var type = metadata.AddTypeDefinition(TypeAttributes.Public, metadata.GetOrAddString("N"), metadata.GetOrAddString("C"), baseType: default, fieldList: MetadataTokens.FieldDefinitionHandle(1), methodList: method);
        var constructor = metadata.AddMemberReference(type, metadata.GetOrAddString(".ctor"), signature);
        metadata.AddCustomAttribute(type, constructor, metadata.GetOrAddBlob((byte[])[0x01, 0x00, 0x00, 0x00]));

        var image = new BlobBuilder();
        new MetadataRootBuilder(metadata).Serialize(image, methodBodyStreamRva: 0, mappedFieldDataStreamRva: 0);
        yield return image.ToArray();
    }

    private static IEnumerable<byte[]> GetZipSeeds()
    {
        var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry("a.txt", CompressionLevel.NoCompression);
            entry.LastWriteTime = SeedDate;
            using var content = entry.Open();
            content.Write("abc"u8);
        }

        yield return stream.ToArray();
    }

    private static IEnumerable<byte[]> GetTarSeeds()
    {
        var stream = new MemoryStream();
        using (var writer = new TarWriter(stream, TarEntryFormat.Ustar, leaveOpen: true))
        {
            writer.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, "a.txt") { ModificationTime = SeedDate, DataStream = new MemoryStream("abc"u8.ToArray()) });
        }

        yield return stream.ToArray();
    }
}
