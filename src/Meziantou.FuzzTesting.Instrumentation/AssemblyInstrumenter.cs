using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Mono.Cecil;
using Mono.Cecil.Cil;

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
        using var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(Path.GetDirectoryName(Path.GetFullPath(inputPath)));

        var hasSymbols = File.Exists(Path.ChangeExtension(inputPath, ".pdb"));
        AssemblyDefinition assembly;
        try
        {
            assembly = AssemblyDefinition.ReadAssembly(inputPath, new ReaderParameters
            {
                AssemblyResolver = resolver,
                InMemory = true,
                ReadSymbols = true,
                SymbolReaderProvider = new DefaultSymbolReaderProvider(throwIfNoSymbol: false),
            });
        }
        catch (BadImageFormatException)
        {
            return AssemblyInstrumentationResult.NotInstrumented;
        }

        using (assembly)
        {
            var module = assembly.MainModule;
            if (!CanInstrument(assembly))
                return AssemblyInstrumentationResult.NotInstrumented;

            var references = new RuntimeReferences(module, options.TraceBlocks);
            var map = new InstrumentationMap { AssemblyName = assembly.Name.Name, Mvid = module.Mvid };
            foreach (var type in module.GetTypes())
            {
                foreach (var method in type.Methods)
                {
                    if (!MethodInstrumenter.CanInstrument(method))
                        continue;

                    try
                    {
                        var instrumenter = new MethodInstrumenter(method, references, module.Mvid);
                        if (options.Symbolic)
                        {
                            new SymbolicInstrumenter(method, references, module.Mvid, instrumenter.CreatePoint).Instrument(map);
                        }
                        else
                        {
                            instrumenter.Instrument(map, options.InstrumentComparisons);
                        }
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        throw new InvalidOperationException($"Cannot instrument method '{method.FullName}': {ex.Message}", ex);
                    }
                }
            }

            assembly.CustomAttributes.Add(new CustomAttribute(references.InstrumentedAttributeConstructor));

            // .NET doesn't validate strong-name signatures. Keep the public key so the assembly identity doesn't change.
            module.Attributes &= ~ModuleAttributes.StrongNameSigned;

            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
            assembly.Write(outputPath, new WriterParameters { WriteSymbols = module.HasSymbols });
            if (!module.HasSymbols && hasSymbols)
            {
                // Symbols could not be read; don't leave a pdb that doesn't match the assembly
                File.Delete(Path.ChangeExtension(outputPath, ".pdb"));
            }

            if (options.WriteMap)
            {
                map.Save(Path.ChangeExtension(outputPath, null) + InstrumentationMap.FileExtension);
            }

            return new AssemblyInstrumentationResult(IsInstrumented: true, map.Blocks.Count, map.Comparisons.Count);
        }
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

    private static bool CanInstrument(AssemblyDefinition assembly)
    {
        var module = assembly.MainModule;
        if ((module.Attributes & ModuleAttributes.ILOnly) == 0)
            return false;

        foreach (var attribute in assembly.CustomAttributes)
        {
            var name = attribute.AttributeType.FullName;
            if (name is InstrumentedAttributeFullName or "System.Runtime.CompilerServices.ReferenceAssemblyAttribute")
                return false;
        }

        return true;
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
