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

    internal string GetCacheKey() => string.Join('|', "v1", string.Join(',', Include), string.Join(',', Exclude), InstrumentComparisons, WriteMap, TraceBlocks, Symbolic);
}
