using System.Reflection;

namespace Meziantou.FuzzTesting.Core;

/// <summary>
/// A fuzz target: a method marked with <see cref="FuzzTargetAttribute"/>, or a <see cref="FuzzTargetDefinition"/>
/// returned by a member marked with <see cref="FuzzTargetProviderAttribute"/>.
/// </summary>
public sealed class FuzzTargetDescriptor
{
    private static readonly MethodInfo CallbackInvokeMethod = typeof(FuzzTargetCallback).GetMethod(nameof(FuzzTargetCallback.Invoke))!;

    private readonly Lazy<IReadOnlyList<FuzzTargetSeed>> _seeds;
    private readonly Lazy<IReadOnlyList<byte[]>> _dictionary;

    internal FuzzTargetDescriptor(MethodInfo method, FuzzTargetAttribute attribute)
    {
        Method = method;
        DeclaringType = method.DeclaringType!;
        Attribute = attribute;
        Name = attribute.Name ?? method.Name;
        FullName = (method.DeclaringType?.FullName ?? "") + "." + method.Name;
        ShortName = method.DeclaringType?.Name + "." + method.Name;
        _seeds = new(() =>
        [
            .. method.GetCustomAttributes<FuzzSeedAttribute>().Select(seed => new FuzzTargetSeed(seed)),
            .. GetSeedSources().SelectMany(source => source.GetItems().Select((item, index) => new FuzzTargetSeed(source.MemberName, index, item.Name, item.Data))),
        ]);
        _dictionary = new(() => [.. GetDictionarySources().SelectMany(source => source.GetItems()).Select(item => item.Data).Where(data => data.Length > 0).DistinctBy(Convert.ToBase64String, StringComparer.Ordinal)]);
    }

    internal FuzzTargetDescriptor(Type providerType, FuzzTargetDefinition definition)
    {
        // The methods that read the parameters of a target see the parameter of the callback: a span of the input
        Method = CallbackInvokeMethod;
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
        _seeds = new(() => [.. definition.Seeds.Select((data, index) => new FuzzTargetSeed(nameof(FuzzTargetDefinition.Seeds), index, name: null, data))]);
        _dictionary = new(() => [.. definition.Dictionary]);
    }

    /// <summary>
    /// The method of the target. For a <see cref="Definition"/>, the <c>Invoke</c> method of <see cref="FuzzTargetCallback"/>:
    /// its only parameter is the input.
    /// </summary>
    public MethodInfo Method { get; }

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

    /// <summary>
    /// The inputs given with <see cref="FuzzSeedAttribute"/>, then <see cref="FuzzSeedSourceAttribute"/>, or the
    /// <see cref="FuzzTargetDefinition.Seeds"/> of a <see cref="Definition"/>. The first call runs the code that computes them.
    /// </summary>
    /// <exception cref="FuzzTargetException">A member of a <see cref="FuzzSeedSourceAttribute"/> is invalid, or threw.</exception>
    public IReadOnlyList<FuzzTargetSeed> Seeds => _seeds.Value;

    /// <summary>
    /// The distinct tokens (without the empty ones) given with <see cref="FuzzDictionaryAttribute"/>, or the <see cref="FuzzTargetDefinition.Dictionary"/>
    /// of a <see cref="Definition"/>. The first call runs the code that computes them.
    /// </summary>
    /// <exception cref="FuzzTargetException">A member of a <see cref="FuzzDictionaryAttribute"/> is invalid, or threw.</exception>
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

    /// <summary>
    /// Checks the members of the <see cref="FuzzSeedSourceAttribute"/> and <see cref="FuzzDictionaryAttribute"/> of the target
    /// (they exist, are static and have a supported type), without running their code.
    /// </summary>
    /// <exception cref="FuzzTargetException">A member is invalid.</exception>
    public void ValidateInputSources()
    {
        foreach (var source in GetSeedSources().Concat(GetDictionarySources()))
        {
            _ = source;
        }
    }

    private IEnumerable<InputSource> GetSeedSources() => Method.GetCustomAttributes<FuzzSeedSourceAttribute>().Select(attribute => InputSource.Create(this, attribute));

    private IEnumerable<InputSource> GetDictionarySources() => Method.GetCustomAttributes<FuzzDictionaryAttribute>().Select(attribute => InputSource.Create(this, attribute));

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

    public override string ToString() => Definition is null && Name == Method.Name ? FullName : $"{Name} ({FullName})";
}
