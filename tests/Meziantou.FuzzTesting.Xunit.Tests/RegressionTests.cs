using Meziantou.FuzzTesting.Engine;
using Xunit.Sdk;

namespace Meziantou.FuzzTesting.Xunit.Tests;

public sealed class RegressionTests
{
    // How users run the inputs of their targets: one test case per input
    [FuzzRegressionTheory(typeof(SampleTargets), nameof(SampleTargets.ParseNumber))]
    public void ParseNumber(FuzzRegressionCase c) => c.Run();

    [FuzzRegressionTheory(typeof(SampleTargets), nameof(SampleTargets.ParseNested))]
    public void ParseNested(FuzzRegressionCase c) => c.Run();

    [FuzzRegressionTheory(typeof(SampleTargets), nameof(SampleTargets.ComputeChecksum))]
    public void Checksum(FuzzRegressionCase c) => c.Run();

    [Fact]
    public void Cases_OfANamedTarget_AreInTheFolderOfTheMethod()
    {
        // The folders are Type.Method, whatever the name of the target. The corpus file is named *.cs: it is an input,
        // not a source file of the project (it doesn't compile).
        var cases = GetCases(nameof(SampleTargets.ComputeChecksum));
        Assert.Equal(
        [
            "Checksum/exception-1a2b3c4d5e6f7081",
            "Checksum/Corpus/not-compiled.cs",
            "Checksum/[FuzzSeed] GET /\\r\\n\\t\\0",
        ], cases.Select(c => c.ToString()));
    }

    [Fact]
    public void Cases_OfTargetsWithTheSameMethodName_AreSeparate()
    {
        // OtherTargets.ParseNumber has no inputs: the ones of SampleTargets.ParseNumber are not its inputs
        Assert.Empty(new FuzzRegressionTheoryAttribute(typeof(OtherTargets), nameof(OtherTargets.ParseNumber)).GetCases());
    }

    [Fact]
    public void Cases_IncludeRegressionsCorpusAndSeeds()
    {
        var cases = GetCases(nameof(SampleTargets.ParseNumber));
        Assert.Equal(
        [
            "ParseNumber/exception-5b0d3c1e9a7f2468",
            "ParseNumber/Corpus/sample-invalid",
            "ParseNumber/Corpus/sample-positive",
            "ParseNumber/[FuzzSeed] 42",
            "ParseNumber/[FuzzSeed] negative",
        ], cases.Select(c => c.ToString()));
    }

    [Fact]
    public void Cases_CanBeFiltered()
    {
        var attribute = new FuzzRegressionTheoryAttribute(typeof(SampleTargets), nameof(SampleTargets.ParseNumber)) { IncludeCorpus = false, IncludeSeeds = false };
        Assert.Equal(["ParseNumber/exception-5b0d3c1e9a7f2468"], attribute.GetCases().Select(c => c.ToString()));
    }

    [Fact]
    public void Cases_RunInProcess_UnlessTheCrashKillsTheProcess()
    {
        var exception = Assert.Single(GetCases(nameof(SampleTargets.ParseNumber)), c => c.FilePath is not null && c.CrashKind is not null);
        Assert.Equal(CrashKind.Exception, exception.CrashKind);
        Assert.False(exception.RunsOutOfProcess);

        var stackOverflow = Assert.Single(GetCases(nameof(SampleTargets.ParseNested)));
        Assert.Equal(CrashKind.StackOverflow, stackOverflow.CrashKind);
        Assert.True(stackOverflow.RunsOutOfProcess);

        var forced = new FuzzRegressionTheoryAttribute(typeof(SampleTargets), nameof(SampleTargets.ParseNumber)) { OutOfProcess = true };
        Assert.All(forced.GetCases(), c => Assert.True(c.RunsOutOfProcess));
    }

    [Fact]
    public void Cases_PassOutOfProcess()
    {
        var attribute = new FuzzRegressionTheoryAttribute(typeof(SampleTargets), nameof(SampleTargets.ParseNumber)) { OutOfProcess = true, IncludeCorpus = false };
        foreach (var c in attribute.GetCases())
        {
            c.Run();
        }
    }

    [Fact]
    public void ReintroducedBug_FailsTheRegressionCase()
    {
        using var bugs = new ReintroducedBugs();
        var failures = new List<string>();
        foreach (var c in GetCases(nameof(SampleTargets.ParseNumber)))
        {
            var exception = Record.Exception(c.Run);
            if (exception is not null)
            {
                var regression = Assert.IsType<FuzzRegressionException>(exception);
                Assert.IsType<IndexOutOfRangeException>(regression.TargetException);

                // The stack trace is the one of the target, without the frames of the fuzzer
                Assert.Contains(nameof(SampleTargets.ParseNumber), regression.StackTrace, StringComparison.Ordinal);
                Assert.DoesNotContain("FuzzTarget_", regression.StackTrace, StringComparison.Ordinal);
                Assert.DoesNotContain("FuzzTargetInvoker", regression.StackTrace, StringComparison.Ordinal);
                Assert.DoesNotContain("FuzzRegressionCase", regression.StackTrace, StringComparison.Ordinal);
                Assert.DoesNotContain("FuzzTargetInvoker", regression.ToString(), StringComparison.Ordinal);
                failures.Add(c.ToString());
            }
        }

        Assert.Equal(["ParseNumber/exception-5b0d3c1e9a7f2468"], failures);
    }

    [Fact]
    public void ReintroducedBug_FailsOutOfProcess()
    {
        using var bugs = new ReintroducedBugs();
        var attribute = new FuzzRegressionTheoryAttribute(typeof(SampleTargets), nameof(SampleTargets.ParseNumber)) { OutOfProcess = true, IncludeCorpus = false, IncludeSeeds = false };
        var exception = Assert.Throws<FuzzRegressionException>(Assert.Single(attribute.GetCases()).Run);
        Assert.Contains("(exception): System.IndexOutOfRangeException", exception.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(SampleTargets.ParseNumber), exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("FuzzTargetInvoker", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("AgentHost", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ReintroducedStackOverflow_FailsWithoutCrashingTheTestHost()
    {
        using var bugs = new ReintroducedBugs();
        var c = Assert.Single(GetCases(nameof(SampleTargets.ParseNested)));
        var exception = Assert.Throws<FuzzRegressionException>(c.Run);
        Assert.Contains("ParseNested/stackoverflow-0c9e1f3a5d7b2468 crashes", exception.Message, StringComparison.Ordinal);
        Assert.Contains("(stackoverflow)", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Case_IsSerializable()
    {
        foreach (var c in GetCases(nameof(SampleTargets.ParseNumber)))
        {
            var serialized = SerializationHelper.Instance.Serialize(c);
            var deserialized = Assert.IsType<FuzzRegressionCase>(SerializationHelper.Instance.Deserialize(serialized));
            Assert.Equal(c.ToString(), deserialized.ToString());
            Assert.Equal(c.GetInput(), deserialized.GetInput());
            deserialized.Run();
        }
    }

    [Fact]
    public void NotAFuzzTarget_Throws()
    {
        var attribute = new FuzzRegressionTheoryAttribute(typeof(SampleTargets), "DoesNotExist");
        Assert.Throws<Core.FuzzTargetException>(() => attribute.GetCases());
    }

    [Fact]
    public void InputFiles_AreCopiedToTheOutput()
    {
        Assert.True(File.Exists(Path.Combine(AppContext.BaseDirectory, "Regressions", "SampleTargets.ParseNumber", "exception-5b0d3c1e9a7f2468")));
        Assert.True(File.Exists(Path.Combine(AppContext.BaseDirectory, "Corpus", "SampleTargets.ParseNumber", "sample-positive")));
    }

    private static IReadOnlyList<FuzzRegressionCase> GetCases(string target) => new FuzzRegressionTheoryAttribute(typeof(SampleTargets), target).GetCases();

    /// <summary>Brings the bugs back, in this process and the agents it starts. The tests of this class don't run in parallel.</summary>
    private sealed class ReintroducedBugs : IDisposable
    {
        public ReintroducedBugs() => Environment.SetEnvironmentVariable(SampleTargets.ReintroduceBugsVariable, "1");

        public void Dispose() => Environment.SetEnvironmentVariable(SampleTargets.ReintroduceBugsVariable, null);
    }
}
