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

    /// <summary>
    /// Assemblies not instrumented by default (framework, test frameworks...). An include pattern that names one of them
    /// explicitly (e.g. <c>System.Text.Json</c> or <c>Microsoft.Extensions.*</c>, but not <c>*</c>) instruments it anyway.
    /// </summary>
    public static IReadOnlyList<string> DefaultExcludes { get; } =
    [
        "System", "System.*", "Microsoft.*", "WindowsBase",
        "Mono.Cecil", "Mono.Cecil.*", "xunit*", "testhost*", "NuGet.*",
    ];

    /// <summary>Assemblies never instrumented: the fuzzing assemblies and the core of the runtime.</summary>
    public static IReadOnlyList<string> AlwaysExcluded { get; } =
    [
        "Meziantou.FuzzTesting.*", "System.Private.*", "System.Runtime", "mscorlib", "netstandard",
    ];

    /// <summary>Instruments the assemblies of <paramref name="inputDirectory"/> into <paramref name="outputDirectory"/>. Other files are copied.</summary>
    /// <remarks>Assemblies are not instrumented again when they didn't change since the previous call with the same options.</remarks>
    public InstrumentationResult InstrumentDirectory(string inputDirectory, string outputDirectory, InstrumentationOptions? options = null)
        => InstrumentDirectory(inputDirectory, outputDirectory, options, mainAssemblyPath: null);

    /// <summary>Instruments the assemblies of <paramref name="inputDirectory"/> into <paramref name="outputDirectory"/>. Other files are copied.</summary>
    /// <param name="inputDirectory">The folder of the target.</param>
    /// <param name="outputDirectory">The folder receiving the instrumented assemblies and the copy of the other files.</param>
    /// <param name="options">The instrumentation options.</param>
    /// <param name="mainAssemblyPath">
    /// The assembly whose <c>.deps.json</c> file tells which assemblies are user code (only those are instrumented by default).
    /// When <see langword="null"/>, the only <c>.deps.json</c> file of the folder is used, if any.
    /// </param>
    /// <remarks>Assemblies are not instrumented again when they didn't change since the previous call with the same options.</remarks>
    public InstrumentationResult InstrumentDirectory(string inputDirectory, string outputDirectory, InstrumentationOptions? options, string? mainAssemblyPath)
    {
        options ??= new InstrumentationOptions();
        inputDirectory = Path.GetFullPath(inputDirectory);
        outputDirectory = Path.GetFullPath(outputDirectory);
        Directory.CreateDirectory(outputDirectory);

        var result = new InstrumentationResult();
        var manifest = DependencyManifest.Find(inputDirectory, mainAssemblyPath);
        result.DependencyManifestPath = manifest?.Path;
        var cachePath = Path.Combine(outputDirectory, CacheFileName);
        var cache = LoadCache(cachePath);
        var newCache = new Dictionary<string, string>(StringComparer.Ordinal);
        var files = Directory.GetFiles(inputDirectory, "*", SearchOption.AllDirectories);
        var assemblies = files.Where(f => f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var frameworkAssemblies = FindFrameworkAssemblies(inputDirectory, options);
        options = WithIsolatedAssemblies(options, inputDirectory, assemblies, frameworkAssemblies, manifest);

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
            var origin = manifest?.GetOrigin(name) ?? AssemblyOrigin.Unknown;
            if (!IsIncluded(name, options, origin))
            {
                CopyAssemblyIfChanged(file, outputPath);
                result.SkippedAssemblies.Add(relativePath);
                if (origin is AssemblyOrigin.Package or AssemblyOrigin.NotListed && !IsDefaultExcluded(name) && !IsAlwaysExcluded(name) && IsManagedAssembly(file))
                {
                    result.SkippedDependencies.Add(relativePath);
                }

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

        // Framework assemblies named by an include pattern: the target load context loads the instrumented copy instead of the shared one
        foreach (var file in frameworkAssemblies)
        {
            var relativePath = Path.GetFileName(file);
            var outputPath = Path.Combine(outputDirectory, relativePath);
            var key = ComputeCacheKey(file, options);
            if (cache.TryGetValue(relativePath, out var cachedKey) && cachedKey == key && File.Exists(outputPath))
            {
                newCache[relativePath] = key;
                result.CachedAssemblies.Add(relativePath);
                continue;
            }

            try
            {
                var assemblyResult = InstrumentAssembly(file, outputPath, options);
                if (assemblyResult.IsInstrumented)
                {
                    newCache[relativePath] = key;
                    result.InstrumentedAssemblies.Add(relativePath);
                    result.BlockCount += assemblyResult.BlockCount;
                    result.ComparisonCount += assemblyResult.ComparisonCount;
                }
                else
                {
                    result.Warnings.Add($"Cannot instrument the framework assembly '{file}'.");
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                result.Warnings.Add($"Cannot instrument the framework assembly '{file}': {ex.Message}");
                TryDelete(outputPath);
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

    /// <summary>
    /// Returns the assemblies of <see cref="InstrumentationOptions.FrameworkDirectories"/> that an include pattern names explicitly
    /// (<c>System.Text.Json</c>, not <c>*</c>) and that the target folder doesn't have.
    /// </summary>
    private static List<string> FindFrameworkAssemblies(string inputDirectory, InstrumentationOptions options)
    {
        var result = new List<string>();
        if (options.Include.Count == 0)
            return result;

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var directory in options.FrameworkDirectories)
        {
            if (!Directory.Exists(directory))
                continue;

            foreach (var file in Directory.EnumerateFiles(directory, "*.dll").Order(StringComparer.Ordinal))
            {
                var name = Path.GetFileNameWithoutExtension(file);
                if (!IsDefaultExcluded(name) || !IsIncluded(name, options, AssemblyOrigin.Package) || File.Exists(Path.Combine(inputDirectory, name + ".dll")) || !names.Add(name) || !IsManagedAssembly(file))
                    continue;

                result.Add(file);
            }
        }

        return result;
    }

    /// <summary>
    /// The assemblies the target load context loads from the target folder (the instrumented framework assemblies, and those the
    /// target ships) are not the ones the comparison wrappers use: the calls taking their types are not redirected.
    /// </summary>
    private static InstrumentationOptions WithIsolatedAssemblies(InstrumentationOptions options, string inputDirectory, HashSet<string> assemblies, List<string> frameworkAssemblies, DependencyManifest? manifest)
    {
        var wrapperAssemblies = ComparisonInstrumenter.GetWrapperAssemblies().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var isolated = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in frameworkAssemblies)
        {
            isolated.Add(Path.GetFileNameWithoutExtension(file));
        }

        foreach (var file in assemblies)
        {
            // Only the assemblies at the root of the folder are loaded (not the satellite or runtime-specific ones in subfolders)
            if (!string.Equals(Path.GetDirectoryName(file), inputDirectory, StringComparison.OrdinalIgnoreCase))
                continue;

            var name = Path.GetFileNameWithoutExtension(file);
            var origin = manifest?.GetOrigin(name) ?? AssemblyOrigin.Unknown;
            if (wrapperAssemblies.Contains(name) && (origin is AssemblyOrigin.Package or AssemblyOrigin.Project or AssemblyOrigin.Reference || IsIncluded(name, options, origin)))
            {
                isolated.Add(name);
            }
        }

        isolated.IntersectWith(wrapperAssemblies);
        if (isolated.SetEquals(options.IsolatedAssemblies))
            return options;

        var result = options.Clone();
        result.IsolatedAssemblies.Clear();
        result.IsolatedAssemblies.UnionWith(isolated);
        return result;
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
    }

    /// <summary>Instruments one assembly. Returns <see cref="AssemblyInstrumentationResult.NotInstrumented"/> if the file can't be instrumented (native, reference or already instrumented assembly).</summary>
    [SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "Public API")]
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

        if (options.Symbolic)
        {
            BranchOutcomeMap.Save(Path.ChangeExtension(outputPath, null) + BranchOutcomeMap.FileExtension, map.Comparisons);
        }

        return new AssemblyInstrumentationResult(IsInstrumented: true, map.Blocks.Count, map.Comparisons.Count);
    }

    /// <summary>Returns <see langword="true"/> if an assembly with this name is instrumented with these options, when its origin is unknown.</summary>
    public static bool IsIncluded(string assemblyName, InstrumentationOptions options) => IsIncluded(assemblyName, options, AssemblyOrigin.Unknown);

    /// <summary>Returns <see langword="true"/> if an assembly with this name and origin is instrumented with these options.</summary>
    /// <remarks>
    /// <list type="number">
    /// <item><see cref="AlwaysExcluded"/> and <see cref="InstrumentationOptions.Exclude"/> win.</item>
    /// <item>Assemblies matching <see cref="InstrumentationOptions.Include"/> are instrumented, except the <see cref="DefaultExcludes"/> that the pattern doesn't name explicitly.</item>
    /// <item>Otherwise, user code (projects and direct references) is instrumented, not packages. When the origin is unknown, every assembly but the <see cref="DefaultExcludes"/> is.</item>
    /// </list>
    /// </remarks>
    public static bool IsIncluded(string assemblyName, InstrumentationOptions options, AssemblyOrigin origin)
    {
        ArgumentNullException.ThrowIfNull(assemblyName);
        ArgumentNullException.ThrowIfNull(options);
        if (IsAlwaysExcluded(assemblyName))
            return false;

        if (options.Exclude.Any(pattern => Glob.IsMatch(assemblyName, pattern)))
            return false;

        var defaultExcludes = DefaultExcludes.Where(pattern => Glob.IsMatch(assemblyName, pattern)).ToList();
        foreach (var include in options.Include)
        {
            if (!Glob.IsMatch(assemblyName, include))
                continue;

            // "System.Text.Json" or "System.*" name the excluded assemblies explicitly; "*" or "Sys*" don't
            if (defaultExcludes.TrueForAll(exclude => Glob.IsMatch(include, exclude)))
                return true;
        }

        if (defaultExcludes.Count > 0)
            return false;

        return origin is AssemblyOrigin.Unknown or AssemblyOrigin.Project or AssemblyOrigin.Reference;
    }

    /// <summary>
    /// Returns <see langword="true"/> if an include pattern names framework assemblies explicitly (<c>System.Text.Json</c>, <c>Microsoft.Extensions.*</c>):
    /// those of the shared framework are instrumented from <see cref="InstrumentationOptions.FrameworkDirectories"/>.
    /// </summary>
    public static bool NamesFrameworkAssemblies(string includePattern)
    {
        ArgumentNullException.ThrowIfNull(includePattern);
        return DefaultExcludes.Any(exclude => Glob.IsMatch(includePattern, exclude)) && !AlwaysExcluded.Any(exclude => Glob.IsMatch(includePattern, exclude));
    }

    private static bool IsDefaultExcluded(string assemblyName) => DefaultExcludes.Any(pattern => Glob.IsMatch(assemblyName, pattern));

    private static bool IsAlwaysExcluded(string assemblyName) => AlwaysExcluded.Any(pattern => Glob.IsMatch(assemblyName, pattern));

    private static bool IsManagedAssembly(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var peReader = new PEReader(stream);
            return peReader.HasMetadata && peReader.GetMetadataReader().IsAssembly;
        }
        catch (BadImageFormatException)
        {
            return false;
        }
    }

    private static bool CanInstrument(PEReader peReader, MetadataReader reader)
    {
        // Mixed-mode images are not IL-only. ReadyToRun images aren't either, but they have the IL of every method: the
        // instrumented copy has no native code (see AssemblyRewriter)
        var flags = peReader.PEHeaders.CorHeader!.Flags;
        if ((!flags.HasFlag(CorFlags.ILOnly) && !flags.HasFlag(CorFlags.ILLibrary)) || flags.HasFlag(CorFlags.NativeEntryPoint))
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
                map.States.AddRange(points.States);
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
                    new MethodInstrumenter(method).Instrument(points, options.InstrumentComparisons, options.InstrumentStates, options.IsolatedAssemblies);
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

        foreach (var extension in (ReadOnlySpan<string>)[InstrumentationMap.FileExtension, BranchOutcomeMap.FileExtension])
        {
            var map = Path.ChangeExtension(outputPath, null) + extension;
            if (File.Exists(map))
            {
                File.Delete(map);
            }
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
