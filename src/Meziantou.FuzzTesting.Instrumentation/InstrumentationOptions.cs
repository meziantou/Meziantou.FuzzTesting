namespace Meziantou.FuzzTesting.Instrumentation;

public sealed class InstrumentationOptions
{
    /// <summary>
    /// Glob patterns (<c>*</c> and <c>?</c>) matched against assembly names of assemblies to instrument in addition to the user code
    /// (the projects listed in the <c>.deps.json</c> file of the target). Use it to instrument dependencies. A framework assembly
    /// (<c>System.*</c>, <c>Microsoft.*</c>, ...) is instrumented only when the pattern names it explicitly (<c>System.Text.Json</c>, <c>Microsoft.Extensions.*</c>).
    /// </summary>
    public IList<string> Include { get; } = [];

    /// <summary>Glob patterns matched against assembly names of assemblies not to instrument.</summary>
    public IList<string> Exclude { get; } = [];

    /// <summary>Instrument comparisons (integer comparisons, switches, string and span comparison methods) for the cmp log.</summary>
    public bool InstrumentComparisons { get; set; } = true;

    /// <summary>
    /// Record the transitions of the state variables (the fields and locals of an enum type, except <c>[Flags]</c>) as
    /// extra features: a new transition is new coverage.
    /// </summary>
    public bool InstrumentStates { get; set; } = true;

    /// <summary>
    /// Also record the blocks that run in a bitmap (one bit per block), for coverage reports. Slower; not used for fuzzing.
    /// </summary>
    public bool TraceBlocks { get; set; }

    /// <summary>
    /// Instrument for concolic execution instead of coverage: integer operations and branches are tracked symbolically
    /// (see <c>Meziantou.FuzzTesting.Runtime.Symbolic</c>). Much slower; used to explore the paths of selected inputs.
    /// </summary>
    public bool Symbolic { get; set; }

    /// <summary>Write a <c>.fuzzmap.json</c> file next to each instrumented assembly.</summary>
    public bool WriteMap { get; set; } = true;

    /// <summary>
    /// The folders of the shared frameworks the target runs on (e.g. <c>shared/Microsoft.NETCore.App/10.0.0</c>). A framework assembly that an
    /// <see cref="Include"/> pattern names explicitly and that isn't in the target folder is instrumented from there into the output folder:
    /// the target load context loads the instrumented copy instead of the shared one.
    /// </summary>
    public IList<string> FrameworkDirectories { get; } = [];

    /// <summary>
    /// The assemblies the target load context loads from the target folder that the comparison wrappers also use (e.g. <c>System.Text.Json</c>
    /// when it is instrumented): their types are not the types of the wrappers (loaded in the default context), so the calls taking them are not redirected.
    /// </summary>
    internal ISet<string> IsolatedAssemblies { get; } = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);

    internal string GetCacheKey() => string.Join('|', "v2", string.Join(',', Include), string.Join(',', Exclude), InstrumentComparisons, InstrumentStates, WriteMap, TraceBlocks, Symbolic, string.Join(',', IsolatedAssemblies));

    /// <summary>Returns a copy of the options.</summary>
    public InstrumentationOptions Clone()
    {
        var clone = new InstrumentationOptions
        {
            InstrumentComparisons = InstrumentComparisons,
            InstrumentStates = InstrumentStates,
            TraceBlocks = TraceBlocks,
            Symbolic = Symbolic,
            WriteMap = WriteMap,
        };

        foreach (var item in Include)
        {
            clone.Include.Add(item);
        }

        foreach (var item in Exclude)
        {
            clone.Exclude.Add(item);
        }

        foreach (var item in FrameworkDirectories)
        {
            clone.FrameworkDirectories.Add(item);
        }

        foreach (var item in IsolatedAssemblies)
        {
            clone.IsolatedAssemblies.Add(item);
        }

        return clone;
    }
}
