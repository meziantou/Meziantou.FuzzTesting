using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;

namespace Meziantou.FuzzTesting.Metadata.Tests;

/// <summary>Collectible load context that resolves the dependencies from a list of folders, then from the default context.</summary>
internal sealed class IsolatedLoadContext(string name, IReadOnlyList<string> probeDirectories) : AssemblyLoadContext(name, isCollectible: true)
{
    protected override Assembly? Load(AssemblyName assemblyName)
    {
        foreach (var directory in probeDirectories)
        {
            var path = Path.Combine(directory, assemblyName.Name + ".dll");
            if (File.Exists(path))
                return LoadFromAssemblyPath(path);
        }

        return null;
    }

    public static T Run<T>(string assemblyPath, IEnumerable<string> probeDirectories, Func<Assembly, T> action)
    {
        var context = new IsolatedLoadContext(Path.GetFileName(assemblyPath), [Path.GetDirectoryName(assemblyPath)!, .. probeDirectories]);
        try
        {
            return action(context.LoadFromAssemblyPath(assemblyPath));
        }
        finally
        {
            context.Unload();
        }
    }
}

/// <summary>Loads an assembly, enumerates all its types and members, and compiles the methods.</summary>
internal static class LoadCheck
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;

    /// <summary>Returns one line per type/method and per failure, so two assemblies can be compared.</summary>
    public static LoadReport Load(string assemblyPath, IEnumerable<string> probeDirectories, int maxCompiledMethods)
    {
        return IsolatedLoadContext.Run(assemblyPath, probeDirectories, assembly =>
        {
            var report = new LoadReport();
            Type[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                types = [.. ex.Types.Where(t => t is not null).Cast<Type>()];
                foreach (var loaderException in ex.LoaderExceptions)
                {
                    report.Failures.Add("type load: " + loaderException?.GetType().Name);
                }
            }

            var methods = new List<MethodBase>();
            foreach (var type in types.OrderBy(t => t.MetadataToken))
            {
                report.Members.Add($"type 0x{type.MetadataToken:X8} {type.FullName}");
                try
                {
                    foreach (var method in type.GetMethods(All).Cast<MethodBase>().Concat(type.GetConstructors(All)).OrderBy(m => m.MetadataToken))
                    {
                        report.Members.Add($"  method 0x{method.MetadataToken:X8} {method}");
                        methods.Add(method);
                    }

                    foreach (var field in type.GetFields(All).OrderBy(f => f.MetadataToken))
                    {
                        report.Members.Add($"  field 0x{field.MetadataToken:X8} {field.Name}");
                    }
                }
                catch (Exception ex) when (ex is TypeLoadException or FileNotFoundException or FileLoadException or BadImageFormatException or MissingMethodException)
                {
                    report.Failures.Add($"members of 0x{type.MetadataToken:X8}: {ex.GetType().Name}");
                }
            }

            // Compile the methods (the JIT rejects invalid IL with InvalidProgramException). Large assemblies are sampled.
            var step = Math.Max(1, (methods.Count + maxCompiledMethods - 1) / maxCompiledMethods);
            for (var i = 0; i < methods.Count; i += step)
            {
                var method = methods[i];
                try
                {
                    if (method.IsAbstract || method.ContainsGenericParameters || method.DeclaringType?.ContainsGenericParameters == true || method.GetMethodBody() is null)
                        continue;

                    RuntimeHelpers.PrepareMethod(method.MethodHandle);
                    report.CompiledMethods++;
                }
                catch (Exception ex)
                {
                    report.Failures.Add($"compile 0x{method.MetadataToken:X8}: {ex.GetType().Name}");
                }
            }

            return report;
        });
    }
}

internal sealed class LoadReport
{
    public List<string> Members { get; } = [];
    public List<string> Failures { get; } = [];
    public int CompiledMethods { get; set; }
}
