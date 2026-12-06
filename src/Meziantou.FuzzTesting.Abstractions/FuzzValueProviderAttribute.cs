namespace Meziantou.FuzzTesting;

/// <summary>
/// Registers an <see cref="IFuzzValueProvider{T}"/> used to create fuzz target parameters.
/// </summary>
/// <remarks>
/// On a parameter, the provider is used for this parameter only. On a type, it's used for every value of this type.
/// On an assembly, it's used for the types it implements <see cref="IFuzzValueProvider{T}"/> for, in the fuzz targets of this assembly.
/// The order of precedence is parameter, then type, then assembly, then the built-in decoders.
/// </remarks>
[AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Assembly, AllowMultiple = true, Inherited = false)]
public sealed class FuzzValueProviderAttribute : Attribute
{
    public FuzzValueProviderAttribute(Type providerType)
    {
        ProviderType = providerType;
    }

    public Type ProviderType { get; }
}
