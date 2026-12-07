using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace Meziantou.FuzzTesting.Metadata.Tests;

/// <summary>Copies assemblies without changes and checks that nothing changed.</summary>
public sealed class RoundTripTests(ITestOutputHelper output)
{
    public static TheoryData<string> Assemblies => TestAssemblies.All();

    [Theory]
    [MemberData(nameof(Assemblies))]
    public void RoundTrip(string name)
    {
        var assembly = TestAssemblies.Get(name);
        var directory = TestEnvironment.CreateTempDirectory(name);
        var outputPath = Path.Combine(directory, Path.GetFileName(assembly.Path));
        var result = AssemblyRewriter.Rewrite(assembly.Path, outputPath);
        output.WriteLine($"{name}: {result.MethodBodyCount} bodies, PDB={result.Pdb}, Win32 resources={result.Win32ResourcesCopied}, R2R={result.WasReadyToRun}, strong-name signed={result.WasStrongNameSigned}, max stack differences={result.MaxStackDifferences} (higher: {result.MaxStackHigherThanOriginal})");
        foreach (var warning in result.Warnings)
        {
            output.WriteLine("warning: " + warning);
        }

        using var original = new PEReader(File.OpenRead(assembly.Path));
        using var rewritten = new PEReader(File.OpenRead(outputPath));

        // Metadata: every row of every table, with heap values resolved
        AssertLines(MetadataDump.DumpMetadata(original), MetadataDump.DumpMetadata(rewritten), "metadata");

        // Bodies: same instructions at the same offsets, same regions, same locals
        AssertLines(MetadataDump.DumpBodies(original, includeMaxStack: false), MetadataDump.DumpBodies(rewritten, includeMaxStack: false), "bodies");

        // PE: flags, entry point, native resources, debug directory
        var originalCor = original.PEHeaders.CorHeader!;
        var rewrittenCor = rewritten.PEHeaders.CorHeader!;
        Assert.Equal((originalCor.Flags & ~(CorFlags.StrongNameSigned | CorFlags.ILLibrary)) | CorFlags.ILOnly, rewrittenCor.Flags);
        Assert.Equal(0, rewrittenCor.StrongNameSignatureDirectory.Size);
        Assert.Equal(0, rewrittenCor.ManagedNativeHeaderDirectory.Size);
        Assert.Equal(originalCor.EntryPointTokenOrRelativeVirtualAddress, rewrittenCor.EntryPointTokenOrRelativeVirtualAddress);
        Assert.True(result.Win32ResourcesCopied || original.PEHeaders.PEHeader!.ResourceTableDirectory.Size == 0, "Win32 resources were dropped");
        AssertLines(MetadataDump.DumpWin32Resources(original), MetadataDump.DumpWin32Resources(rewritten), "Win32 resources");

        // PDB: all the tables, sequence points included, must be identical (no instruction was inserted)
        using var originalPdb = MetadataDump.OpenPdb(original, assembly.Path);
        using var rewrittenPdb = MetadataDump.OpenPdb(rewritten, outputPath);
        Assert.Equal(originalPdb is null, rewrittenPdb is null);
        if (originalPdb is not null)
        {
            AssertLines(MetadataDump.DumpPdb(originalPdb.GetMetadataReader()), MetadataDump.DumpPdb(rewrittenPdb!.GetMetadataReader()), "PDB");
            var originalTypes = original.ReadDebugDirectory().Select(e => e.Type).ToArray();
            var rewrittenTypes = rewritten.ReadDebugDirectory().Select(e => e.Type).ToArray();
            Assert.Equal(originalTypes.Where(t => t is DebugDirectoryEntryType.CodeView or DebugDirectoryEntryType.PdbChecksum or DebugDirectoryEntryType.Reproducible or DebugDirectoryEntryType.EmbeddedPortablePdb), rewrittenTypes);
            AssertPdbMatches(rewritten, rewrittenPdb.GetMetadataReader());
        }

        // ILVerify: no new error
        var originalErrors = IlVerifier.Verify(assembly.Path, assembly.ProbeDirectories);
        var rewrittenErrors = IlVerifier.Verify(outputPath, [Path.GetDirectoryName(assembly.Path)!, .. assembly.ProbeDirectories]);
        output.WriteLine($"ILVerify: {originalErrors.Count} errors in the original, {rewrittenErrors.Count} in the copy");
        AssertNoNewErrors(originalErrors, rewrittenErrors, "ILVerify");

        // Runtime: same types and members, same methods compile
        var originalLoad = LoadCheck.Load(assembly.Path, assembly.ProbeDirectories, maxCompiledMethods: 20_000);
        var rewrittenLoad = LoadCheck.Load(outputPath, [Path.GetDirectoryName(assembly.Path)!, .. assembly.ProbeDirectories], maxCompiledMethods: 20_000);
        output.WriteLine($"Load: {originalLoad.Members.Count} members, {originalLoad.CompiledMethods} methods compiled ({originalLoad.Failures.Count} failures in the original, {rewrittenLoad.Failures.Count} in the copy)");
        AssertLines(originalLoad.Members, rewrittenLoad.Members, "members");
        AssertNoNewErrors(originalLoad.Failures, rewrittenLoad.Failures, "load");
        Assert.Equal(originalLoad.CompiledMethods, rewrittenLoad.CompiledMethods);
    }

    /// <summary>The CodeView entry, the PDB checksum and the PDB id must agree.</summary>
    internal static void AssertPdbMatches(PEReader peReader, MetadataReader pdb)
    {
        var pdbId = new BlobContentId(pdb.DebugMetadataHeader!.Id);
        foreach (var entry in peReader.ReadDebugDirectory())
        {
            if (entry.Type == DebugDirectoryEntryType.CodeView)
            {
                var codeView = peReader.ReadCodeViewDebugDirectoryData(entry);
                Assert.Equal(pdbId.Guid, codeView.Guid);
                Assert.Equal(pdbId.Stamp, entry.Stamp);
            }
        }
    }

    internal static void AssertLines(List<string> expected, List<string> actual, string what)
    {
        for (var i = 0; i < Math.Min(expected.Count, actual.Count); i++)
        {
            if (!string.Equals(expected[i], actual[i], StringComparison.Ordinal))
                Assert.Fail($"{what} differ at line {i}:{Environment.NewLine}  expected: {expected[i]}{Environment.NewLine}  actual:   {actual[i]}");
        }

        Assert.True(expected.Count == actual.Count, $"{what}: {expected.Count} lines expected, {actual.Count} found");
    }

    internal static void AssertNoNewErrors(List<string> original, List<string> rewritten, string what)
    {
        var remaining = original.GroupBy(e => e, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var added = new List<string>();
        foreach (var error in rewritten)
        {
            if (remaining.TryGetValue(error, out var count) && count > 0)
            {
                remaining[error] = count - 1;
            }
            else
            {
                added.Add(error);
            }
        }

        Assert.True(added.Count == 0, $"{what}: {added.Count} new errors:{Environment.NewLine}{string.Join(Environment.NewLine, added.Take(50))}");
    }
}
