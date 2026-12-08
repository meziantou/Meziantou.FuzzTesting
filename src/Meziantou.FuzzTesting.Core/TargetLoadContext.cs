using System.Reflection;
using System.Runtime.Loader;

namespace Meziantou.FuzzTesting.Core;

/// <summary>
/// Loads the (instrumented) fuzz target and its dependencies. The fuzzing assemblies are shared with the agent,
/// so the target and the agent (or the fuzzer, in process) use the same <see cref="FuzzInput"/> type and the same runtime hooks.
/// </summary>
public sealed class TargetLoadContext : AssemblyLoadContext
{
    private static readonly HashSet<string> SharedAssemblies = new(StringComparer.OrdinalIgnoreCase)
    {
        "Meziantou.FuzzTesting.Abstractions",
        "Meziantou.FuzzTesting.Runtime",
    };

    private readonly string _directory;
    private readonly AssemblyDependencyResolver? _resolver;

    public TargetLoadContext(string mainAssemblyPath)
        : base("FuzzTarget", isCollectible: false)
    {
        _directory = Path.GetDirectoryName(Path.GetFullPath(mainAssemblyPath))!;
        try
        {
            _resolver = new AssemblyDependencyResolver(mainAssemblyPath);
        }
        catch (InvalidOperationException)
        {
            _resolver = null;
        }
    }

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        if (assemblyName.Name is null || SharedAssemblies.Contains(assemblyName.Name))
            return null;

        var path = _resolver?.ResolveAssemblyToPath(assemblyName);
        if (path is null)
        {
            var candidate = Path.Combine(_directory, assemblyName.Name + ".dll");
            if (File.Exists(candidate) && !IsFrameworkAssembly(assemblyName))
            {
                path = candidate;
            }
        }

        return path is not null ? LoadFromAssemblyPath(path) : null;
    }

    protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
    {
        var path = _resolver?.ResolveUnmanagedDllToPath(unmanagedDllName);
        return path is not null ? LoadUnmanagedDllFromPath(path) : IntPtr.Zero;
    }

    private static bool IsFrameworkAssembly(AssemblyName assemblyName)
    {
        try
        {
            return Default.Assemblies.Any(a => string.Equals(a.GetName().Name, assemblyName.Name, StringComparison.OrdinalIgnoreCase))
                || File.Exists(Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, assemblyName.Name + ".dll"));
        }
        catch (IOException)
        {
            return false;
        }
    }
}
