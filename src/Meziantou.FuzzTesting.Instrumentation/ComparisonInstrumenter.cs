using Mono.Cecil;

namespace Meziantou.FuzzTesting.Instrumentation;

/// <summary>Adds calls to the cmp log before comparisons.</summary>
internal sealed class ComparisonInstrumenter
{
    private readonly MethodDefinition _method;
    private readonly RuntimeReferences _references;
    private readonly Guid _mvid;
    private readonly string _methodName;

    public ComparisonInstrumenter(MethodDefinition method, RuntimeReferences references, Guid mvid, string methodName)
    {
        _method = method;
        _references = references;
        _mvid = mvid;
        _methodName = methodName;
    }

    public void Instrument(InstrumentationMap map)
    {
        // Implemented with the cmp log support
        _ = map;
        _ = _method;
        _ = _references;
        _ = _mvid;
        _ = _methodName;
    }
}
