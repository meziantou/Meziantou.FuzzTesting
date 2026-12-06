using System.Reflection;
using Meziantou.FuzzTesting.Core;
using Meziantou.FuzzTesting.Engine;
using Xunit;
using Xunit.Sdk;
using Xunit.v3;

namespace Meziantou.FuzzTesting.Xunit;

/// <summary>
/// A theory that runs the inputs of a fuzz target as test cases, one per input: the files of
/// <c>Regressions/&lt;target&gt;/</c> and <c>Corpus/&lt;target&gt;/</c> (copied to the output by the package), and
/// the <see cref="FuzzSeedAttribute"/> values. The test method takes a <see cref="FuzzRegressionCase"/> and calls
/// <see cref="FuzzRegressionCase.Run"/>.
/// </summary>
/// <example>
/// <code>
/// public class ParserFuzzTests
/// {
///     [FuzzRegressionTheory(typeof(ParserTargets), nameof(ParserTargets.Parse))]
///     public void Regressions(FuzzRegressionCase c) => c.Run();
/// }
/// </code>
/// </example>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class FuzzRegressionTheoryAttribute : TheoryAttribute, IDataAttribute
{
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

    /// <summary>The name of the fuzz target method.</summary>
    public string TargetMethodName { get; }

    /// <summary>The directory of the regression inputs, containing a folder per target. Relative paths are relative to the test output directory.</summary>
    public string RegressionsDirectory { get; set; } = FuzzProjectLayout.RegressionsFolderName;

    /// <summary>The directory of the seed inputs, containing a folder per target. Relative paths are relative to the test output directory.</summary>
    public string CorpusDirectory { get; set; } = FuzzProjectLayout.CorpusFolderName;

    /// <summary>Run the inputs of <see cref="CorpusDirectory"/>. Default: <see langword="true"/>.</summary>
    public bool IncludeCorpus { get; set; } = true;

    /// <summary>Run the <see cref="FuzzSeedAttribute"/> values. Default: <see langword="true"/>.</summary>
    public bool IncludeSeeds { get; set; } = true;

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
        var target = FuzzRegressionCase.FindTarget(TargetType, TargetMethodName);
        var cases = new List<FuzzRegressionCase>();
        AddFiles(cases, target, FuzzRegressionCase.Sources.Regression, RegressionsDirectory);
        if (IncludeCorpus)
        {
            AddFiles(cases, target, FuzzRegressionCase.Sources.Corpus, CorpusDirectory);
        }

        if (IncludeSeeds)
        {
            for (var i = 0; i < target.Seeds.Count; i++)
            {
                cases.Add(FuzzRegressionCase.ForSeed(TargetType, TargetMethodName, target.Name, i, target.Seeds[i], OutOfProcess));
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

    private void AddFiles(List<FuzzRegressionCase> cases, FuzzTargetDescriptor target, string source, string directory)
    {
        // The folder of the target name, and the folder of the method when the target has another name: "dotnet fuzz
        // promote" uses the one of the name given to --target
        foreach (var folderName in FuzzProjectLayout.GetTargetFolderNames(target.Name, target.FullName))
        {
            var baseDirectory = Path.Combine(Path.GetFullPath(directory, AppContext.BaseDirectory), folderName);
            foreach (var file in FuzzProjectLayout.EnumerateInputFiles(baseDirectory))
            {
                cases.Add(FuzzRegressionCase.ForFile(TargetType, TargetMethodName, target.Name, source, file, Path.GetRelativePath(baseDirectory, file).Replace(Path.DirectorySeparatorChar, '/'), OutOfProcess));
            }
        }
    }
}
