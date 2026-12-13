using System.Reflection;

namespace Meziantou.FuzzTesting.Core;

/// <summary>
/// A fuzz target: a method marked with <see cref="FuzzTargetAttribute"/>, or a <see cref="FuzzTargetDefinition"/>
/// returned by a member marked with <see cref="FuzzTargetProviderAttribute"/>.
/// </summary>
public sealed class FuzzTargetDescriptor
{
    private static readonly MethodInfo CallbackInvokeMethod = typeof(FuzzTargetCallback).GetMethod(nameof(FuzzTargetCallback.Invoke))!;

    private readonly Lazy<IReadOnlyList<FuzzSeedAttribute>> _seeds;
    private readonly Lazy<IReadOnlyList<byte[]>> _dictionary;

    internal FuzzTargetDescriptor(MethodInfo method, FuzzTargetAttribute attribute)
    {
        Method = method;
        Parameters = method.GetParameters();
        DeclaringType = method.DeclaringType!;
        Attribute = attribute;
        Name = attribute.Name ?? method.Name;
        FullName = (method.DeclaringType?.FullName ?? "") + "." + method.Name;
        ShortName = method.DeclaringType?.Name + "." + method.Name;
        _seeds = new([.. method.GetCustomAttributes<FuzzSeedAttribute>()]);
        _dictionary = new([]);
    }

    internal FuzzTargetDescriptor(Type providerType, FuzzTargetDefinition definition)
    {
        if (definition.Callback is not null)
        {
            // The methods that read the parameters of a target see the parameter of the callback: a span of the input
            Method = CallbackInvokeMethod;
            Parameters = CallbackInvokeMethod.GetParameters();
        }
        else
        {
            Method = definition.Method.Method;
            Parameters = Method.GetParameters();

            // A static method whose first parameter is bound to the target of the delegate (extension methods, compiled expressions)
            if (Method.IsStatic && Parameters.Count == GetInvokeMethod(definition.Method).GetParameters().Length + 1)
            {
                Parameters = [.. Parameters.Skip(1)];
            }
        }

        DeclaringType = providerType;
        Definition = definition;
        Attribute = new FuzzTargetAttribute(definition.Name)
        {
            MaxLength = definition.MaxLength,
            IgnoredExceptions = definition.IgnoredExceptions.Count > 0 ? [.. definition.IgnoredExceptions] : null,
            TimeoutMs = definition.TimeoutMs,
            MemoryLimitMB = definition.MemoryLimitMB,
            MallocLimitMB = definition.MallocLimitMB,
            StackSizeKB = definition.StackSizeKB,
        };
        Name = definition.Name;
        FullName = providerType.FullName + "." + definition.Name;
        ShortName = providerType.Name + "." + definition.Name;
        _seeds = new(() => [.. definition.Seeds.Select(data => new FuzzSeedAttribute(data))]);
        _dictionary = new(() => [.. definition.Dictionary]);
    }

    /// <summary>
    /// The method of the target. For a <see cref="Definition"/>, the method of its delegate, or the <c>Invoke</c> method of
    /// <see cref="FuzzTargetCallback"/> when it gets the whole input: its only parameter is the input.
    /// </summary>
    public MethodInfo Method { get; }

    /// <summary>The parameters decoded from the input, in order.</summary>
    public IReadOnlyList<ParameterInfo> Parameters { get; }

    /// <summary>The type that declares the target: the type of the method, or the one of the provider for a <see cref="Definition"/>.</summary>
    public Type DeclaringType { get; }

    /// <summary>The target defined at run time, or <see langword="null"/> for a method marked with <see cref="FuzzTargetAttribute"/>.</summary>
    public FuzzTargetDefinition? Definition { get; }

    /// <summary>The name of the member marked with <see cref="FuzzTargetProviderAttribute"/> that returned the <see cref="Definition"/>, when it was discovered.</summary>
    public string? ProviderName { get; init; }

    /// <summary>The settings of the target. For a <see cref="Definition"/>, an attribute built from its settings.</summary>
    public FuzzTargetAttribute Attribute { get; }

    /// <summary>The name of the target: <see cref="FuzzTargetAttribute.Name"/> or the method name, or the name of the <see cref="Definition"/>.</summary>
    public string Name { get; }

    /// <summary>Full name of the method (<c>Namespace.Type.Method</c>), or <c>Namespace.ProviderType.Name</c> for a <see cref="Definition"/>.</summary>
    public string FullName { get; }

    /// <summary><c>Type.Method</c>, or <c>ProviderType.Name</c> for a <see cref="Definition"/>.</summary>
    public string ShortName { get; }

    /// <summary>The inputs given with <see cref="FuzzSeedAttribute"/>, or the <see cref="FuzzTargetDefinition.Seeds"/> of a <see cref="Definition"/>.</summary>
    public IReadOnlyList<FuzzSeedAttribute> Seeds => _seeds.Value;

    /// <summary>The <see cref="FuzzTargetDefinition.Dictionary"/> of a <see cref="Definition"/>.</summary>
    public IReadOnlyList<byte[]> Dictionary => _dictionary.Value;

    /// <summary>Creates the descriptor of a method marked with <see cref="FuzzTargetAttribute"/>.</summary>
    /// <exception cref="FuzzTargetException">The method is not a fuzz target.</exception>
    public static FuzzTargetDescriptor FromMethod(MethodInfo method)
    {
        ArgumentNullException.ThrowIfNull(method);
        var attribute = method.GetCustomAttribute<FuzzTargetAttribute>() ?? throw new FuzzTargetException($"The method '{method.DeclaringType?.FullName}.{method.Name}' is not marked with [FuzzTarget]");
        return new FuzzTargetDescriptor(method, attribute);
    }

    /// <summary>Creates the descriptor of a target defined at run time, returned by a provider declared in <paramref name="providerType"/>.</summary>
    public static FuzzTargetDescriptor FromDefinition(Type providerType, FuzzTargetDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(providerType);
        ArgumentNullException.ThrowIfNull(definition);
        return new FuzzTargetDescriptor(providerType, definition);
    }

    /// <summary>Returns <see langword="true"/> if the exception is one of <see cref="FuzzTargetAttribute.IgnoredExceptions"/> (or derives from one).</summary>
    public bool IsIgnoredException(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        foreach (var type in Attribute.IgnoredExceptions ?? [])
        {
            if (type.IsInstanceOfType(exception))
                return true;
        }

        return false;
    }

    internal static MethodInfo GetInvokeMethod(Delegate value) => value.GetType().GetMethod("Invoke")!;

    public override string ToString() => Definition is null && Name == Method.Name ? FullName : $"{Name} ({FullName})";
}
