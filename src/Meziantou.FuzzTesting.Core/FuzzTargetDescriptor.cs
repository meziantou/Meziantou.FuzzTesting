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
    }

    public MethodInfo Method { get; }

    public FuzzTargetAttribute Attribute { get; }

    /// <summary>The name of the target: <see cref="FuzzTargetAttribute.Name"/> or the method name.</summary>
    public string Name { get; }

    /// <summary>Full name of the method (<c>Namespace.Type.Method</c>).</summary>
    public string FullName { get; }

    public override string ToString() => Name == Method.Name ? FullName : $"{Name} ({FullName})";
}
