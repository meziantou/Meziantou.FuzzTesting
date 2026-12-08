using Meziantou.FuzzTesting.Instrumentation;

namespace Meziantou.FuzzTesting.Metadata.Tests;

/// <summary>Instruments assemblies for fuzzing (coverage, comparisons, state transitions) and checks the IL with ILVerify.</summary>
public sealed class InstrumentationVerificationTests(ITestOutputHelper output)
{
    private static readonly string[] AssemblyNames = ["Samples.Targets", "Newtonsoft.Json (NuGet)", "FSharp.Core (NuGet)", "Mono.Cecil (NuGet)", CompiledSample.ExternalPdbName];

    public static TheoryData<string, bool> Assemblies
    {
        get
        {
            var data = new TheoryData<string, bool>();
            foreach (var name in AssemblyNames)
            {
                data.Add(name, false);
                data.Add(name, true);
            }

            return data;
        }
    }

    /// <param name="name">The assembly.</param>
    /// <param name="symbolic">Instruments for concolic execution (symbolic expressions) instead of coverage.</param>
    [Theory]
    [MemberData(nameof(Assemblies))]
    public void InstrumentedCode_IsVerifiable(string name, bool symbolic)
    {
        var assembly = TestAssemblies.Get(name);
        var directory = TestEnvironment.CreateTempDirectory(name + (symbolic ? "-symbolic" : "-instrumented"));
        var outputPath = Path.Combine(directory, Path.GetFileName(assembly.Path));
        var options = symbolic ? new InstrumentationOptions { WriteMap = true, Symbolic = true } : new InstrumentationOptions { WriteMap = true };
        var result = new AssemblyInstrumenter().InstrumentAssembly(assembly.Path, outputPath, options);
        var map = InstrumentationMap.Load(Path.ChangeExtension(outputPath, null) + InstrumentationMap.FileExtension);
        output.WriteLine($"{name}: {result.BlockCount} blocks, {result.ComparisonCount} comparisons, {map.States.Count} state stores");
        Assert.True(result.IsInstrumented);

        var originalErrors = IlVerifier.Verify(assembly.Path, assembly.ProbeDirectories);
        var instrumentedErrors = IlVerifier.Verify(outputPath, [Path.GetDirectoryName(assembly.Path)!, .. assembly.ProbeDirectories]);
        output.WriteLine($"ILVerify: {originalErrors.Count} errors in the original, {instrumentedErrors.Count} in the instrumented copy");

        // ILVerify reports every ldloc in a method without InitLocals (SkipLocalsInit): the temporaries of the
        // instrumentation are stored before they are loaded, and InitLocals is kept as is (see InsertionTests).
        var skipLocalsInit = InsertionTests.SkipLocalsInitMethods(assembly.Path);
        instrumentedErrors.RemoveAll(error => error.EndsWith(" InitLocals", StringComparison.Ordinal) && skipLocalsInit.Contains(error[..10]));
        originalErrors.RemoveAll(error => error.EndsWith(" InitLocals", StringComparison.Ordinal) && skipLocalsInit.Contains(error[..10]));
        RoundTripTests.AssertNoNewErrors(originalErrors, instrumentedErrors, "ILVerify");
    }
}
