using Meziantou.FuzzTesting.Xunit;

namespace SelfFuzz;

/// <summary>Runs the seeds and the inputs of <c>Regressions/</c> with the other tests, without fuzzing.</summary>
public sealed class RegressionTests
{
    [FuzzRegressionTheory(typeof(GlobTargets), OneCasePerTarget = true)]
    public void Glob(FuzzRegressionCase c) => c.Run();

    [FuzzRegressionTheory(typeof(RegexGeneratorTargets), OneCasePerTarget = true)]
    public void RegexGenerator(FuzzRegressionCase c) => c.Run();

    [FuzzRegressionTheory(typeof(SolverTargets), OneCasePerTarget = true)]
    public void Solver(FuzzRegressionCase c) => c.Run();

    [FuzzRegressionTheory(typeof(WordDictionaryTargets), OneCasePerTarget = true)]
    public void WordDictionary(FuzzRegressionCase c) => c.Run();
}
