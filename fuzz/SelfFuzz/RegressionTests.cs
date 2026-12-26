using Meziantou.FuzzTesting.Xunit;

namespace SelfFuzz;

/// <summary>Runs the seeds and the inputs of <c>Regressions/</c> with the other tests, without fuzzing.</summary>
public sealed class RegressionTests
{
    [FuzzRegressionTheory(typeof(GlobTargets), OneCasePerTarget = true)]
    public void Glob(FuzzRegressionCase c) => c.Run();

    [FuzzRegressionTheory(typeof(RegexGeneratorTargets), OneCasePerTarget = true)]
    public void RegexGenerator(FuzzRegressionCase c) => c.Run();

    [FuzzRegressionTheory(typeof(RewriterTargets), OneCasePerTarget = true)]
    public void Rewriter(FuzzRegressionCase c) => c.Run();

    [FuzzRegressionTheory(typeof(SolverTargets), OneCasePerTarget = true)]
    public void Solver(FuzzRegressionCase c) => c.Run();

    [FuzzRegressionTheory(typeof(WordDictionaryTargets), OneCasePerTarget = true)]
    public void WordDictionary(FuzzRegressionCase c) => c.Run();

    [FuzzRegressionTheory(typeof(InputFieldsTargets), OneCasePerTarget = true)]
    public void InputFields(FuzzRegressionCase c) => c.Run();

    [FuzzRegressionTheory(typeof(InputToStateTargets), OneCasePerTarget = true)]
    public void InputToState(FuzzRegressionCase c) => c.Run();

    [FuzzRegressionTheory(typeof(MutatorTargets), OneCasePerTarget = true)]
    public void Mutator(FuzzRegressionCase c) => c.Run();

    [FuzzRegressionTheory(typeof(ParseHookTargets), OneCasePerTarget = true)]
    public void ParseHook(FuzzRegressionCase c) => c.Run();

    [FuzzRegressionTheory(typeof(RegexHookTargets), OneCasePerTarget = true)]
    public void RegexHook(FuzzRegressionCase c) => c.Run();

    [FuzzRegressionTheory(typeof(StringHookTargets), OneCasePerTarget = true)]
    public void StringHook(FuzzRegressionCase c) => c.Run();

    [FuzzRegressionTheory(typeof(StringReadLayoutTargets), OneCasePerTarget = true)]
    public void StringReadLayout(FuzzRegressionCase c) => c.Run();

    [FuzzRegressionTheory(typeof(CollectionHookTargets), OneCasePerTarget = true)]
    public void CollectionHook(FuzzRegressionCase c) => c.Run();

    [FuzzRegressionTheory(typeof(ConcolicTargets), OneCasePerTarget = true)]
    public void Concolic(FuzzRegressionCase c) => c.Run();

    [FuzzRegressionTheory(typeof(CoverageTriageTargets), OneCasePerTarget = true)]
    public void CoverageTriage(FuzzRegressionCase c) => c.Run();

    [FuzzRegressionTheory(typeof(JsonHookTargets), OneCasePerTarget = true)]
    public void JsonHook(FuzzRegressionCase c) => c.Run();

    [FuzzRegressionTheory(typeof(ValueHookTargets), OneCasePerTarget = true)]
    public void ValueHook(FuzzRegressionCase c) => c.Run();

    [FuzzRegressionTheory(typeof(XmlHookTargets), OneCasePerTarget = true)]
    public void XmlHook(FuzzRegressionCase c) => c.Run();
}
