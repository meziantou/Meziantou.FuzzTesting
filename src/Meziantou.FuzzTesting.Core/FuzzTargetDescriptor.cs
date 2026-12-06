using System.Reflection;

namespace Meziantou.FuzzTesting.Core;

/// <summary>A method marked with <see cref="FuzzTargetAttribute"/>.</summary>
public sealed class FuzzTargetDescriptor
{
    internal FuzzTargetDescriptor(MethodInfo method, FuzzTargetAttribute attribute)
    {
        Method = method;
        Attribute = attribute;
        Name = attribute.Name ?? method.Name;
        FullName = (method.DeclaringType?.FullName ?? "") + "." + method.Name;
        Seeds = [.. method.GetCustomAttributes<FuzzSeedAttribute>()];
    }

    public MethodInfo Method { get; }

    public FuzzTargetAttribute Attribute { get; }

    /// <summary>The name of the target: <see cref="FuzzTargetAttribute.Name"/> or the method name.</summary>
    public string Name { get; }

    /// <summary>Full name of the method (<c>Namespace.Type.Method</c>).</summary>
    public string FullName { get; }

    /// <summary>The inputs given with <see cref="FuzzSeedAttribute"/>.</summary>
    public IReadOnlyList<FuzzSeedAttribute> Seeds { get; }

    /// <summary>Creates the descriptor of a method marked with <see cref="FuzzTargetAttribute"/>.</summary>
    /// <exception cref="FuzzTargetException">The method is not a fuzz target.</exception>
    public static FuzzTargetDescriptor FromMethod(MethodInfo method)
    {
        ArgumentNullException.ThrowIfNull(method);
        var attribute = method.GetCustomAttribute<FuzzTargetAttribute>() ?? throw new FuzzTargetException($"The method '{method.DeclaringType?.FullName}.{method.Name}' is not marked with [FuzzTarget]");
        return new FuzzTargetDescriptor(method, attribute);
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

    public override string ToString() => Name == Method.Name ? FullName : $"{Name} ({FullName})";
}
