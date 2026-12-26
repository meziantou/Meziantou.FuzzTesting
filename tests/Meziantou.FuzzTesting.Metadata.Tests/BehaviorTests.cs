using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;
using Meziantou.FuzzTesting.Core;

namespace Meziantou.FuzzTesting.Metadata.Tests;

/// <summary>Runs the round-tripped code and compares what it does with the original.</summary>
public sealed class BehaviorTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData("Samples.Targets")]
    [InlineData(CompiledSample.ExternalPdbName)]
    [InlineData(CompiledSample.EmbeddedPdbName)]
    public void RoundTrippedCodeBehavesLikeTheOriginal(string name)
    {
        var assembly = TestAssemblies.Get(name);
        var directory = TestEnvironment.CreateTempDirectory(name + "-behavior");
        var outputPath = Path.Combine(directory, Path.GetFileName(assembly.Path));
        AssemblyRewriter.Rewrite(assembly.Path, outputPath);

        var expected = Run(name, CopyAlone(assembly.Path));
        var actual = Run(name, outputPath);
        output.WriteLine($"{expected.Count} results compared");
        RoundTripTests.AssertLines(expected, actual, "behavior");
    }

    [Theory]
    [InlineData(CompiledSample.ExternalPdbName)]
    [InlineData(CompiledSample.EmbeddedPdbName)]
    public void StackTracesHaveLineNumbers(string name)
    {
        var assembly = TestAssemblies.Get(name);
        AssertStackTraceHasLineNumber(CopyAlone(assembly.Path));

        var directory = TestEnvironment.CreateTempDirectory(name + "-stacktrace");
        var outputPath = Path.Combine(directory, Path.GetFileName(assembly.Path));
        AssemblyRewriter.Rewrite(assembly.Path, outputPath);
        AssertStackTraceHasLineNumber(outputPath);
    }

    /// <summary>Valid IL, that the C# compiler doesn't emit.</summary>
    [Fact]
    public void SwitchWithoutTarget()
    {
        var builder = new PersistedAssemblyBuilder(new AssemblyName("EmptySwitch"), typeof(object).Assembly);
        var type = builder.DefineDynamicModule("EmptySwitch").DefineType("C", TypeAttributes.Public);
        var il = type.DefineMethod("M", MethodAttributes.Public | MethodAttributes.Static, typeof(int), [typeof(int)]).GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);

        // ILGenerator doesn't accept an empty array of labels: the number of targets is the 4 bytes of the "nop" (0)
        il.Emit(OpCodes.Switch);
        for (var i = 0; i < sizeof(int); i++)
        {
            il.Emit(OpCodes.Nop);
        }

        il.Emit(OpCodes.Ldc_I4, 42);
        il.Emit(OpCodes.Ret);
        type.CreateType();

        var directory = TestEnvironment.CreateTempDirectory("empty-switch");
        var inputPath = Path.Combine(directory, "EmptySwitch.dll");
        var outputPath = Path.Combine(directory, "rewritten.dll");
        builder.Save(inputPath);
        AssemblyRewriter.Rewrite(inputPath, outputPath);

        var context = new AssemblyLoadContext("empty-switch", isCollectible: true);
        try
        {
            var method = context.LoadFromAssemblyPath(outputPath).GetType("C")!.GetMethod("M")!;
            Assert.Equal(42, method.Invoke(null, [0]));
        }
        finally
        {
            context.Unload();
        }
    }

    /// <summary>Copies an assembly (and its PDB) alone in a folder, so its references come from the default load context.</summary>
    internal static string CopyAlone(string path)
    {
        var directory = TestEnvironment.CreateTempDirectory(Path.GetFileNameWithoutExtension(path) + "-original");
        var copy = Path.Combine(directory, Path.GetFileName(path));
        File.Copy(path, copy);
        var pdb = Path.ChangeExtension(path, ".pdb");
        if (File.Exists(pdb))
        {
            File.Copy(pdb, Path.ChangeExtension(copy, ".pdb"));
        }

        return copy;
    }

    internal static List<string> Run(string name, string path) =>
        IsolatedLoadContext.Run(path, [], assembly => name == "Samples.Targets" ? RunSamples(assembly) : CompiledSample.Run(assembly));

    internal static void AssertStackTraceHasLineNumber(string path)
    {
        var stackTrace = IsolatedLoadContext.Run(path, [], assembly =>
        {
            var method = assembly.GetType("CompiledSample.Entry", throwOnError: true)!.GetMethod("Throw")!;
            try
            {
                method.Invoke(null, [42]);
                return "no exception";
            }
            catch (TargetInvocationException ex)
            {
                return ex.InnerException!.StackTrace ?? "";
            }
        });

        Assert.Contains("Sample.cs:line " + CompiledSample.ThrowLine.ToString(CultureInfo.InvariantCulture), stackTrace, StringComparison.Ordinal);
    }

    /// <summary>Calls the fuzz targets (not the crash ones) and the instrumentation samples on fixed inputs.</summary>
    private static List<string> RunSamples(Assembly assembly)
    {
        var results = new List<string>();
        List<byte[]> inputs = [[], "FUZZ"u8.ToArray(), "admin\0cmd:x"u8.ToArray(), [0xEF, 0xBE, 0xAD, 0xDE, 0x39, 0x05, 0, 0, 0xD6, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF]];
        var random = new Random(42);
        for (var i = 0; i < 40; i++)
        {
            var data = new byte[random.Next(0, 64)];
            random.NextBytes(data);
            inputs.Add(data);
        }

        foreach (var target in FuzzTargetDiscovery.Discover(assembly).OrderBy(t => t.FullName, StringComparer.Ordinal))
        {
            if (target.Method.DeclaringType?.Name == "CrashTargets" || target.Method.Name.StartsWith("Allocate", StringComparison.Ordinal))
                continue;

            var invoker = FuzzTargetInvoker.Create(target);
            foreach (var input in inputs)
            {
                string outcome;
                try
                {
                    invoker.InvokeAndWait(new FuzzInput(input));
                    outcome = "ok";
                }
                catch (Exception ex)
                {
                    var exception = ex is TargetInvocationException { InnerException: { } inner } ? inner : ex;
                    outcome = exception.GetType().FullName + ": " + exception.Message;
                }

                results.Add($"{target.FullName}({Convert.ToHexString(input)}) {outcome}");
            }
        }

        foreach (var typeName in new[] { "Samples.Targets.InstrumentationSamples", "Samples.Targets.SymbolicSamples" })
        {
            var type = assembly.GetType(typeName, throwOnError: true)!;
            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly).OrderBy(m => m.Name, StringComparer.Ordinal))
            {
                var parameters = method.GetParameters();
                if (method.IsSpecialName || parameters.Length == 0 || !parameters.All(p => p.ParameterType == typeof(int) || p.ParameterType == typeof(long)))
                    continue;

                foreach (var value in new long[] { -100, -3, -1, 0, 1, 2, 3, 7, 10, 42, 1000, int.MaxValue })
                {
                    var arguments = parameters.Select(p => p.ParameterType == typeof(int) ? (object)(int)value : value).ToArray();
                    results.Add($"{type.Name}.{method.Name}({value}) {CompiledSample.Invoke(() => method.Invoke(null, arguments))}");
                }
            }
        }

        return results;
    }
}
