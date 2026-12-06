namespace Meziantou.FuzzTesting;

/// <summary>Creates values of <typeparamref name="T"/> from a <see cref="FuzzInput"/>, for types not supported by default.</summary>
/// <remarks>Register it with <see cref="FuzzValueProviderAttribute"/>. It must have a public parameterless constructor.</remarks>
public interface IFuzzValueProvider<out T>
{
    T Read(FuzzInput input);
}
