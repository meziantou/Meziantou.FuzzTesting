using System.Collections.Concurrent;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using ILVerify;

namespace Meziantou.FuzzTesting.Metadata.Tests;

/// <summary>Runs ILVerify on an assembly and returns its errors as comparable strings.</summary>
internal static class IlVerifier
{
    /// <summary>Errors as "token code" strings (one per error, duplicates kept).</summary>
    public static List<string> Verify(string path, IEnumerable<string> probeDirectories)
    {
        var directories = new List<string> { Path.GetDirectoryName(path)! };
        directories.AddRange(probeDirectories);
        directories.Add(TestEnvironment.OutputDirectory);
        directories.Add(TestEnvironment.FrameworkDirectory);
        using var resolver = new Resolver(directories);
        using var peReader = new PEReader(File.OpenRead(path));
        var verifier = new Verifier(resolver, new VerifierOptions { SanityChecks = true });
        verifier.SetSystemModuleName(new AssemblyNameInfo("System.Private.CoreLib"));

        var errors = new List<string>();
        var reader = peReader.GetMetadataReader();
        foreach (var type in reader.TypeDefinitions)
        {
            try
            {
                foreach (var result in verifier.Verify(peReader, type, verifyMethods: true))
                {
                    errors.Add(Describe(reader, result));
                }
            }
            catch (Exception ex)
            {
                // ILVerify throws on types it can't load (missing references): keep the type and the exception kind
                errors.Add($"0x{MetadataTokens.GetToken(type):X8} exception {ex.GetType().Name}");
            }
        }

        return errors;
    }

    private static string Describe(MetadataReader reader, VerificationResult result)
    {
        var owner = !result.Method.IsNil ? MetadataTokens.GetToken(result.Method) : MetadataTokens.GetToken(result.Type);
        return $"0x{owner:X8} {result.Code}";
    }

    private sealed class Resolver(List<string> directories) : IResolver, IDisposable
    {
        private readonly ConcurrentDictionary<string, PEReader?> _readers = new(StringComparer.OrdinalIgnoreCase);

        public PEReader? ResolveAssembly(AssemblyNameInfo assemblyName) => Resolve(assemblyName.Name);

        public PEReader? ResolveModule(AssemblyNameInfo referencingAssembly, string fileName) => Resolve(Path.GetFileNameWithoutExtension(fileName));

        private PEReader? Resolve(string name) => _readers.GetOrAdd(name, name =>
        {
            foreach (var directory in directories)
            {
                var path = Path.Combine(directory, name + ".dll");
                if (File.Exists(path))
                    return new PEReader(new MemoryStream(File.ReadAllBytes(path)));
            }

            return null;
        });

        public void Dispose()
        {
            foreach (var reader in _readers.Values)
            {
                reader?.Dispose();
            }
        }
    }
}
