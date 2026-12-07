using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using Meziantou.FuzzTesting.Metadata;
using Meziantou.FuzzTesting.Metadata.IL;

namespace Meziantou.FuzzTesting.Instrumentation;

/// <summary>Rewrites assemblies to call the coverage and comparison hooks of Meziantou.FuzzTesting.Runtime.</summary>
public sealed class AssemblyInstrumenter
{
    private const string CacheFileName = ".fuzz-instrumentation-cache.json";
    private const string InstrumentedAttributeFullName = RuntimeReferences.RuntimeNamespace + ".FuzzingInstrumentedAttribute";

    /// <summary>Assemblies never instrumented.</summary>
    public static IReadOnlyList<string> DefaultExcludes { get; } =
    [
        "System", "System.*", "Microsoft.*", "netstandard", "mscorlib", "WindowsBase",
        "Meziantou.FuzzTesting.*", "Mono.Cecil", "Mono.Cecil.*", "xunit*", "testhost*", "NuGet.*",
    ];

    /// <summary>Instruments the assemblies of <paramref name="inputDirectory"/> into <paramref name="outputDirectory"/>. Other files are copied.</summary>
    /// <remarks>Assemblies are not instrumented again when they didn't change since the previous call with the same options.</remarks>
    public InstrumentationResult InstrumentDirectory(string inputDirectory, string outputDirectory, InstrumentationOptions? options = null)
    {
        options ??= new InstrumentationOptions();
        inputDirectory = Path.GetFullPath(inputDirectory);
        outputDirectory = Path.GetFullPath(outputDirectory);
        Directory.CreateDirectory(outputDirectory);

        var result = new InstrumentationResult();
        var cachePath = Path.Combine(outputDirectory, CacheFileName);
        var cache = LoadCache(cachePath);
        var newCache = new Dictionary<string, string>(StringComparer.Ordinal);
        var files = Directory.GetFiles(inputDirectory, "*", SearchOption.AllDirectories);
        var assemblies = files.Where(f => f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)).ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var file in files)
        {
            if (assemblies.Contains(file) || IsSymbolsOfAssembly(file, assemblies))
                continue;

            CopyIfChanged(file, GetOutputPath(file));
        }

        foreach (var file in assemblies)
        {
            var outputPath = GetOutputPath(file);
            var relativePath = Path.GetRelativePath(inputDirectory, file);
            var name = Path.GetFileNameWithoutExtension(file);
            if (!IsIncluded(name, options))
            {
                CopyAssemblyIfChanged(file, outputPath);
                result.SkippedAssemblies.Add(relativePath);
                continue;
            }

            var key = ComputeCacheKey(file, options);
            if (cache.TryGetValue(relativePath, out var cachedKey) && cachedKey == key && File.Exists(outputPath))
            {
                newCache[relativePath] = key;
                result.CachedAssemblies.Add(relativePath);
                continue;
            }

            AssemblyInstrumentationResult assemblyResult;
            try
            {
                assemblyResult = InstrumentAssembly(file, outputPath, options);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                result.Warnings.Add($"Cannot instrument '{relativePath}': {ex.Message}");
                assemblyResult = AssemblyInstrumentationResult.NotInstrumented;
            }

            if (assemblyResult.IsInstrumented)
            {
                newCache[relativePath] = key;
                result.InstrumentedAssemblies.Add(relativePath);
                result.BlockCount += assemblyResult.BlockCount;
                result.ComparisonCount += assemblyResult.ComparisonCount;
            }
            else
            {
                CopyAssemblyIfChanged(file, outputPath);
                result.SkippedAssemblies.Add(relativePath);
            }
        }

        File.WriteAllText(cachePath, JsonSerializer.Serialize(newCache));
        return result;

        string GetOutputPath(string file)
        {
            var path = Path.Combine(outputDirectory, Path.GetRelativePath(inputDirectory, file));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            return path;
        }
    }

    /// <summary>Instruments one assembly. Returns <see cref="AssemblyInstrumentationResult.NotInstrumented"/> if the file can't be instrumented (native, reference or already instrumented assembly).</summary>
    public AssemblyInstrumentationResult InstrumentAssembly(string inputPath, string outputPath, InstrumentationOptions? options = null)
    {
        options ??= new InstrumentationOptions();
        inputPath = Path.GetFullPath(inputPath);
        outputPath = Path.GetFullPath(outputPath);

        string assemblyName;
        try
        {
            using var stream = File.OpenRead(inputPath);
            using var peReader = new PEReader(stream);
            if (!peReader.HasMetadata)
                return AssemblyInstrumentationResult.NotInstrumented;

            var reader = peReader.GetMetadataReader();
            if (!reader.IsAssembly || !CanInstrument(peReader, reader))
                return AssemblyInstrumentationResult.NotInstrumented;

            assemblyName = reader.GetString(reader.GetAssemblyDefinition().Name);
        }
        catch (BadImageFormatException)
        {
            return AssemblyInstrumentationResult.NotInstrumented;
        }

        var handler = new InstrumentationHandler(assemblyName, options);
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        AssemblyRewriter.Rewrite(inputPath, outputPath, new RewriterOptions
        {
            Handler = handler,
            TypeResolverSearchDirectories = [],
        });

        var map = handler.CreateMap();
        if (options.WriteMap)
        {
            map.Save(Path.ChangeExtension(outputPath, null) + InstrumentationMap.FileExtension);
        }

        return new AssemblyInstrumentationResult(IsInstrumented: true, map.Blocks.Count, map.Comparisons.Count);
    }

    /// <summary>Returns <see langword="true"/> if an assembly with this name is instrumented with these options.</summary>
    public static bool IsIncluded(string assemblyName, InstrumentationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (DefaultExcludes.Any(pattern => Glob.IsMatch(assemblyName, pattern)))
            return false;

        if (options.Exclude.Any(pattern => Glob.IsMatch(assemblyName, pattern)))
            return false;

        return options.Include.Count == 0 || options.Include.Any(pattern => Glob.IsMatch(assemblyName, pattern));
    }


    private static bool CanInstrument(PEReader peReader, MetadataReader reader)
    {
        // Mixed-mode and ReadyToRun images are not IL-only
        if ((peReader.PEHeaders.CorHeader!.Flags & CorFlags.ILOnly) == 0)
            return false;

        foreach (var handle in reader.GetAssemblyDefinition().GetCustomAttributes())
        {
            var name = GetAttributeTypeName(reader, reader.GetCustomAttribute(handle));
            if (name is InstrumentedAttributeFullName or "System.Runtime.CompilerServices.ReferenceAssemblyAttribute")
                return false;
        }

        return true;
    }

    private static string? GetAttributeTypeName(MetadataReader reader, CustomAttribute attribute)
    {
        var constructor = attribute.Constructor;
        var type = constructor.Kind switch
        {
            HandleKind.MethodDefinition => reader.GetMethodDefinition((MethodDefinitionHandle)constructor).GetDeclaringType(),
            HandleKind.MemberReference => reader.GetMemberReference((MemberReferenceHandle)constructor).Parent,
            _ => default,
        };

        return type.IsNil ? null : TypeNameProvider.GetFullName(reader, type);
    }

    /// <summary>Adds the references to the runtime, then instruments each method body as it is copied.</summary>
    private sealed class InstrumentationHandler(string assemblyName, InstrumentationOptions options) : IAssemblyRewriteHandler
    {
        private readonly List<(int Order, InstrumentationMap Points)> _methods = [];
        private Dictionary<MethodDefinitionHandle, int> _methodOrder = [];
        private ModuleState? _module;

        public Guid Mvid { get; private set; }

        /// <summary>The map, in the order of the types (each followed by its nested types) then of their methods.</summary>
        public InstrumentationMap CreateMap()
        {
            var map = new InstrumentationMap { AssemblyName = assemblyName, Mvid = Mvid };
            foreach (var (_, points) in _methods.OrderBy(item => item.Order))
            {
                map.Blocks.AddRange(points.Blocks);
                map.Comparisons.AddRange(points.Comparisons);
            }

            return map;
        }

        public void OnModule(RewriteContext context)
        {
            var references = new RuntimeReferences(context, options.TraceBlocks, options.Symbolic);
            _module = new ModuleState(context, references);
            Mvid = _module.Mvid;
            _methodOrder = GetMethodOrder(context.Reader);

            // Custom attribute blob of a constructor without arguments: prolog 0x0001, no named argument
            var value = new BlobBuilder();
            value.WriteUInt16(0x0001);
            value.WriteUInt16(0);
            context.AddCustomAttribute(EntityHandle.AssemblyDefinition, references.InstrumentedAttributeConstructor, value);
        }

        public void OnMethodBody(RewriteContext context, ILMethodBody body)
        {
            var module = _module!;
            var definition = context.Reader.GetMethodDefinition(body.Method);
            if (!InstrumentedMethod.CanInstrument(definition, body))
                return;

            InstrumentedMethod? method = null;
            var points = new InstrumentationMap();
            try
            {
                method = new InstrumentedMethod(module, body);
                if (options.Symbolic)
                {
                    new SymbolicInstrumenter(method).Instrument(points);
                }
                else
                {
                    new MethodInstrumenter(method).Instrument(points, options.InstrumentComparisons);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                var name = method?.FullName ?? $"0x{MetadataTokens.GetToken(body.Method):X8}";
                throw new InvalidOperationException($"Cannot instrument method '{name}': {ex.Message}", ex);
            }

            _methods.Add((_methodOrder.GetValueOrDefault(body.Method, int.MaxValue), points));
        }

        /// <summary>Methods in the order of the types, each type followed by its nested types (depth first).</summary>
        private static Dictionary<MethodDefinitionHandle, int> GetMethodOrder(MetadataReader reader)
        {
            var result = new Dictionary<MethodDefinitionHandle, int>();
            foreach (var type in reader.TypeDefinitions)
            {
                if (reader.GetTypeDefinition(type).GetDeclaringType().IsNil)
                {
                    Add(type);
                }
            }

            return result;

            void Add(TypeDefinitionHandle handle)
            {
                var type = reader.GetTypeDefinition(handle);
                foreach (var method in type.GetMethods())
                {
                    result.TryAdd(method, result.Count);
                }

                foreach (var nested in type.GetNestedTypes())
                {
                    Add(nested);
                }
            }
        }
    }

    private static bool IsSymbolsOfAssembly(string file, HashSet<string> assemblies)
    {
        if (!file.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase))
            return false;

        return assemblies.Contains(Path.ChangeExtension(file, ".dll")) || assemblies.Contains(Path.ChangeExtension(file, ".exe"));
    }

    private static void CopyAssemblyIfChanged(string file, string outputPath)
    {
        CopyIfChanged(file, outputPath);
        var pdb = Path.ChangeExtension(file, ".pdb");
        if (File.Exists(pdb))
        {
            CopyIfChanged(pdb, Path.ChangeExtension(outputPath, ".pdb"));
        }

        var map = Path.ChangeExtension(outputPath, null) + InstrumentationMap.FileExtension;
        if (File.Exists(map))
        {
            File.Delete(map);
        }
    }

    private static void CopyIfChanged(string source, string destination)
    {
        var sourceInfo = new FileInfo(source);
        var destinationInfo = new FileInfo(destination);
        if (destinationInfo.Exists && destinationInfo.Length == sourceInfo.Length && destinationInfo.LastWriteTimeUtc == sourceInfo.LastWriteTimeUtc)
            return;

        File.Copy(source, destination, overwrite: true);
        File.SetLastWriteTimeUtc(destination, sourceInfo.LastWriteTimeUtc);
    }

    private static string ComputeCacheKey(string file, InstrumentationOptions options)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(File.ReadAllBytes(file));
        var pdb = Path.ChangeExtension(file, ".pdb");
        if (File.Exists(pdb))
        {
            hash.AppendData(File.ReadAllBytes(pdb));
        }

        hash.AppendData(Encoding.UTF8.GetBytes(options.GetCacheKey()));
        hash.AppendData(Encoding.UTF8.GetBytes(typeof(AssemblyInstrumenter).Assembly.ManifestModule.ModuleVersionId.ToString()));
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static Dictionary<string, string> LoadCache(string path)
    {
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path)) ?? [];
        }
        catch (JsonException)
        {
        }

        return [];
    }
}
