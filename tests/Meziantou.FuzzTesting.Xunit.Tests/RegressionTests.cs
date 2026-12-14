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

    // All the targets of a provider, one test case per input
    [FuzzRegressionTheory(typeof(SampleProvider), nameof(SampleProvider.Targets))]
    public void ProviderTargets(FuzzRegressionCase c) => c.Run();

    // All the targets of a type, one test case per target ("no-inputs" is skipped)
    [FuzzRegressionTheory(typeof(SampleProvider), OneCasePerTarget = true)]
    public void AllTargets(FuzzRegressionCase c) => c.Run();

    // All the targets of a type, whose methods are private
    [FuzzRegressionTheory(typeof(SeedSourceTargets))]
    public void PrivateTargets(FuzzRegressionCase c) => c.Run();

    [Fact]
    public void Cases_OfAProvider()
    {
        var cases = new FuzzRegressionTheoryAttribute(typeof(SampleProvider), nameof(SampleProvider.Targets)).GetCases();
        Assert.Equal(
        [
            "nested/stackoverflow-0c9e1f3a5d7b2468",
            "records/exception-6c1e4f2a0b8d3579",
            "records/Corpus/sample",
            "records/Seeds[0] \\0x,y\\n",
            "records/Seeds[1] 01FFFE",
        ], cases.Select(c => c.ToString()));

        // One target of a provider
        cases = new FuzzRegressionTheoryAttribute(typeof(SampleProvider), "records") { IncludeCorpus = false, IncludeSeeds = false }.GetCases();
        Assert.Equal(["records/exception-6c1e4f2a0b8d3579"], cases.Select(c => c.ToString()));
        Assert.Equal([1, (byte)'-'], cases[0].GetInput());
    }

    [Fact]
    public void Cases_OnePerTarget()
    {
        Assert.Equal(["many-seeds", "nested", "no-inputs", "records"], GetTargetCases(typeof(SampleProvider), name: null).Select(c => c.ToString()));

        // The methods with [FuzzTarget] of the type too
        var cases = GetTargetCases(typeof(SampleTargets), name: null);
        Assert.Equal(["Checksum", "ParseNested", "ParseNumber"], cases.Select(c => c.ToString()));
        Assert.All(cases, c => Assert.True(c.RunsAllInputs));
        Assert.All(cases, c => c.Run());
        Assert.Throws<InvalidOperationException>(() => cases[0].GetInput());
    }

    [Fact]
    public void Cases_OfAProvider_EnumerateTheSeedsOnce()
    {
        var cases = new FuzzRegressionTheoryAttribute(typeof(SampleProvider), "many-seeds").GetCases();
        Assert.Equal(2000, cases.Count);
        foreach (var c in cases)
        {
            c.Run();
        }

        Assert.Equal(1, SampleProvider.SeedEnumerations);
    }

    [Fact]
    public void ReintroducedBug_InAProviderTarget_CaughtByTheCodeUnderTest()
    {
        using var bugs = new ReintroducedBugs();
        foreach (var outOfProcess in new[] { false, true })
        {
            var attribute = new FuzzRegressionTheoryAttribute(typeof(SampleProvider), "records") { OneCasePerTarget = true, OutOfProcess = outOfProcess };
            var exception = Assert.Throws<FuzzRegressionException>(Assert.Single(attribute.GetCases()).Run);
            Assert.Contains("The input records/exception-6c1e4f2a0b8d3579 crashes", exception.Message, StringComparison.Ordinal);
            Assert.Contains("invalid record", exception.Message, StringComparison.Ordinal);
            var stackTrace = outOfProcess ? exception.Message : exception.StackTrace;
            Assert.Contains("SampleProvider.CheckRecord(", stackTrace, StringComparison.Ordinal);
            Assert.Contains("SampleProvider.ReadRecords(", stackTrace, StringComparison.Ordinal);
            Assert.DoesNotContain("FuzzRegressionCase", stackTrace, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ReintroducedStackOverflow_InAProviderTarget()
    {
        using var bugs = new ReintroducedBugs();
        var exception = Assert.Throws<FuzzRegressionException>(Assert.Single(GetTargetCases(typeof(SampleProvider), "nested")).Run);
        Assert.Contains("(stackoverflow)", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Failures_OfATarget_AreAllReported()
    {
        var exception = Assert.Throws<FuzzRegressionException>(Assert.Single(GetTargetCases(typeof(FailingProvider), "assertions")).Run);
        Assert.Contains("3 of the 4 inputs of Meziantou.FuzzTesting.Xunit.Tests.FailingProvider.assertions fail:", exception.Message, StringComparison.Ordinal);
        Assert.Contains("value is 1", exception.Message, StringComparison.Ordinal);

        // The assertion failed on another thread, and the target threw another exception
        Assert.Contains("value is 2", exception.Message, StringComparison.Ordinal);
        Assert.Contains("value is 3", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("After the assertion", exception.Message, StringComparison.Ordinal);
        Assert.IsType<FuzzRegressionException>(exception.InnerException);
    }

    [Theory]
    [InlineData("too-long", "has 5 bytes, more than the maximum length")]
    [InlineData("too-long-default", "has 4097 bytes, more than the maximum length")]
    public void InputLongerThanTheMaximumLength_Fails(string target, string expectedMessage)
    {
        var cases = new FuzzRegressionTheoryAttribute(typeof(FailingProvider), target).GetCases();
        Assert.Equal(2, cases.Count);
        cases[0].Run();
        Assert.Contains(expectedMessage, Assert.Throws<FuzzRegressionException>(cases[1].Run).Message, StringComparison.Ordinal);
        Assert.Contains(expectedMessage, Assert.Throws<FuzzRegressionException>(Assert.Single(GetTargetCases(typeof(FailingProvider), target)).Run).Message, StringComparison.Ordinal);

        foreach (var c in new FuzzRegressionTheoryAttribute(typeof(FailingProvider), target) { CheckMaxLength = false }.GetCases())
        {
            c.Run();
        }
    }

    [Fact]
    public void Cases_OfSeedSources_AreNamed()
    {
        var cases = new FuzzRegressionTheoryAttribute(typeof(SeedSourceTargets)).GetCases();
        Assert.Equal(
        [
            "csv-reader/[FuzzSeed] attribute",
            "csv-reader/ReaderSeeds[0] simple",
            "csv-reader/ReaderSeeds[1] unpaired surrogate",
            "csv-writer/GetWriterSeeds[0] a",
            "csv-writer/GetWriterSeeds[1] b",
            "csv-writer/GetWriterSeeds[2] c",
        ], cases.Select(c => c.ToString()));
        Assert.Equal([(byte)',', (byte)'a', 0xED, 0xA0, 0x80], cases[2].GetInput());

        // The method of a target
        Assert.Equal(3, new FuzzRegressionTheoryAttribute(typeof(SeedSourceTargets), "Writer").GetCases().Count);
        Assert.Empty(new FuzzRegressionTheoryAttribute(typeof(SeedSourceTargets)) { IncludeSeeds = false }.GetCases());

        // The seeds are computed once, not for each test case, nor when they aren't used
        foreach (var c in cases)
        {
            c.Run();
        }

        Assert.Equal(1, SeedSourceTargets.SeedReads);
    }

    [Fact]
    public void ReintroducedBug_FoundByANamedSeed()
    {
        using var bugs = new ReintroducedBugs();
        foreach (var outOfProcess in new[] { false, true })
        {
            var attribute = new FuzzRegressionTheoryAttribute(typeof(SeedSourceTargets), "Reader") { OneCasePerTarget = true, OutOfProcess = outOfProcess };
            var exception = Assert.Throws<FuzzRegressionException>(Assert.Single(attribute.GetCases()).Run);
            Assert.Contains("The input csv-reader/ReaderSeeds[1] unpaired surrogate crashes", exception.Message, StringComparison.Ordinal);
            Assert.Contains("Invalid text", exception.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void InvalidSeedSource_Fails()
    {
        var exception = Assert.Throws<Core.FuzzTargetException>(() => new FuzzRegressionTheoryAttribute(typeof(InvalidSeedSourceTargets)).GetCases());
        Assert.Contains("InvalidSeedSourceTargets.DoesNotExist' of [FuzzSeedSource] on fuzz target", exception.Message, StringComparison.Ordinal);

        // When the test runs, with one case per target: the discovery of the tests doesn't read the seeds
        exception = Assert.Throws<Core.FuzzTargetException>(Assert.Single(GetTargetCases(typeof(InvalidSeedSourceTargets), name: null)).Run);
        Assert.Contains("doesn't exist", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TargetWithoutInputs_IsSkipped()
    {
        // Not Assert.Throws: it lets the exceptions that skip a test go through
        string? message = null;
        try
        {
            Assert.Single(GetTargetCases(typeof(SampleProvider), "no-inputs")).Run();
        }
        catch (FuzzRegressionException ex)
        {
            message = ex.Message;
        }

        Assert.Equal("$XunitDynamicSkip$Meziantou.FuzzTesting.Xunit.Tests.SampleProvider.no-inputs has no inputs", message);
    }

    [Fact]
    public void AssertionsOutsideOfTheTargets_StillFailTheTest()
    {
        // After a regression ran in the process, the listener of xUnit gets the other assertions
        GetCases(nameof(SampleTargets.ParseNumber))[0].Run();
        var exception = Record.Exception(() => System.Diagnostics.Trace.Assert(condition: false, "not in a target"));
        Assert.NotNull(exception);
        Assert.IsNotType<Agent.DebugAssertException>(exception);
    }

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
        FuzzRegressionCase[] cases =
        [
            .. GetCases(nameof(SampleTargets.ParseNumber)),
            .. new FuzzRegressionTheoryAttribute(typeof(SampleProvider), "records").GetCases(),
            .. GetTargetCases(typeof(SampleProvider), "records"),
            .. new FuzzRegressionTheoryAttribute(typeof(SeedSourceTargets), "Reader").GetCases(),
        ];
        foreach (var c in cases)
        {
            var serialized = SerializationHelper.Instance.Serialize(c);
            var deserialized = Assert.IsType<FuzzRegressionCase>(SerializationHelper.Instance.Deserialize(serialized));
            Assert.Equal(c.ToString(), deserialized.ToString());
            Assert.Equal(c.RunsAllInputs, deserialized.RunsAllInputs);
            if (!c.RunsAllInputs)
            {
                Assert.Equal(c.GetInput(), deserialized.GetInput());
            }

            deserialized.Run();
        }
    }

    [Fact]
    public void NotAFuzzTarget_Throws()
    {
        var attribute = new FuzzRegressionTheoryAttribute(typeof(SampleTargets), "DoesNotExist");
        Assert.Throws<Core.FuzzTargetException>(() => attribute.GetCases());
        Assert.Throws<Core.FuzzTargetException>(() => new FuzzRegressionTheoryAttribute(typeof(SampleProvider), "DoesNotExist").GetCases());
        Assert.Throws<Core.FuzzTargetException>(() => new FuzzRegressionTheoryAttribute(typeof(RegressionTests)).GetCases());
    }

    [Fact]
    public void InputFiles_AreCopiedToTheOutput()
    {
        Assert.True(File.Exists(Path.Combine(AppContext.BaseDirectory, "Regressions", "SampleTargets.ParseNumber", "exception-5b0d3c1e9a7f2468")));
        Assert.True(File.Exists(Path.Combine(AppContext.BaseDirectory, "Corpus", "SampleTargets.ParseNumber", "sample-positive")));
    }

    private static IReadOnlyList<FuzzRegressionCase> GetCases(string target) => new FuzzRegressionTheoryAttribute(typeof(SampleTargets), target).GetCases();

    private static IReadOnlyList<FuzzRegressionCase> GetTargetCases(Type type, string? name)
        => (name is null ? new FuzzRegressionTheoryAttribute(type) { OneCasePerTarget = true } : new FuzzRegressionTheoryAttribute(type, name) { OneCasePerTarget = true }).GetCases();

    /// <summary>Brings the bugs back, in this process and the agents it starts. The tests of this class don't run in parallel.</summary>
    private sealed class ReintroducedBugs : IDisposable
    {
        public ReintroducedBugs() => Environment.SetEnvironmentVariable(SampleTargets.ReintroduceBugsVariable, "1");

        public void Dispose() => Environment.SetEnvironmentVariable(SampleTargets.ReintroduceBugsVariable, null);
    }
}
