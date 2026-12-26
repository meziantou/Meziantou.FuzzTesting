using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Meziantou.FuzzTesting.Runtime;

namespace SelfFuzz;

/// <summary>What a run of a generated program does: its result or its exception, and the static fields at the end.</summary>
internal sealed record IlProgramResult(long Result, string? Exception, int StaticInt, long StaticLong, int StaticEnum, long Hash, int Fuel, string Array);

/// <summary>Loads and runs the assemblies of <see cref="IlProgram"/>.</summary>
internal static class IlProgramRunner
{
    private const int Fuel = 1000;

    public static IlProgramResult Run(byte[] image, IlProgramArguments arguments, int[]? symbolicArguments = null)
    {
        var context = new ProgramLoadContext();
        try
        {
            using var stream = new MemoryStream(image);
            var type = context.LoadFromStream(stream).GetType("P", throwOnError: true)!;

            // Now: the program could catch the InvalidProgramException of a function it calls
            const BindingFlags All = BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;
            foreach (var method in type.GetMethods(All).Cast<MethodBase>().Concat(type.GetConstructors(All)))
            {
                if (!method.IsGenericMethodDefinition)
                {
                    RuntimeHelpers.PrepareMethod(method.MethodHandle);
                }
            }

            type.GetField("Fuel")!.SetValue(null, Fuel);
            var main = type.GetMethod("Main")!.CreateDelegate<Func<int, long, double, string, long>>();
            var result = 0L;
            string? exception = null;
            if (symbolicArguments is not null)
            {
                Symbolic.SetArguments(symbolicArguments, Symbolic.GetMethodKey("Main", symbolicArguments.Length));
            }

            try
            {
                result = main(arguments.Int32, arguments.Int64, arguments.Double, arguments.String);
            }
            catch (Exception ex)
            {
                exception = ex.GetType() + ": " + ex.Message;
            }

            return new IlProgramResult(
                result,
                exception,
                (int)type.GetField("SI")!.GetValue(null)!,
                (long)type.GetField("SL")!.GetValue(null)!,
                Convert.ToInt32(type.GetField("SE")!.GetValue(null), System.Globalization.CultureInfo.InvariantCulture),
                (long)type.GetField("Hash")!.GetValue(null)!,
                (int)type.GetField("Fuel")!.GetValue(null)!,
                string.Join(",", (int[]?)type.GetField("SA")!.GetValue(null) ?? []));
        }
        finally
        {
            context.Unload();
        }
    }

    /// <summary>The instrumented programs call the hooks of this assembly: the ones under test, not the ones of the fuzzer.</summary>
    private sealed class ProgramLoadContext() : AssemblyLoadContext(IlProgram.AssemblyName, isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName assemblyName)
            => assemblyName.Name == typeof(Coverage).Assembly.GetName().Name ? typeof(Coverage).Assembly : null;
    }
}

internal sealed record IlProgramArguments(int Int32, long Int64, double Double, string String);
