using Meziantou.FuzzTesting.Engine;
using Meziantou.FuzzTesting.Engine.Races;

namespace Meziantou.FuzzTesting.Tests;

/// <summary>What is done with the reports of the race detector. The detector has its own tests.</summary>
public sealed class RaceReportTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("race-report-");

    public void Dispose() => _directory.Delete(recursive: true);

    [Theory]
    [InlineData("Ns.Type.Run", "Ns.Type.Run")]
    [InlineData("Ns.Type+Nested.Run", "Ns.Type.Nested.Run")]
    [InlineData("Ns.Type..ctor", "Ns.Type..ctor")]
    [InlineData("Ns.Type.System.IDisposable.Dispose", "Ns.Type.System.IDisposable.Dispose")]
    [InlineData("Ns.Type+<>c.<Run>b__0_0", "Ns.Type.Run (lambda)")]
    [InlineData("Ns.Type+<>c__DisplayClass2_0.<Run>b__1", "Ns.Type.Run (lambda)")]
    [InlineData("Ns.Type.<Run>g__Local|3_0", "Ns.Type.Run.Local")]
    [InlineData("Ns.Type+<Run>d__4.MoveNext", "Ns.Type.Run")]
    [InlineData("Ns.Type+<>c+<<Run>b__0_0>d.MoveNext", "Ns.Type.Run (lambda)")]
    [InlineData("Ns.Type+<<Run>g__Local|3_0>d.MoveNext", "Ns.Type.Run.Local")]
    [InlineData("Program.<Main>$", "Program.Main")]
    [InlineData("Run", "Run")]
    public void Names_AreThoseOfTheSourceCode(string name, string expected) => Assert.Equal(expected, RaceNames.GetMethod(name));

    [Theory]
    [InlineData("Ns.Type+Counter.Value", "Ns.Type.Counter.Value")]
    [InlineData("Ns.Type.<Value>k__BackingField", "Ns.Type.Value")]
    [InlineData("Ns.Type+<>c__DisplayClass2_0.count", "Ns.Type.count (captured variable)")]
    [InlineData("Ns.Type+<Run>d__4.<total>5__2", "Ns.Type.total (captured variable)")]
    [InlineData("an element of an array", "an element of an array")]
    [InlineData("", "memory without a name")]
    public void Members_AreThoseOfTheSourceCode(string name, string expected) => Assert.Equal(expected, RaceNames.GetMember(name));

    [Fact]
    public void Hash_DependsOnTheCode_NotOnTheExecution()
    {
        var first = CreateAccess("read", "M1", "F", line: 1, thread: 1, input: 1);
        var second = CreateAccess("write", "M2", "F", line: 2, thread: 2, input: null);
        var report = new RaceReport(RaceReportKind.Race, [first, second], seed: null);

        Assert.Equal(report.Hash, new RaceReport(RaceReportKind.Race, [CreateAccess("write", "M2", "F", 9, 8, 7), CreateAccess("write", "M1", "F", 6, 5, 4)], seed: 3).Hash);
        Assert.NotEqual(report.Hash, new RaceReport(RaceReportKind.Publication, [first, second], seed: null).Hash);
        Assert.NotEqual(report.Hash, new RaceReport(RaceReportKind.Race, [first, CreateAccess("write", "M3", "F", 2, 2, input: null)], seed: null).Hash);
        Assert.NotEqual(report.Hash, new RaceReport(RaceReportKind.Race, [first, CreateAccess("write", "M2", "G", 2, 2, input: null)], seed: null).Hash);
        Assert.True(RaceReport.IsReportFile(Path.Combine("crashes", report.Name)));
        Assert.False(RaceReport.IsReportFile("exception-0123456789abcdef"));
    }

    [Fact]
    public void Deadlock_HasTheSameName_WhetherTheThreadsBlockOrNot()
    {
        var possible = CreateDeadlock(RaceReportKind.PossibleDeadlock, thread: 1, isReversed: false);
        var actual = CreateDeadlock(RaceReportKind.Deadlock, thread: 7, isReversed: true);

        Assert.Equal(possible.Name, actual.Name);
        Assert.StartsWith("deadlock-", possible.Name, StringComparison.Ordinal);
        Assert.True(RaceReport.IsReportFile(possible.Name));

        // The one where the threads are blocked is more useful
        var finding = new RaceFinding(new LoggedRace(possible));
        Assert.StartsWith("==possible deadlock== T.A, T.B", finding.Format(), StringComparison.Ordinal);
        finding.Add(new LoggedRace(actual));
        finding.Add(new LoggedRace(possible));
        var text = finding.Format();
        Assert.StartsWith("==deadlock== T.B, T.A", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Also between", text, StringComparison.Ordinal);
        Assert.Contains("Thread 8 holds lock 0 (T.A)", text, StringComparison.Ordinal);
        Assert.Contains("and waits for lock 1 (T.B)", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("T.B", true)]
    [InlineData("M1", true)]
    [InlineData("T.C", false)]
    public void Suppressions_MatchTheLocks(string line, bool expected)
    {
        var suppressions = new RaceSuppressions();
        suppressions.Add(line);

        Assert.Equal(expected, suppressions.Contains(CreateDeadlock(RaceReportKind.PossibleDeadlock, thread: 1, isReversed: false)));
    }

    private static RaceReport CreateDeadlock(RaceReportKind kind, int thread, bool isReversed)
    {
        DeadlockSide[] sides =
        [
            new(thread + 1, Input: 1, new(0, "T.A", [new("M1", "f.cs", 1)]), new(1, "T.B", [new("M1", "f.cs", 2)])),
            new(thread, Input: 1, new(1, "T.B", [new("M2", "f.cs", 3)]), new(0, "T.A", [new("M2", "f.cs", 4)])),
        ];
        return new RaceReport(kind, isReversed ? [.. sides.Reverse()] : sides, seed: null);
    }

    [Theory]
    [InlineData("*.F", true)]
    [InlineData("caller", true)]
    [InlineData("  m2  # why", true)]
    [InlineData("M", false)]
    [InlineData("#*", false)]
    [InlineData("", false)]
    public void Suppressions_MatchTheMethodsAndTheMembers(string line, bool expected)
    {
        var suppressions = new RaceSuppressions();
        suppressions.Add(line);
        var report = new RaceReport(RaceReportKind.Race, [CreateAccess("read", "M1", "T.F", 1, 1, 1), CreateAccess("write", "M2", "T.F", 1, 2, 1)], seed: null);

        Assert.Equal(expected, suppressions.Contains(report));
    }

    /// <summary>The process can be writing a line, in the middle of a character.</summary>
    [Fact]
    public void Log_IsReadWhileItIsWritten()
    {
        var path = Path.Combine(_directory.FullName, "log.jsonl");
        var text = Encoding.UTF8.GetBytes(
            """
            {"kind":"ready","version":1}
            {"kind":"checked","module":"/app/é.dll"}
            {"kind":"race","report":0,"seed":5,"accesses":[{"operation":"write","field":"T.é","thread":1,"input":3,"stack":[{"method":"T.M","module":"none","token":1,"offset":0}]},{"operation":"read","field":"T.é","thread":2,"input":2,"stack":[{}]}]}
            {"kind":"again","report":0,"inputs":[{"input":4},{"input":4}]}
            {"kind":"count","report":0,"count":2}
            {"kind":"warning","message":"w"}
            {"kind":"skipped","method":"T.N","reason":"r"}
            {"kind":"other","new":true}
            {"kind":"count","report":0,"count":7}
            {"kind":"end"}

            """.ReplaceLineEndings("\n"));
        using var symbols = new RaceSymbols();
        var log = new RaceDetectorLog(path, symbols);
        var occurrences = new List<RaceOccurrence>();
        using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite))
        {
            foreach (var value in text)
            {
                Assert.False(log.IsComplete);
                stream.WriteByte(value);
                stream.Flush();
                occurrences.AddRange(log.Read());
            }
        }

        Assert.True(log.IsReady);
        Assert.True(log.IsComplete);
        Assert.Equal(["/app/é.dll"], log.CheckedModules);
        Assert.Equal(["w"], log.Warnings);
        Assert.Equal(["T.N: r"], log.SkippedMethods);
        var race = Assert.Single(log.Races);
        Assert.Equal(7, race.Count);
        Assert.Equal(5UL, race.Report.Seed);
        Assert.Equal(["T.é", "T.é"], race.Report.Accesses.Select(access => access.Member));
        Assert.Equal([[3, 2], [4]], occurrences.Select(occurrence => occurrence.Inputs));
    }

    [Fact]
    public void ReportFile_HasWhatIsNeededToRunTheInputAgain()
    {
        var race = new LoggedRace(new RaceReport(RaceReportKind.Race, [CreateAccess("read", "M1", "F", 1, 1, input: 1), CreateAccess("write", "M2", "F", 1, 2, input: 2)], seed: ulong.MaxValue));
        var finding = new RaceFinding(race);
        finding.AddInputs([new RaceInput("a", [1, 2]), new RaceInput("b", [3])]);
        RaceReportFile.Save(_directory.FullName, finding, overwrite: false);

        Assert.Equal([3], File.ReadAllBytes(finding.InputPath!));
        var (seed, previousInput) = RaceReportFile.Read(finding.InputPath!);
        Assert.Equal(ulong.MaxValue, seed);
        Assert.Equal([1, 2], previousInput);

        // A previous run saved it
        finding.AddInputs([new RaceInput("c", [4])]);
        RaceReportFile.Save(_directory.FullName, finding, overwrite: false);
        Assert.Equal([3], File.ReadAllBytes(finding.InputPath!));

        RaceReportFile.Save(_directory.FullName, finding, overwrite: true);
        Assert.Equal([4], File.ReadAllBytes(finding.InputPath!));
        Assert.Null(RaceReportFile.Read(finding.InputPath!).PreviousInput);

        File.WriteAllText(finding.InputPath + ".txt", "Seed of the delays: abc");
        Assert.Throws<FuzzerException>(() => RaceReportFile.Read(finding.InputPath!));
        File.Delete(finding.InputPath + ".txt");
        Assert.Null(RaceReportFile.Read(finding.InputPath!).Seed);
    }

    [Fact]
    public void Finding_KeepsTheSmallestInputs()
    {
        var finding = new RaceFinding(new LoggedRace(new RaceReport(RaceReportKind.Race, [CreateAccess("read", "M1", "F", 1, 1, 1), CreateAccess("write", "M2", "F", 1, 2, 1)], seed: null)));

        Assert.True(finding.AddInputs([new RaceInput("a", [1]), new RaceInput("b", [2])]));
        Assert.True(finding.AddInputs([new RaceInput("c", [1, 2, 3, 4])])); // A single input is better
        Assert.False(finding.AddInputs([new RaceInput("d", [1, 2, 3, 4])]));
        Assert.True(finding.AddInputs([new RaceInput("e", [1])]));
        Assert.False(finding.AddInputs([]));
        Assert.Equal("e", Assert.Single(finding.Inputs).Name);
    }

    private static RaceAccess CreateAccess(string operation, string method, string member, int line, int thread, long? input)
        => new(operation, member, thread, input, [new RaceFrame(method, "file.cs", line), new RaceFrame("Caller", "file.cs", 1)]);
}
