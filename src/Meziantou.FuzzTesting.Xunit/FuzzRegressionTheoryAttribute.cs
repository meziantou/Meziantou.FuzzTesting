using System.Reflection;
using Meziantou.FuzzTesting.Core;
using Meziantou.FuzzTesting.Engine;
using Xunit;
using Xunit.Sdk;
using Xunit.v3;

namespace Meziantou.FuzzTesting.Xunit;

/// <summary>
/// A theory that runs the inputs of one or several fuzz targets as test cases, one per input (or one per target, see
/// <see cref="OneCasePerTarget"/>): the files of <c>Regressions/&lt;Type.Method&gt;/</c> and
/// <c>Corpus/&lt;Type.Method&gt;/</c> (copied to the output by the package), and the seeds defined in code
/// (<see cref="FuzzSeedAttribute"/>, <see cref="FuzzSeedSourceAttribute"/>, <see cref="FuzzTargetDefinition.Seeds"/>). The test method takes a <see cref="FuzzRegressionCase"/> and calls
/// <see cref="FuzzRegressionCase.Run"/>.
/// </summary>
/// <example>
/// <code>
/// public class ParserFuzzTests
/// {
///     [FuzzRegressionTheory(typeof(ParserTargets), nameof(ParserTargets.Parse))]
///     public void Regressions(FuzzRegressionCase c) => c.Run();
///
///     // All the targets of a type, private methods included
///     [FuzzRegressionTheory(typeof(CsvTargets), OneCasePerTarget = true)]
///     public void CsvRegressions(FuzzRegressionCase c) => c.Run();
/// }
/// </code>
/// </example>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class FuzzRegressionTheoryAttribute : TheoryAttribute, IDataAttribute
{
    /// <summary>Runs the inputs of all the targets declared by a type: its methods marked with <see cref="FuzzTargetAttribute"/>, and the targets of its providers.</summary>
    /// <param name="targetType">The type declaring the fuzz targets.</param>
    public FuzzRegressionTheoryAttribute(Type targetType)
    {
        ArgumentNullException.ThrowIfNull(targetType);
        TargetType = targetType;
        SkipTestWithoutData = true;
    }

    /// <param name="targetType">The type declaring the fuzz target.</param>
    /// <param name="targetMethodName">
    /// The name of the method marked with <see cref="FuzzTargetAttribute"/>, of the member marked with
    /// <see cref="FuzzTargetProviderAttribute"/> (all its targets), or of one of the targets of the providers of the type.
    /// </param>
    public FuzzRegressionTheoryAttribute(Type targetType, string targetMethodName)
    {
        ArgumentNullException.ThrowIfNull(targetType);
        ArgumentException.ThrowIfNullOrEmpty(targetMethodName);
        TargetType = targetType;
        TargetMethodName = targetMethodName;
        SkipTestWithoutData = true;
    }

    /// <summary>The type declaring the fuzz target.</summary>
    public Type TargetType { get; }

    /// <summary>
    /// The name of the fuzz target method, of the provider, or of the target of a provider. <see langword="null"/>: all the
    /// targets of <see cref="TargetType"/>.
    /// </summary>
    public string? TargetMethodName { get; }

    /// <summary>The directory of the regression inputs, containing a folder per target. Relative paths are relative to the test output directory.</summary>
    public string RegressionsDirectory { get; set; } = FuzzProjectLayout.RegressionsFolderName;

    /// <summary>The directory of the seed inputs, containing a folder per target. Relative paths are relative to the test output directory.</summary>
    public string CorpusDirectory { get; set; } = FuzzProjectLayout.CorpusFolderName;

    /// <summary>Run the inputs of <see cref="CorpusDirectory"/>. Default: <see langword="true"/>.</summary>
    public bool IncludeCorpus { get; set; } = true;

    /// <summary>Run the seeds defined in code: <see cref="FuzzSeedAttribute"/>, <see cref="FuzzSeedSourceAttribute"/>, and the <see cref="FuzzTargetDefinition.Seeds"/> of the targets of a provider. Default: <see langword="true"/>.</summary>
    public bool IncludeSeeds { get; set; } = true;

    /// <summary>
    /// Create one test case per target, that runs all its inputs and reports all the ones that fail, instead of one test case per
    /// input. The seeds of a target are enumerated when its test case runs, not when the tests are discovered: use it for the
    /// targets with many seeds. Default: <see langword="false"/>.
    /// </summary>
    public bool OneCasePerTarget { get; set; }

    /// <summary>
    /// Fail when an input is longer than the maximum length of its target (<see cref="FuzzTargetAttribute.MaxLength"/>,
    /// <see cref="FuzzTargetDefinition.MaxLength"/>, 4096 by default): the fuzzer truncates it, so it doesn't start from this
    /// input. Default: <see langword="true"/>.
    /// </summary>
    public bool CheckMaxLength { get; set; } = true;

    /// <summary>
    /// Run all the inputs in an agent process, with the limits of the target. By default, only the regressions whose
    /// crash kills the process (stack overflow, out of memory, fail fast...) or is detected by the agent (timeout,
    /// large allocation) run out of process; the other inputs run in the test process.
    /// </summary>
    public bool OutOfProcess { get; set; }

    bool? IDataAttribute.Explicit => null;

    string? IDataAttribute.Label => null;

    string? IDataAttribute.Skip => null;

    Type? IDataAttribute.SkipType => null;

    string? IDataAttribute.SkipUnless => null;

    string? IDataAttribute.SkipWhen => null;

    string? IDataAttribute.TestDisplayName => null;

    int? IDataAttribute.Timeout => null;

    string[]? IDataAttribute.Traits => null;

    /// <summary>Returns the test cases.</summary>
    public IReadOnlyList<FuzzRegressionCase> GetCases()
    {
        var cases = new List<FuzzRegressionCase>();
        foreach (var target in FuzzRegressionCase.FindTargets(TargetType, TargetMethodName))
        {
            var targetCase = FuzzRegressionCase.ForTarget(
                target,
                Path.GetFullPath(RegressionsDirectory, AppContext.BaseDirectory),
                IncludeCorpus ? Path.GetFullPath(CorpusDirectory, AppContext.BaseDirectory) : null,
                IncludeSeeds,
                OutOfProcess,
                CheckMaxLength);
            if (OneCasePerTarget)
            {
                cases.Add(targetCase);
            }
            else
            {
                cases.AddRange(targetCase.GetInputCases(target));
            }
        }

        return cases;
    }

    ValueTask<IReadOnlyCollection<ITheoryDataRow>> IDataAttribute.GetData(MethodInfo testMethod, DisposalTracker disposalTracker)
    {
        IReadOnlyCollection<ITheoryDataRow> rows = [.. GetCases().Select(c => new TheoryDataRow<FuzzRegressionCase>(c))];
        return ValueTask.FromResult(rows);
    }

    bool IDataAttribute.SupportsDiscoveryEnumeration() => true;
}
