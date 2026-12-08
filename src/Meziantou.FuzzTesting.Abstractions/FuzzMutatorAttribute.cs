namespace Meziantou.FuzzTesting;

/// <summary>
/// Mutates the inputs of a fuzz target with a custom <see cref="IFuzzMutator"/>. Put it on the target method, or on its
/// class to use the mutator for all the targets of the class (the attribute of the method wins).
/// </summary>
/// <example>
/// <code>
/// [FuzzTarget]
/// [FuzzMutator(typeof(JsonMutator))]
/// public static void Parse(string json) => MyJsonParser.Parse(json);
/// </code>
/// </example>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class FuzzMutatorAttribute : Attribute
{
    public FuzzMutatorAttribute(Type mutatorType)
    {
        ArgumentNullException.ThrowIfNull(mutatorType);
        MutatorType = mutatorType;
    }

    /// <summary>The type implementing <see cref="IFuzzMutator"/>.</summary>
    public Type MutatorType { get; }

    /// <summary>
    /// The fraction of the mutations done by the custom mutator, between 0 and 1; the fuzzer does the others. 1: only
    /// the custom mutator changes the inputs. Default: 0.5.
    /// </summary>
    public double Probability { get; set; } = 0.5;
}
