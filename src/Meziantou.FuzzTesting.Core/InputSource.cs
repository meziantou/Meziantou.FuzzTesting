using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Meziantou.FuzzTesting.Core;

/// <summary>The member that a <see cref="FuzzSeedSourceAttribute"/> or a <see cref="FuzzDictionaryAttribute"/> of a fuzz target names.</summary>
internal sealed class InputSource
{
    private const BindingFlags StaticOrInstance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.FlattenHierarchy;

    private readonly string _description;
    private readonly Func<object?> _getValue;
    private readonly Func<object, (string? Name, byte[]? Data)> _convert;

    private InputSource(string description, string memberName, Func<object?> getValue, Func<object, (string? Name, byte[]? Data)> convert)
    {
        _description = description;
        MemberName = memberName;
        _getValue = getValue;
        _convert = convert;
    }

    public string MemberName { get; }

    public static InputSource Create(FuzzTargetDescriptor target, FuzzSeedSourceAttribute attribute)
        => Create(target, "FuzzSeedSource", attribute.MemberName, attribute.MemberType, allowNames: true);

    public static InputSource Create(FuzzTargetDescriptor target, FuzzDictionaryAttribute attribute)
        => Create(target, "FuzzDictionary", attribute.MemberName, attribute.MemberType, allowNames: false);

    /// <summary>Finds the member and checks its type. Doesn't run the code of the member.</summary>
    /// <exception cref="FuzzTargetException">The member doesn't exist, isn't static, or doesn't return inputs.</exception>
    private static InputSource Create(FuzzTargetDescriptor target, string attributeName, string? memberName, Type? memberType, bool allowNames)
    {
        var type = memberType ?? target.DeclaringType;
        var description = $"The member '{type.FullName}.{memberName}' of [{attributeName}] on fuzz target '{target.FullName}'";
        if (type.ContainsGenericParameters)
            throw new FuzzTargetException($"{description} is declared by an open generic type.");

        var members = string.IsNullOrEmpty(memberName)
            ? []
            : type.GetMember(memberName, MemberTypes.Method | MemberTypes.Property | MemberTypes.Field, StaticOrInstance);
        if (members.Length == 0)
            throw new FuzzTargetException($"{description} doesn't exist: it must be a static method without parameters, property or field.");

        // A method can have overloads with parameters
        var member = members.FirstOrDefault(m => m is not MethodInfo method || (method.GetParameters().Length == 0 && !method.ContainsGenericParameters));
        var (valueType, isStatic, getValue) = member switch
        {
            MethodInfo method => (method.ReturnType, method.IsStatic, () => Invoke(method)),
            PropertyInfo { GetMethod: { } getter } property when property.GetIndexParameters().Length == 0 => (property.PropertyType, getter.IsStatic, () => Invoke(getter)),
            FieldInfo field => (field.FieldType, field.IsStatic, () => field.GetValue(obj: null)),
            _ => ((Type?)null, false, (Func<object?>?)null),
        };
        if (valueType is null)
            throw new FuzzTargetException($"{description} must be a static method without parameters, a static property with a getter, or a static field.");

        if (!isStatic)
            throw new FuzzTargetException($"{description} must be static.");

        var convert = GetItemTypes(valueType).Select(itemType => GetConverter(itemType, allowNames)).FirstOrDefault(converter => converter is not null);
        if (convert is null)
        {
            var expected = "IEnumerable<byte[]>, IEnumerable<ReadOnlyMemory<byte>> or IEnumerable<string>" + (allowNames ? ", or pairs of a name and one of them, such as IEnumerable<(string Name, byte[] Data)>" : "");
            throw new FuzzTargetException($"{description} has the type '{valueType}', which is not supported. Use {expected}.");
        }

        return new InputSource(description, memberName!, getValue!, convert);

        static object? Invoke(MethodInfo method) => method.Invoke(obj: null, BindingFlags.DoNotWrapExceptions, binder: null, parameters: null, culture: null);
    }

    /// <summary>Runs the code of the member, and returns its items.</summary>
    /// <exception cref="FuzzTargetException">The member threw, or returned <see langword="null"/>.</exception>
    public List<(string? Name, byte[] Data)> GetItems()
    {
        try
        {
            var result = new List<(string? Name, byte[] Data)>();
            var items = (IEnumerable?)_getValue() ?? throw new FuzzTargetException($"{_description} is null.");
            foreach (var item in items)
            {
                var (name, data) = item is null ? default : _convert(item);
                if (data is null)
                    throw new FuzzTargetException($"{_description} contains null, at index {result.Count}.");

                result.Add((name, data));
            }

            return result;
        }
        catch (Exception ex) when (ex is not FuzzTargetException)
        {
            throw new FuzzTargetException($"{_description} threw: {ex}", ex);
        }
    }

    private static IEnumerable<Type> GetItemTypes(Type type)
        => type.GetInterfaces().Prepend(type).Where(t => t.IsGenericType && t.GetGenericTypeDefinition() == typeof(IEnumerable<>)).Select(t => t.GetGenericArguments()[0]);

    private static Func<object, (string? Name, byte[]? Data)>? GetConverter(Type itemType, bool allowNames)
    {
        if (allowNames && itemType.IsGenericType && itemType.GetGenericTypeDefinition() == typeof(ValueTuple<,>) && itemType.GetGenericArguments() is [var nameType, var dataType] && nameType == typeof(string) && IsData(dataType))
        {
            return static item =>
            {
                var pair = (ITuple)item;
                return ((string?)pair[0], GetData(pair[1]));
            };
        }

        return IsData(itemType) ? static item => (null, GetData(item)) : null;
    }

    private static bool IsData(Type type) => type == typeof(byte[]) || type == typeof(ReadOnlyMemory<byte>) || type == typeof(string);

    private static byte[]? GetData(object? value) => value switch
    {
        byte[] data => data,
        ReadOnlyMemory<byte> data => data.ToArray(),
        string text => LosslessUtf8Encoding.Instance.GetBytes(text),
        _ => null,
    };
}
