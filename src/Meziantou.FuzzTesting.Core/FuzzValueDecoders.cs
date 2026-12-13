using System.Reflection;

namespace Meziantou.FuzzTesting.Core;

internal delegate ReadOnlySpan<byte> ReadOnlySpanDecoder(FuzzInput input);

internal delegate Span<byte> SpanDecoder(FuzzInput input);

/// <summary>Creates the delegates that decode fuzz target parameters from a <see cref="FuzzInput"/>.</summary>
internal sealed class FuzzValueDecoders
{
    private const int MaxCollectionLengthPrefix = 255;
    private const int MaxRemainingCollectionLength = 100_000;

    private readonly Dictionary<Type, object> _assemblyProviders = [];
    private readonly bool _losslessStrings;

    public FuzzValueDecoders(Assembly targetAssembly)
    {
        foreach (var attribute in targetAssembly.GetCustomAttributes<FuzzValueProviderAttribute>())
        {
            var provider = CreateProvider(attribute.ProviderType);
            foreach (var valueType in GetProvidedTypes(attribute.ProviderType))
            {
                _assemblyProviders[valueType] = provider;
            }
        }

        _losslessStrings = targetAssembly.GetCustomAttribute<LosslessStringsAttribute>()?.Enabled ?? false;
    }

    /// <summary>
    /// Returns a <c>Func&lt;FuzzInput, T&gt;</c>, a <see cref="ReadOnlySpanDecoder"/> or a <see cref="SpanDecoder"/>.
    /// </summary>
    public Delegate CreateParameterDecoder(ParameterInfo parameter, bool isLast)
    {
        var type = parameter.ParameterType;
        foreach (var attribute in parameter.GetCustomAttributes<FuzzValueProviderAttribute>())
        {
            if (!GetProvidedTypes(attribute.ProviderType).Contains(type))
                throw new FuzzTargetException($"Provider '{attribute.ProviderType}' on parameter '{parameter.Name}' must implement IFuzzValueProvider<{type}>.");

            return CreateProviderDecoder(type, CreateProvider(attribute.ProviderType));
        }

        if (type == typeof(ReadOnlySpan<byte>))
            return isLast ? new ReadOnlySpanDecoder(static input => input.ReadRemainingBytesAsSpan()) : new ReadOnlySpanDecoder(static input => input.ReadVariableLengthBytes());

        if (type == typeof(Span<byte>))
            return isLast ? new SpanDecoder(static input => input.ReadRemainingBytes()) : new SpanDecoder(static input => input.ReadVariableLengthBytes());

        var losslessStrings = parameter.GetCustomAttribute<LosslessStringsAttribute>()?.Enabled ?? _losslessStrings;
        return CreateDecoder(type, isLast, losslessStrings, $"parameter '{parameter.Name}'");
    }

    private Delegate CreateDecoder(Type type, bool isLast, bool losslessStrings, string context)
    {
        if (TryGetProvider(type, out var provider))
            return CreateProviderDecoder(type, provider);

        var builtin = CreateBuiltinDecoder(type, isLast, losslessStrings);
        if (builtin is not null)
            return builtin;

        if (type.IsEnum)
            return CreateGeneric(nameof(ReadEnum), type);

        var nullableType = Nullable.GetUnderlyingType(type);
        if (nullableType is not null)
            return CreateGeneric(nameof(ReadNullable), nullableType, CreateDecoder(nullableType, isLast: false, losslessStrings, context));

        if (type.IsSZArray)
        {
            var elementType = type.GetElementType()!;
            return CreateGeneric(nameof(ReadArray), elementType, CreateDecoder(elementType, isLast: false, losslessStrings, context), isLast);
        }

        if (type.IsGenericType)
        {
            var definition = type.GetGenericTypeDefinition();
            var elementType = type.GetGenericArguments()[0];
            if (definition == typeof(List<>) || definition == typeof(IList<>) || definition == typeof(ICollection<>))
                return CreateGeneric(nameof(ReadList), elementType, CreateDecoder(elementType, isLast: false, losslessStrings, context), isLast);

            if (definition == typeof(IReadOnlyList<>) || definition == typeof(IReadOnlyCollection<>) || definition == typeof(IEnumerable<>))
                return CreateGeneric(nameof(ReadArray), elementType, CreateDecoder(elementType, isLast: false, losslessStrings, context), isLast);
        }

        throw new FuzzTargetException($"Type '{type}' of {context} is not supported. Use [FuzzValueProvider] to provide values of this type.");
    }

    private static Delegate? CreateBuiltinDecoder(Type type, bool isLast, bool losslessStrings)
    {
        if (type == typeof(bool)) return new Func<FuzzInput, bool>(static i => i.ReadBoolean());
        if (type == typeof(byte)) return new Func<FuzzInput, byte>(static i => i.ReadByte());
        if (type == typeof(sbyte)) return new Func<FuzzInput, sbyte>(static i => i.ReadSByte());
        if (type == typeof(short)) return new Func<FuzzInput, short>(static i => i.ReadInt16());
        if (type == typeof(ushort)) return new Func<FuzzInput, ushort>(static i => i.ReadUInt16());
        if (type == typeof(int)) return new Func<FuzzInput, int>(static i => i.ReadInt32());
        if (type == typeof(uint)) return new Func<FuzzInput, uint>(static i => i.ReadUInt32());
        if (type == typeof(long)) return new Func<FuzzInput, long>(static i => i.ReadInt64());
        if (type == typeof(ulong)) return new Func<FuzzInput, ulong>(static i => i.ReadUInt64());
        if (type == typeof(nint)) return new Func<FuzzInput, nint>(static i => (nint)i.ReadInt64());
        if (type == typeof(nuint)) return new Func<FuzzInput, nuint>(static i => (nuint)i.ReadUInt64());
        if (type == typeof(Int128)) return new Func<FuzzInput, Int128>(static i => i.ReadInt128());
        if (type == typeof(UInt128)) return new Func<FuzzInput, UInt128>(static i => i.ReadUInt128());
        if (type == typeof(char)) return new Func<FuzzInput, char>(static i => i.ReadChar());
        if (type == typeof(Half)) return new Func<FuzzInput, Half>(static i => i.ReadHalf());
        if (type == typeof(float)) return new Func<FuzzInput, float>(static i => i.ReadSingle());
        if (type == typeof(double)) return new Func<FuzzInput, double>(static i => i.ReadDouble());
        if (type == typeof(decimal)) return new Func<FuzzInput, decimal>(static i => i.ReadDecimal());
        if (type == typeof(Guid)) return new Func<FuzzInput, Guid>(static i => i.ReadGuid());
        if (type == typeof(DateTime)) return new Func<FuzzInput, DateTime>(static i => i.ReadDateTime());
        if (type == typeof(DateTimeOffset)) return new Func<FuzzInput, DateTimeOffset>(static i => i.ReadDateTimeOffset());
        if (type == typeof(TimeSpan)) return new Func<FuzzInput, TimeSpan>(static i => i.ReadTimeSpan());
        if (type == typeof(DateOnly)) return new Func<FuzzInput, DateOnly>(static i => DateOnly.FromDayNumber(i.ReadInt32InRange(0, DateOnly.MaxValue.DayNumber)));
        if (type == typeof(TimeOnly)) return new Func<FuzzInput, TimeOnly>(static i => new TimeOnly(i.ReadInt64InRange(0, TimeOnly.MaxValue.Ticks)));
        if (type == typeof(string) && losslessStrings) return isLast ? new Func<FuzzInput, string>(static i => i.ReadRemainingString(LosslessUtf8Encoding.Instance)) : new Func<FuzzInput, string>(static i => i.ReadString(encoding: LosslessUtf8Encoding.Instance));
        if (type == typeof(string)) return isLast ? new Func<FuzzInput, string>(static i => i.ReadRemainingString()) : new Func<FuzzInput, string>(static i => i.ReadString());
        if (type == typeof(byte[])) return isLast ? new Func<FuzzInput, byte[]>(static i => i.ReadRemainingBytes()) : new Func<FuzzInput, byte[]>(static i => i.ReadVariableLengthBytes());
        if (type == typeof(ReadOnlyMemory<byte>)) return isLast ? new Func<FuzzInput, ReadOnlyMemory<byte>>(static i => i.ReadRemainingBytes()) : new Func<FuzzInput, ReadOnlyMemory<byte>>(static i => i.ReadVariableLengthBytes());
        if (type == typeof(Memory<byte>)) return isLast ? new Func<FuzzInput, Memory<byte>>(static i => i.ReadRemainingBytes()) : new Func<FuzzInput, Memory<byte>>(static i => i.ReadVariableLengthBytes());
        return null;
    }

    private bool TryGetProvider(Type type, out object provider)
    {
        foreach (var attribute in type.GetCustomAttributes<FuzzValueProviderAttribute>(inherit: false))
        {
            if (GetProvidedTypes(attribute.ProviderType).Contains(type))
            {
                provider = CreateProvider(attribute.ProviderType);
                return true;
            }
        }

        return _assemblyProviders.TryGetValue(type, out provider!);
    }

    private static object CreateProvider(Type providerType)
    {
        if (GetProvidedTypes(providerType).Count == 0)
            throw new FuzzTargetException($"'{providerType}' must implement IFuzzValueProvider<T>.");

        try
        {
            return Activator.CreateInstance(providerType, nonPublic: true)!;
        }
        catch (MissingMethodException ex)
        {
            throw new FuzzTargetException($"'{providerType}' must have a parameterless constructor.", ex);
        }
    }

    private static List<Type> GetProvidedTypes(Type providerType)
    {
        return providerType.GetInterfaces()
            .Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IFuzzValueProvider<>))
            .Select(i => i.GetGenericArguments()[0])
            .ToList();
    }

    private static Delegate CreateProviderDecoder(Type type, object provider) => CreateGeneric(nameof(FromProvider), type, provider);

    private static Delegate CreateGeneric(string methodName, Type typeArgument, params object[] arguments)
    {
        var method = typeof(FuzzValueDecoders).GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(typeArgument);
        if (arguments.Length == 0)
            return method.CreateDelegate(typeof(Func<,>).MakeGenericType(typeof(FuzzInput), typeArgument));

        return (Delegate)method.Invoke(obj: null, arguments)!;
    }

    private static T ReadEnum<T>(FuzzInput input) where T : struct, Enum => input.ReadEnum<T>();

    private static Func<FuzzInput, T> FromProvider<T>(object provider)
    {
        var typedProvider = (IFuzzValueProvider<T>)provider;
        return typedProvider.Read;
    }

    private static Func<FuzzInput, T?> ReadNullable<T>(Func<FuzzInput, T> decoder) where T : struct
    {
        return input => input.ReadBoolean() ? decoder(input) : null;
    }

    private static Func<FuzzInput, T[]> ReadArray<T>(Func<FuzzInput, T> decoder, bool isLast)
    {
        return input => [.. ReadItems(input, decoder, isLast)];
    }

    private static Func<FuzzInput, List<T>> ReadList<T>(Func<FuzzInput, T> decoder, bool isLast)
    {
        return input => ReadItems(input, decoder, isLast);
    }

    // The last collection takes items until the input is exhausted (easier to mutate).
    // Other collections are prefixed by their length.
    private static List<T> ReadItems<T>(FuzzInput input, Func<FuzzInput, T> decoder, bool isLast)
    {
        if (isLast)
        {
            var items = new List<T>();
            while (!input.IsEmpty && items.Count < MaxRemainingCollectionLength)
            {
                var position = input.Position;
                items.Add(decoder(input));
                if (input.Position == position)
                    break;
            }

            return items;
        }

        var count = input.ReadLength(MaxCollectionLengthPrefix);
        var result = new List<T>(count);
        for (var i = 0; i < count; i++)
        {
            result.Add(decoder(input));
        }

        return result;
    }
}
