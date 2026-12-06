using System.Reflection;
using System.Runtime.Loader;
using Meziantou.FuzzTesting.Instrumentation;

namespace Meziantou.FuzzTesting.Tests;

/// <summary>Instruments Samples.Targets once and loads it in a separate load context.</summary>
public class InstrumentedSamples : IDisposable
{
    public InstrumentedSamples()
        : this(options: null)
    {
    }

    protected InstrumentedSamples(InstrumentationOptions? options)
    {
        Directory = System.IO.Directory.CreateTempSubdirectory("fuzz-instrumentation-").FullName;
        var source = typeof(Samples.Targets.InstrumentationSamples).Assembly.Location;
        var output = Path.Combine(Directory, Path.GetFileName(source));
        Result = new AssemblyInstrumenter().InstrumentAssembly(source, output, options);
        LoadContext = new IsolatedLoadContext(Directory);
        Assembly = LoadContext.LoadFromAssemblyPath(output);
        MapPath = Path.ChangeExtension(output, null) + InstrumentationMap.FileExtension;
        InstrumentedPath = output;
    }

    public string Directory { get; }

    public string InstrumentedPath { get; }

    public string MapPath { get; }

    public AssemblyInstrumentationResult Result { get; }

    public AssemblyLoadContext LoadContext { get; }

    public Assembly Assembly { get; }

    public void Dispose()
    {
        GC.SuppressFinalize(this);
        LoadContext.Unload();
        try
        {
            System.IO.Directory.Delete(Directory, recursive: true);
        }
        catch (IOException)
        {
            // The assembly may still be loaded
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Loads assemblies from a directory, except the fuzzing assemblies that are shared with the test.</summary>
    public sealed class IsolatedLoadContext(string directory) : AssemblyLoadContext(isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName assemblyName)
        {
            if (assemblyName.Name is "Meziantou.FuzzTesting.Runtime" or "Meziantou.FuzzTesting.Abstractions")
                return null;

            var path = Path.Combine(directory, assemblyName.Name + ".dll");
            return File.Exists(path) ? LoadFromAssemblyPath(path) : null;
        }
    }
}

/// <summary>Samples.Targets instrumented for concolic execution.</summary>
public sealed class SymbolicInstrumentedSamples : InstrumentedSamples
{
    public SymbolicInstrumentedSamples()
        : base(new InstrumentationOptions { Symbolic = true })
    {
    }
}
