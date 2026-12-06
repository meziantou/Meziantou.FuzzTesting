using System.Reflection;

namespace Meziantou.FuzzTesting.Core;

public static class FuzzTargetDiscovery
{
    private const BindingFlags AllMethods = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;

    /// <summary>Lists the methods marked with <see cref="FuzzTargetAttribute"/> in <paramref name="assembly"/>.</summary>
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
            if (type is null)
                continue;

            foreach (var method in type.GetMethods(AllMethods))
            {
                var attribute = method.GetCustomAttribute<FuzzTargetAttribute>();
                if (attribute is not null)
                {
                    result.Add(new FuzzTargetDescriptor(method, attribute));
                }
            }
        }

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
            throw new FuzzTargetException($"No method with [FuzzTarget] found in '{assembly.GetName().Name}'.");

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

    private static bool Matches(FuzzTargetDescriptor target, string name)
    {
        if (string.Equals(target.Name, name, StringComparison.Ordinal) || string.Equals(target.FullName, name, StringComparison.Ordinal))
            return true;

        var typeAndMethod = target.Method.DeclaringType?.Name + "." + target.Method.Name;
        return string.Equals(typeAndMethod, name, StringComparison.Ordinal);
    }
}
