using System.Formats.Asn1;
using System.Formats.Cbor;
using Acornima;
using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;
using HtmlAgilityPack;
using Markdig;
using MessagePack;
using Meziantou.FuzzTesting;
using NuGet.Versioning;
using Tomlyn.Parsing;
using YamlDotNet.RepresentationModel;

namespace FuzzBench.Targets;

/// <summary>
/// Coverage targets: parsers of NuGet packages, run with <c>--include</c> so the package is instrumented. The benchmark
/// measures the coverage reached in a fixed number of executions. Every exception is caught: a bug of the library must
/// not stop the measurement.
/// </summary>
public static class LibraryTargets
{
    private static readonly MarkdownPipeline MarkdownPipeline = new MarkdownPipelineBuilder().UseAdvancedExtensions().Build();

    [FuzzTarget(MaxLength = 4096)]
    public static void Yaml(FuzzInput input)
    {
        try
        {
            var stream = new YamlStream();
            stream.Load(new StringReader(input.ReadRemainingString()));
        }
        catch (Exception)
        {
        }
    }

    [FuzzTarget(MaxLength = 4096)]
    public static void Toml(FuzzInput input)
    {
        try
        {
            _ = SyntaxParser.Parse(input.ReadRemainingString(), "input.toml", validate: true);
        }
        catch (Exception)
        {
        }
    }

    [FuzzTarget(MaxLength = 4096)]
    public static void Markdown(FuzzInput input)
    {
        try
        {
            _ = Markdig.Markdown.ToHtml(input.ReadRemainingString(), MarkdownPipeline);
        }
        catch (Exception)
        {
        }
    }

    [FuzzTarget(MaxLength = 4096)]
    public static void Html(FuzzInput input)
    {
        try
        {
            var document = new HtmlDocument();
            document.LoadHtml(input.ReadRemainingString());
            _ = document.DocumentNode.OuterHtml;
        }
        catch (Exception)
        {
        }
    }

    [FuzzTarget(MaxLength = 4096)]
    public static void Json(FuzzInput input)
    {
        try
        {
            _ = Newtonsoft.Json.Linq.JToken.Parse(input.ReadRemainingString());
        }
        catch (Exception)
        {
        }
    }

    [FuzzTarget(MaxLength = 4096)]
    public static void JavaScript(FuzzInput input)
    {
        try
        {
            _ = new Parser().ParseScript(input.ReadRemainingString());
        }
        catch (Exception)
        {
        }
    }

    [FuzzTarget(MaxLength = 256)]
    public static void NuGetVersionRange(FuzzInput input)
    {
        try
        {
            var text = input.ReadRemainingString();
            if (VersionRange.TryParse(text, out var range))
            {
                _ = range.ToNormalizedString();
                _ = range.Satisfies(new NuGetVersion(1, 2, 3, "beta.1"));
            }

            if (NuGetVersion.TryParse(text, out var version))
                _ = version.ToFullString();
        }
        catch (Exception)
        {
        }
    }

    // Binary formats: lengths, offsets and tags read from the input (input-to-state, the solver and concolic execution)

    /// <summary>Protocol Buffers: a <c>Struct</c> (maps of values, recursively), then its JSON form.</summary>
    [FuzzTarget(MaxLength = 1024)]
    public static void Protobuf(ReadOnlySpan<byte> data)
    {
        try
        {
            var value = Struct.Parser.ParseFrom(data);
            _ = JsonFormatter.Default.Format(value);
        }
        catch (Exception)
        {
        }
    }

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

    /// <summary>CBOR, every value read with its type (System.Formats.Cbor).</summary>
    [FuzzTarget(MaxLength = 1024)]
    public static void Cbor(ReadOnlySpan<byte> data)
    {
        try
        {
            var reader = new CborReader(data.ToArray(), CborConformanceMode.Lax, allowMultipleRootLevelValues: true);
            for (var steps = 0; steps < 10_000; steps++)
            {
                switch (reader.PeekState())
                {
                    case CborReaderState.Finished: return;
                    case CborReaderState.StartArray: _ = reader.ReadStartArray(); break;
                    case CborReaderState.EndArray: reader.ReadEndArray(); break;
                    case CborReaderState.StartMap: _ = reader.ReadStartMap(); break;
                    case CborReaderState.EndMap: reader.ReadEndMap(); break;
                    case CborReaderState.UnsignedInteger: _ = reader.ReadUInt64(); break;
                    case CborReaderState.NegativeInteger: _ = reader.ReadCborNegativeIntegerRepresentation(); break;
                    case CborReaderState.ByteString: _ = reader.ReadByteString(); break;
                    case CborReaderState.TextString: _ = reader.ReadTextString(); break;
                    case CborReaderState.StartIndefiniteLengthByteString: reader.ReadStartIndefiniteLengthByteString(); break;
                    case CborReaderState.EndIndefiniteLengthByteString: reader.ReadEndIndefiniteLengthByteString(); break;
                    case CborReaderState.StartIndefiniteLengthTextString: reader.ReadStartIndefiniteLengthTextString(); break;
                    case CborReaderState.EndIndefiniteLengthTextString: reader.ReadEndIndefiniteLengthTextString(); break;
                    case CborReaderState.Tag:
                        var tag = reader.PeekTag();
                        if (tag == CborTag.DateTimeString)
                            _ = reader.ReadDateTimeOffset();
                        else if (tag is CborTag.UnsignedBigNum or CborTag.NegativeBigNum)
                            _ = reader.ReadBigInteger();
                        else if (tag == CborTag.DecimalFraction)
                            _ = reader.ReadDecimal();
                        else
                            _ = reader.ReadTag();
                        break;
                    case CborReaderState.HalfPrecisionFloat: _ = reader.ReadHalf(); break;
                    case CborReaderState.SinglePrecisionFloat: _ = reader.ReadSingle(); break;
                    case CborReaderState.DoublePrecisionFloat: _ = reader.ReadDouble(); break;
                    case CborReaderState.Null or CborReaderState.Undefined or CborReaderState.SimpleValue: _ = reader.ReadSimpleValue(); break;
                    case CborReaderState.Boolean: _ = reader.ReadBoolean(); break;
                    default: reader.SkipValue(); break;
                }
            }
        }
        catch (Exception)
        {
        }
    }

    private static readonly MessagePackSerializerOptions MessagePackOptions = MessagePackSerializerOptions.Standard.WithSecurity(MessagePackSecurity.UntrustedData);

    /// <summary>MessagePack, deserialized to dictionaries, arrays and primitive values.</summary>
    [FuzzTarget(MaxLength = 1024)]
    public static void MessagePack(ReadOnlySpan<byte> data)
    {
        try
        {
            _ = MessagePackSerializer.Deserialize<object>(data.ToArray(), MessagePackOptions);
        }
        catch (Exception)
        {
        }
    }
}
