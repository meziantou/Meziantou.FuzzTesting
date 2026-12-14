using System.Reflection;

namespace Meziantou.FuzzTesting.Core;

public static class FuzzTargetDiscovery
{
    private const BindingFlags AllMethods = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;

    /// <summary>
    /// Lists the methods marked with <see cref="FuzzTargetAttribute"/> in <paramref name="assembly"/>, and the targets
    /// returned by the members marked with <see cref="FuzzTargetProviderAttribute"/>.
    /// </summary>
    /// <exception cref="FuzzTargetException">A provider is not a static member returning targets, or it threw.</exception>
    public static IReadOnlyList<FuzzTargetDescriptor> Discover(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        Type?[] types;
        try
        {
            types = assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            types = ex.Types;
        }

        var result = new List<FuzzTargetDescriptor>();
        foreach (var type in types)
        {
            if (type is not null)
            {
                AddTargets(result, type);
            }
        }

        result.Sort((a, b) => string.CompareOrdinal(a.FullName, b.FullName));
        return result;
    }

    /// <summary>Lists the targets declared by <paramref name="type"/>: its methods marked with <see cref="FuzzTargetAttribute"/>, and the targets returned by its providers.</summary>
    /// <exception cref="FuzzTargetException">A provider is not a static member returning targets, or it threw.</exception>
    public static IReadOnlyList<FuzzTargetDescriptor> Discover(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        var result = new List<FuzzTargetDescriptor>();
        AddTargets(result, type);
        result.Sort((a, b) => string.CompareOrdinal(a.FullName, b.FullName));
        return result;
    }

    /// <summary>
    /// Finds a target by name. <paramref name="name"/> can be the target name, <c>Type.Method</c> or <c>Namespace.Type.Method</c>.
    /// When the assembly contains a single target, <paramref name="name"/> can be <see langword="null"/>.
    /// </summary>
    /// <exception cref="FuzzTargetException">No target, or more than one target, matches.</exception>
    public static FuzzTargetDescriptor Find(Assembly assembly, string? name)
    {
        var targets = Discover(assembly);
        if (targets.Count == 0)
            throw new FuzzTargetException($"No method with [FuzzTarget] nor [FuzzTargetProvider] found in '{assembly.GetName().Name}'.");

        if (string.IsNullOrEmpty(name))
        {
            if (targets.Count == 1)
                return targets[0];

            throw new FuzzTargetException($"'{assembly.GetName().Name}' contains several fuzz targets, select one: {string.Join(", ", targets.Select(t => t.Name))}.");
        }

        var matches = targets.Where(t => Matches(t, name)).ToList();
        return matches.Count switch
        {
            1 => matches[0],
            0 => throw new FuzzTargetException($"Fuzz target '{name}' not found. Available targets: {string.Join(", ", targets.Select(t => t.Name))}."),
            _ => throw new FuzzTargetException($"Fuzz target '{name}' is ambiguous: {string.Join(", ", matches.Select(t => t.FullName))}. Use the full name."),
        };
    }

    private static void AddTargets(List<FuzzTargetDescriptor> result, Type type)
    {
        foreach (var method in type.GetMethods(AllMethods))
        {
            var attribute = method.GetCustomAttribute<FuzzTargetAttribute>();
            if (attribute is not null)
            {
                result.Add(new FuzzTargetDescriptor(method, attribute));
            }

            if (method.IsDefined(typeof(FuzzTargetProviderAttribute)))
            {
                if (!method.IsStatic || method.GetParameters().Length > 0 || method.ContainsGenericParameters)
                    throw new FuzzTargetException($"The fuzz target provider '{type.FullName}.{method.Name}' must be a static method without parameters.");

                AddProvidedTargets(result, type, method.Name, method.ReturnType, () => method.Invoke(obj: null, BindingFlags.DoNotWrapExceptions, binder: null, parameters: null, culture: null));
            }
        }

        foreach (var property in type.GetProperties(AllMethods))
        {
            if (!property.IsDefined(typeof(FuzzTargetProviderAttribute)))
                continue;

            var getter = property.GetMethod;
            if (getter is null || !getter.IsStatic || property.GetIndexParameters().Length > 0)
                throw new FuzzTargetException($"The fuzz target provider '{type.FullName}.{property.Name}' must be a static property with a getter.");

            AddProvidedTargets(result, type, property.Name, property.PropertyType, () => getter.Invoke(obj: null, BindingFlags.DoNotWrapExceptions, binder: null, parameters: null, culture: null));
        }
    }

    private static void AddProvidedTargets(List<FuzzTargetDescriptor> result, Type type, string memberName, Type returnType, Func<object?> getTargets)
    {
        if (!typeof(IEnumerable<FuzzTargetDefinition>).IsAssignableFrom(returnType))
            throw new FuzzTargetException($"The fuzz target provider '{type.FullName}.{memberName}' must return IEnumerable<FuzzTargetDefinition>.");

        IEnumerable<FuzzTargetDefinition>? definitions;
        try
        {
            definitions = (IEnumerable<FuzzTargetDefinition>?)getTargets();
            foreach (var definition in definitions ?? [])
            {
                if (definition is null)
                    throw new FuzzTargetException($"The fuzz target provider '{type.FullName}.{memberName}' returned null.");

                var target = new FuzzTargetDescriptor(type, definition) { ProviderName = memberName };
                if (result.Exists(other => string.Equals(other.FullName, target.FullName, StringComparison.Ordinal)))
                    throw new FuzzTargetException($"The fuzz target provider '{type.FullName}.{memberName}' returned the target '{definition.Name}', but '{type.FullName}' already has a target with this name.");

                result.Add(target);
            }
        }
        catch (Exception ex) when (ex is not FuzzTargetException)
        {
            throw new FuzzTargetException($"The fuzz target provider '{type.FullName}.{memberName}' threw: {ex}", ex);
        }
    }

    private static bool Matches(FuzzTargetDescriptor target, string name)
    {
        return string.Equals(target.Name, name, StringComparison.Ordinal)
            || string.Equals(target.FullName, name, StringComparison.Ordinal)
            || string.Equals(target.ShortName, name, StringComparison.Ordinal);
    }
}
