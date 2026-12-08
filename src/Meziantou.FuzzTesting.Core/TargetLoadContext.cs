using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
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

    /// <summary>
    /// The wrappers of System.Text.Json calls: loaded in this context (from the folder of the runtime), so they bind to the
    /// System.Text.Json of the target, an instrumented copy with <c>--include System.Text.Json</c>.
    /// </summary>
    private const string RuntimeJsonAssembly = "Meziantou.FuzzTesting.Runtime.Json";

    private const string InstrumentedAttributeNamespace = "Meziantou.FuzzTesting.Runtime";
    private const string InstrumentedAttributeName = "FuzzingInstrumentedAttribute";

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

        if (string.Equals(assemblyName.Name, RuntimeJsonAssembly, StringComparison.OrdinalIgnoreCase)
            && Path.GetDirectoryName(typeof(Runtime.Coverage).Assembly.Location) is { Length: > 0 } runtimeDirectory
            && Path.Combine(runtimeDirectory, RuntimeJsonAssembly + ".dll") is var runtimeJsonPath
            && File.Exists(runtimeJsonPath))
        {
            return LoadFromAssemblyPath(runtimeJsonPath);
        }

        var path = _resolver?.ResolveAssemblyToPath(assemblyName);
        if (path is null)
        {
            // A framework assembly is loaded from the shared framework, unless the folder has an instrumented copy (--include System.Text.Json)
            var candidate = Path.Combine(_directory, assemblyName.Name + ".dll");
            if (File.Exists(candidate) && (!IsFrameworkAssembly(assemblyName) || IsInstrumented(candidate)))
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

    private static bool IsInstrumented(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var peReader = new PEReader(stream);
            if (!peReader.HasMetadata)
                return false;

            var reader = peReader.GetMetadataReader();
            foreach (var handle in reader.GetAssemblyDefinition().GetCustomAttributes())
            {
                var constructor = reader.GetCustomAttribute(handle).Constructor;
                if (constructor.Kind == HandleKind.MemberReference
                    && reader.GetMemberReference((MemberReferenceHandle)constructor).Parent is { Kind: HandleKind.TypeReference } parent
                    && reader.GetTypeReference((TypeReferenceHandle)parent) is var type
                    && reader.StringComparer.Equals(type.Name, InstrumentedAttributeName)
                    && reader.StringComparer.Equals(type.Namespace, InstrumentedAttributeNamespace))
                {
                    return true;
                }
            }

            return false;
        }
        catch (Exception ex) when (ex is IOException or BadImageFormatException or UnauthorizedAccessException)
        {
            return false;
        }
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
