using System.ComponentModel;

namespace Meziantou.FuzzTesting.Runtime;

/// <summary>Added to assemblies instrumented by Meziantou.FuzzTesting, so they are not instrumented twice.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = false)]
public sealed class FuzzingInstrumentedAttribute : Attribute
{
}
