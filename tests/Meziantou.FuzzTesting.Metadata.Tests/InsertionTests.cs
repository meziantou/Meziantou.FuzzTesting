using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace Meziantou.FuzzTesting.Metadata.Tests;

/// <summary>Inserts a probe at every basic block start and checks the result.</summary>
public sealed class InsertionTests(ITestOutputHelper output)
{
    public static TheoryData<string> Assemblies => TestAssemblies.All();

    /// <summary>The most demanding probe (it also extends the local signature) on every assembly: structure, ILVerify and JIT.</summary>
    [Theory]
    [MemberData(nameof(Assemblies))]
    public void InsertProbes(string name)
    {
        var assembly = TestAssemblies.Get(name);
        var (outputPath, inserter, result) = Rewrite(assembly, ProbeKind.CallThroughLocal);
        output.WriteLine($"{name}: {inserter.ProbeCount} probes inserted, max stack higher than the original in {result.MaxStackHigherThanOriginal} bodies");
        foreach (var warning in result.Warnings)
        {
            output.WriteLine("warning: " + warning);
        }

        Assert.True(inserter.ProbeCount > 0);
        VerifyStructure(assembly.Path, outputPath, inserter);

        var originalErrors = IlVerifier.Verify(assembly.Path, assembly.ProbeDirectories);
        var rewrittenErrors = IlVerifier.Verify(outputPath, [Path.GetDirectoryName(assembly.Path)!, .. assembly.ProbeDirectories]);
        output.WriteLine($"ILVerify: {originalErrors.Count} errors in the original, {rewrittenErrors.Count} in the copy");

        // ILVerify reports every ldloc in a method without InitLocals (SkipLocalsInit). The probe stores the local before
        // loading it, and InitLocals is kept as is (setting it would zero the stackalloc buffers), so these are expected.
        var skipLocalsInit = SkipLocalsInitMethods(assembly.Path);
        var ignored = rewrittenErrors.RemoveAll(error => error.EndsWith(" InitLocals", StringComparison.Ordinal) && skipLocalsInit.Contains(error[..10]));
        originalErrors.RemoveAll(error => error.EndsWith(" InitLocals", StringComparison.Ordinal) && skipLocalsInit.Contains(error[..10]));
        output.WriteLine($"ILVerify: {ignored} InitLocals errors ignored in SkipLocalsInit methods");
        RoundTripTests.AssertNoNewErrors(originalErrors, rewrittenErrors, "ILVerify");

        var originalLoad = LoadCheck.Load(assembly.Path, assembly.ProbeDirectories, maxCompiledMethods: 20_000);
        var rewrittenLoad = LoadCheck.Load(outputPath, [Path.GetDirectoryName(assembly.Path)!, .. assembly.ProbeDirectories], maxCompiledMethods: 20_000);
        RoundTripTests.AssertLines(originalLoad.Members, rewrittenLoad.Members, "members");
        RoundTripTests.AssertNoNewErrors(originalLoad.Failures, rewrittenLoad.Failures, "load");
        Assert.Equal(originalLoad.CompiledMethods, rewrittenLoad.CompiledMethods);
    }

    public static TheoryData<string, string> RunnableAssemblies()
    {
        var data = new TheoryData<string, string>();
        foreach (var kind in Enum.GetNames<ProbeKind>())
        {
            data.Add("Samples.Targets", kind);
            data.Add(CompiledSample.ExternalPdbName, kind);
            data.Add(CompiledSample.EmbeddedPdbName, kind);
        }

        return data;
    }

    /// <summary>The instrumented methods still run and behave like the original ones.</summary>
    [Theory]
    [MemberData(nameof(RunnableAssemblies))]
    public void InstrumentedCodeBehavesLikeTheOriginal(string name, string probeKind)
    {
        var kind = Enum.Parse<ProbeKind>(probeKind);
        var assembly = TestAssemblies.Get(name);
        var (outputPath, inserter, _) = Rewrite(assembly, kind);
        var stats = VerifyStructure(assembly.Path, outputPath, inserter);
        output.WriteLine(stats.ToString());
        if (name != "Samples.Targets")
        {
            Assert.True(kind == ProbeKind.Nop || stats.WidenedBranches > 0, "The sample has short branches that must be widened");
            Assert.True(stats.OffsetCustomDebugInformation > 0, "The sample has async methods");
        }

        var originalCopy = BehaviorTests.CopyAlone(assembly.Path);
        var hitsBefore = Probe.Count;
        var expected = BehaviorTests.Run(name, originalCopy);
        Assert.Equal(hitsBefore, Probe.Count);
        var actual = BehaviorTests.Run(name, outputPath);
        RoundTripTests.AssertLines(expected, actual, "behavior");
        if (kind != ProbeKind.Nop)
        {
            Assert.True(Probe.Count > hitsBefore, "The probes were not called");
        }

        if (name != "Samples.Targets")
        {
            BehaviorTests.AssertStackTraceHasLineNumber(outputPath);
        }
    }

    internal static HashSet<string> SkipLocalsInitMethods(string path)
    {
        using var peReader = new PEReader(File.OpenRead(path));
        var reader = peReader.GetMetadataReader();
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var handle in reader.MethodDefinitions)
        {
            var method = reader.GetMethodDefinition(handle);
            if (method.RelativeVirtualAddress != 0 && !peReader.GetMethodBody(method.RelativeVirtualAddress).LocalVariablesInitialized)
            {
                result.Add($"0x{System.Reflection.Metadata.Ecma335.MetadataTokens.GetToken(handle):X8}");
            }
        }

        return result;
    }

    private static (string OutputPath, ProbeInserter Inserter, RewriteResult Result) Rewrite(TestAssembly assembly, ProbeKind kind)
    {
        var directory = TestEnvironment.CreateTempDirectory(assembly.Name + "-" + kind);
        var outputPath = Path.Combine(directory, Path.GetFileName(assembly.Path));
        var inserter = new ProbeInserter(kind);
        var result = AssemblyRewriter.Rewrite(assembly.Path, outputPath, new RewriterOptions { Handler = inserter });
        return (outputPath, inserter, result);
    }

    private static InsertionStats VerifyStructure(string originalPath, string rewrittenPath, ProbeInserter inserter)
    {
        using var original = new PEReader(File.OpenRead(originalPath));
        using var rewritten = new PEReader(File.OpenRead(rewrittenPath));
        using var originalPdb = MetadataDump.OpenPdb(original, originalPath);
        using var rewrittenPdb = MetadataDump.OpenPdb(rewritten, rewrittenPath);
        if (rewrittenPdb is not null)
        {
            RoundTripTests.AssertPdbMatches(rewritten, rewrittenPdb.GetMetadataReader());
        }

        return InsertionVerifier.Verify(original, rewritten, inserter, originalPdb?.GetMetadataReader(), rewrittenPdb?.GetMetadataReader());
    }
}
