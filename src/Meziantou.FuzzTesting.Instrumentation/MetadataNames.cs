using System.Collections.Immutable;
using System.Globalization;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;

namespace Meziantou.FuzzTesting.Instrumentation;

/// <summary>A method referenced by a call: MethodDef, MemberRef or MethodSpec (then <see cref="Instantiation"/> is set).</summary>
internal readonly record struct CalledMethod(EntityHandle DeclaringType, string Name, BlobHandle Signature, BlobHandle Instantiation)
{
    public static CalledMethod? Get(MetadataReader reader, EntityHandle handle)
    {
        switch (handle.Kind)
        {
            case HandleKind.MethodDefinition:
                var definition = reader.GetMethodDefinition((MethodDefinitionHandle)handle);
                return new CalledMethod(definition.GetDeclaringType(), reader.GetString(definition.Name), definition.Signature, default);

            case HandleKind.MemberReference:
                var reference = reader.GetMemberReference((MemberReferenceHandle)handle);
                if (reference.GetKind() != MemberReferenceKind.Method)
                    return null;

                var parent = reference.Parent;
                if (parent.Kind == HandleKind.MethodDefinition)
                {
                    // vararg call site: the parent is the definition
                    parent = reader.GetMethodDefinition((MethodDefinitionHandle)parent).GetDeclaringType();
                }

                return new CalledMethod(parent, reader.GetString(reference.Name), reference.Signature, default);

            case HandleKind.MethodSpecification:
                var specification = reader.GetMethodSpecification((MethodSpecificationHandle)handle);
                var method = Get(reader, specification.Method);
                return method is null ? null : method.Value with { Instantiation = specification.Signature };

            default:
                return null;
        }
    }

    public MethodSignature<T> DecodeSignature<T>(MetadataReader reader, ISignatureTypeProvider<T, object?> provider)
    {
        var blob = reader.GetBlobReader(Signature);
        return new SignatureDecoder<T, object?>(provider, reader, genericContext: null).DecodeMethodSignature(ref blob);
    }

    public ImmutableArray<T> DecodeInstantiation<T>(MetadataReader reader, ISignatureTypeProvider<T, object?> provider)
    {
        if (Instantiation.IsNil)
            return [];

        var blob = reader.GetBlobReader(Instantiation);
        return new SignatureDecoder<T, object?>(provider, reader, genericContext: null).DecodeMethodSpecificationSignature(ref blob);
    }
}

/// <summary>Names of the generic parameters in scope, to name <c>!0</c> and <c>!!0</c> as they are declared.</summary>
internal sealed record GenericParameterNames(string[] Type, string[] Method)
{
    public static GenericParameterNames Create(MetadataReader reader, MethodDefinition method)
    {
        return new GenericParameterNames(
            GetNames(reader, reader.GetTypeDefinition(method.GetDeclaringType()).GetGenericParameters()),
            GetNames(reader, method.GetGenericParameters()));

        static string[] GetNames(MetadataReader reader, GenericParameterHandleCollection parameters)
            => parameters.Select(parameter => reader.GetString(reader.GetGenericParameter(parameter).Name)).ToArray();
    }
}

/// <summary>Names of types as Mono.Cecil formats them (<c>Namespace.Outer/Inner</c>, <c>System.ReadOnlySpan`1&lt;System.Byte&gt;</c>).</summary>
/// <remarks>
/// Without <see cref="GenericParameterNames"/> as generic context, generic parameters are normalized to <c>T</c>.
/// With it, they have their declared names (<c>!0</c> or <c>!!0</c> when out of scope), as Mono.Cecil names them in the context of a method.
/// </remarks>
internal sealed class TypeNameProvider : ISignatureTypeProvider<string, object?>
{
    public static TypeNameProvider Instance { get; } = new();

    public static string GetFullName(MetadataReader reader, EntityHandle handle, GenericParameterNames? genericContext = null)
    {
        switch (handle.Kind)
        {
            case HandleKind.TypeDefinition:
                {
                    var definition = reader.GetTypeDefinition((TypeDefinitionHandle)handle);
                    var declaring = definition.GetDeclaringType();
                    if (!declaring.IsNil)
                        return GetFullName(reader, declaring) + "/" + reader.GetString(definition.Name);

                    return Combine(reader.GetString(definition.Namespace), reader.GetString(definition.Name));
                }

            case HandleKind.TypeReference:
                {
                    var reference = reader.GetTypeReference((TypeReferenceHandle)handle);
                    if (reference.ResolutionScope.Kind == HandleKind.TypeReference)
                        return GetFullName(reader, reference.ResolutionScope) + "/" + reader.GetString(reference.Name);

                    return Combine(reader.GetString(reference.Namespace), reader.GetString(reference.Name));
                }

            case HandleKind.TypeSpecification:
                return reader.GetTypeSpecification((TypeSpecificationHandle)handle).DecodeSignature(Instance, genericContext);

            default:
                return "<Module>";
        }

        static string Combine(string ns, string name) => ns.Length == 0 ? name : ns + "." + name;
    }

    public string GetPrimitiveType(PrimitiveTypeCode typeCode) => "System." + typeCode;

    public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) => GetFullName(reader, handle);

    public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) => GetFullName(reader, handle);

    public string GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind) => GetFullName(reader, handle, genericContext as GenericParameterNames);

    public string GetSZArrayType(string elementType) => elementType + "[]";

    public string GetArrayType(string elementType, ArrayShape shape)
    {
        // Dimensions as Mono.Cecil formats them: "lower...upper" when a bound is known (int[,] is int[0...,0...])
        var dimensions = new string[shape.Rank];
        for (var i = 0; i < shape.Rank; i++)
        {
            int? lower = i < shape.LowerBounds.Length ? shape.LowerBounds[i] : null;
            int? upper = i < shape.Sizes.Length ? lower + shape.Sizes[i] - 1 : null;
            dimensions[i] = lower is null && upper is null ? "" : lower + "..." + upper;
        }

        return elementType + "[" + string.Join(",", dimensions) + "]";
    }

    public string GetByReferenceType(string elementType) => elementType + "&";

    public string GetPointerType(string elementType) => elementType + "*";

    public string GetPinnedType(string elementType) => elementType;

    public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired) => unmodifiedType + (isRequired ? " modreq(" : " modopt(") + modifier + ")";

    public string GetGenericInstantiation(string genericType, ImmutableArray<string> typeArguments) => genericType + "<" + string.Join(",", typeArguments) + ">";

    public string GetGenericMethodParameter(object? genericContext, int index) => GetGenericParameter(genericContext, index, isMethod: true);

    public string GetGenericTypeParameter(object? genericContext, int index) => GetGenericParameter(genericContext, index, isMethod: false);

    private static string GetGenericParameter(object? genericContext, int index, bool isMethod)
    {
        // Without context, generic parameters are normalized: only the shape of the signatures matters
        if (genericContext is not GenericParameterNames names)
            return "T";

        var scope = isMethod ? names.Method : names.Type;
        return index < scope.Length ? scope[index] : (isMethod ? "!!" : "!") + index.ToString(CultureInfo.InvariantCulture);
    }

    public string GetFunctionPointerType(MethodSignature<string> signature) => "method " + signature.ReturnType + " *(" + string.Join(",", signature.ParameterTypes) + ")";
}

/// <summary>Writes signature blobs.</summary>
internal static class SignatureBlob
{
    public const byte ElementVoid = 0x01;
    public const byte ElementBoolean = 0x02;
    public const byte ElementInt32 = 0x08;
    public const byte ElementInt64 = 0x0A;
    public const byte ElementDouble = 0x0D;
    public const byte ElementString = 0x0E;
    public const byte ElementIntPtr = 0x18;
    public const byte ElementObject = 0x1C;
    public const byte ElementByReference = 0x10;

    /// <summary>MethodRefSig of a static (or instance) method whose return and parameter types are primitive element types.</summary>
    public static BlobBuilder Method(bool isInstance, byte returnType, params byte[] parameterTypes)
    {
        var builder = new BlobBuilder();
        builder.WriteByte(isInstance ? (byte)0x20 : (byte)0x00);
        builder.WriteCompressedInteger(parameterTypes.Length);
        builder.WriteByte(returnType);
        foreach (var parameterType in parameterTypes)
        {
            builder.WriteByte(parameterType);
        }

        return builder;
    }

    /// <summary>
    /// Copies one type (with its custom modifiers) from a signature, replacing <c>!!0</c> with <paramref name="methodParameter0"/>
    /// when it is set, and the generic parameters of the type (<c>!n</c>) with those of the method (<c>!!n</c>) when
    /// <paramref name="typeParametersAsMethod"/> is set.
    /// </summary>
    public static void CopyType(ref BlobReader reader, BlobBuilder builder, byte[]? methodParameter0, bool typeParametersAsMethod = false)
    {
        var code = reader.ReadByte();
        switch (code)
        {
            case 0x1F or 0x20: // CMOD_REQD, CMOD_OPT
                builder.WriteByte(code);
                builder.WriteCompressedInteger(reader.ReadCompressedInteger());
                CopyType(ref reader, builder, methodParameter0, typeParametersAsMethod);
                break;

            case 0x0F or 0x10 or 0x1D or 0x45: // PTR, BYREF, SZARRAY, PINNED
                builder.WriteByte(code);
                CopyType(ref reader, builder, methodParameter0, typeParametersAsMethod);
                break;

            case 0x13 when typeParametersAsMethod: // VAR → MVAR
                builder.WriteByte(0x1E);
                builder.WriteCompressedInteger(reader.ReadCompressedInteger());
                break;

            case 0x11 or 0x12 or 0x13: // VALUETYPE, CLASS, VAR
                builder.WriteByte(code);
                builder.WriteCompressedInteger(reader.ReadCompressedInteger());
                break;

            case 0x1E: // MVAR
                var index = reader.ReadCompressedInteger();
                if (index == 0 && methodParameter0 is not null)
                {
                    builder.WriteBytes(methodParameter0);
                }
                else
                {
                    builder.WriteByte(code);
                    builder.WriteCompressedInteger(index);
                }

                break;

            case 0x14: // ARRAY
                builder.WriteByte(code);
                CopyType(ref reader, builder, methodParameter0, typeParametersAsMethod);
                builder.WriteCompressedInteger(reader.ReadCompressedInteger()); // rank
                var sizes = reader.ReadCompressedInteger();
                builder.WriteCompressedInteger(sizes);
                for (var i = 0; i < sizes; i++)
                {
                    builder.WriteCompressedInteger(reader.ReadCompressedInteger());
                }

                var lowerBounds = reader.ReadCompressedInteger();
                builder.WriteCompressedInteger(lowerBounds);
                for (var i = 0; i < lowerBounds; i++)
                {
                    builder.WriteCompressedSignedInteger(reader.ReadCompressedSignedInteger());
                }

                break;

            case 0x15: // GENERICINST
                builder.WriteByte(code);
                builder.WriteByte(reader.ReadByte()); // CLASS or VALUETYPE
                builder.WriteCompressedInteger(reader.ReadCompressedInteger());
                var count = reader.ReadCompressedInteger();
                builder.WriteCompressedInteger(count);
                for (var i = 0; i < count; i++)
                {
                    CopyType(ref reader, builder, methodParameter0, typeParametersAsMethod);
                }

                break;

            case 0x1B: // FNPTR
                builder.WriteByte(code);
                CopyMethodSignature(ref reader, builder, methodParameter0);
                break;

            default: // primitive types, TYPEDBYREF
                builder.WriteByte(code);
                break;
        }
    }

    private static void CopyMethodSignature(ref BlobReader reader, BlobBuilder builder, byte[]? methodParameter0)
    {
        var header = reader.ReadByte();
        builder.WriteByte(header);
        if ((header & 0x10) != 0)
        {
            builder.WriteCompressedInteger(reader.ReadCompressedInteger());
        }

        var count = reader.ReadCompressedInteger();
        builder.WriteCompressedInteger(count);
        CopyType(ref reader, builder, methodParameter0);
        for (var i = 0; i < count; i++)
        {
            if (reader.RemainingBytes > 0 && reader.PeekByte() == 0x41) // SENTINEL
            {
                builder.WriteByte(reader.ReadByte());
            }

            CopyType(ref reader, builder, methodParameter0);
        }
    }

    private static byte PeekByte(this BlobReader reader) => reader.ReadByte();

    /// <summary>The first type argument of a MethodSpec instantiation blob.</summary>
    public static byte[] GetFirstTypeArgument(MetadataReader reader, BlobHandle instantiation)
    {
        var blob = reader.GetBlobReader(instantiation);
        if (blob.ReadByte() != 0x0A || blob.ReadCompressedInteger() < 1)
            throw new BadImageFormatException("Invalid MethodSpec signature");

        var builder = new BlobBuilder();
        CopyType(ref blob, builder, methodParameter0: null);
        return builder.ToArray();
    }

    /// <summary>Writes a TypeDefOrRefOrSpec as a signature type (<c>CLASS</c>/<c>VALUETYPE</c> token, or the TypeSpec blob).</summary>
    public static void WriteType(MetadataReader reader, BlobBuilder builder, EntityHandle type, bool isValueType)
    {
        if (type.Kind == HandleKind.TypeSpecification)
        {
            builder.WriteBytes(reader.GetBlobBytes(reader.GetTypeSpecification((TypeSpecificationHandle)type).Signature));
            return;
        }

        builder.WriteByte(isValueType ? (byte)0x11 : (byte)0x12);
        builder.WriteCompressedInteger(CodedIndex.TypeDefOrRefOrSpec(type));
    }
}
