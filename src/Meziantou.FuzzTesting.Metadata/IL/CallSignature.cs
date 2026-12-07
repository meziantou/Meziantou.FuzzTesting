using System.Reflection.Metadata;

namespace Meziantou.FuzzTesting.Metadata.IL;

/// <summary>What a call site does to the evaluation stack.</summary>
public readonly record struct CallSignature(int ParameterCount, bool HasImplicitThis, bool ReturnsValue)
{
    /// <summary>Decodes a MethodDefSig, MethodRefSig or StandAloneMethodSig.</summary>
    public static CallSignature Decode(BlobReader reader)
    {
        var header = reader.ReadSignatureHeader();
        if (header.Kind is not (SignatureKind.Method or SignatureKind.Property))
            throw new BadImageFormatException($"Expected a method signature, got {header.Kind}");

        if (header.IsGeneric)
        {
            reader.ReadCompressedInteger();
        }

        var count = reader.ReadCompressedInteger();
        var returnsValue = true;
        while (true)
        {
            var typeCode = reader.ReadByte();
            if (typeCode is 0x1F or 0x20) // CMOD_REQD, CMOD_OPT
            {
                reader.ReadCompressedInteger();
                continue;
            }

            if (typeCode == 0x01) // VOID
            {
                returnsValue = false;
            }

            break;
        }

        return new CallSignature(count, header.IsInstance && !header.HasExplicitThis, returnsValue);
    }

    public static CallSignature Decode(byte[] signature)
    {
        unsafe
        {
            fixed (byte* pointer = signature)
            {
                return Decode(new BlobReader(pointer, signature.Length));
            }
        }
    }
}
