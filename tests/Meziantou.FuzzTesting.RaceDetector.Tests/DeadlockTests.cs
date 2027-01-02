namespace Meziantou.FuzzTesting.RaceDetector.Tests;

/// <summary>The rules D1 to D8 of docs/race-detector-spec.md. The other tests check that their programs have no deadlock.</summary>
public sealed class DeadlockTests
{
    private const string Monitors = "RaceDetector.Targets.Deadlocks+Monitors.";

    [Fact]
    public async Task LockOrder_IsAlwaysFound()
    {
        var results = await Execution.RunManyAsync(10, "LockOrder");

        Assert.All(results, result =>
        {
            Assert.Empty(result.Races);
            var isBlocked = result.Output.Contains("Blocked", StringComparison.Ordinal);
            // Without blocking each other, the tasks can run one after the other on the same thread
            AssertIsCycle(Assert.Single(isBlocked ? result.Deadlocks : result.PossibleDeadlocks), count: 2, areThreadsDifferent: isBlocked);
            Assert.Empty(isBlocked ? result.PossibleDeadlocks : result.Deadlocks);
        });
    }

    [Theory]
    [InlineData("LockOrder", "--ordered")]
    [InlineData("CheckThenAct", "")]
    [InlineData("AwaitAtomicity", "")]
    [InlineData("UseAfterClose", "")]
    public async Task OtherPlantedBugs_AreSilent(string name, string option)
    {
        var results = await Execution.RunManyAsync(10, name, option);

        Assert.All(results, result =>
        {
            Assert.Empty(result.Races);
            Assert.Empty(result.PossibleDeadlocks);
        });
    }

    [Theory]
    [InlineData("TwoLocks", 2)]
    [InlineData("ThreeLocks", 3)]
    [InlineData("Lock", 2)]
    [InlineData("Mutex", 2)]
    [InlineData("Semaphore", 2)]
    [InlineData("SemaphoreSlim", 2)]
    [InlineData("WriteLock", 2)]
    [InlineData("UpgradeableLock", 2)]
    [InlineData("Synchronized", 2)]
    [InlineData("TwoTypes", 2)]
    [InlineData("MonitorWait", 2)]
    [InlineData("AcrossCollection", 2)]
    [InlineData("TimeLimitOfTheFirstLock", 2)]
    [InlineData("Tasks", 2)]
    public async Task DifferentOrders_AreReported_WithoutBlocking(string scenario, int count)
    {
        var result = await Execution.RunAsync("RacyLocks", scenario);

        Assert.Empty(result.Races);
        Assert.Empty(result.Deadlocks);
        // The thread pool can run the tasks one after the other on the same thread
        AssertIsCycle(Assert.Single(result.PossibleDeadlocks), count, areThreadsDifferent: scenario != "Tasks");
    }

    [Theory]
    [InlineData("SameOrder")]
    [InlineData("SingleThread")]
    [InlineData("GuardedByAnotherLock")]
    [InlineData("TryEnter")]
    [InlineData("TimeLimit")]
    [InlineData("LockTimeLimit")]
    [InlineData("ReadLocks")]
    [InlineData("Reentrant")]
    [InlineData("AfterJoin")]
    [InlineData("AfterAwait")]
    [InlineData("AfterPulse")]
    [InlineData("SignalSemaphore")]
    [InlineData("SemaphoreReleasedByAnotherThread")]
    [InlineData("SynchronizedInTurn")]
    [InlineData("AsyncLockOrder")]
    [InlineData("NewLocks")]
    [InlineData("SlowOwner")]
    [InlineData("SlowTask")]
    public async Task CorrectOrders_AreSilent(string scenario)
    {
        var result = await Execution.RunAsync("OrderedLocks", scenario);

        Assert.Empty(result.Races);
        Assert.Empty(result.PossibleDeadlocks);
        Assert.Empty(result.Deadlocks);
    }

    [Theory]
    [InlineData("TwoLocks", 2)]
    [InlineData("ThreeLocks", 3)]
    [InlineData("Lock", 2)]
    [InlineData("Mutex", 2)]
    [InlineData("WriteLock", 2)]
    [InlineData("AfterException", 2)]
    public async Task ThreadsThatBlockEachOther_AreReportedOnce(string scenario, int count)
    {
        var result = await Execution.RunAsync("BlockedLocks", scenario);

        Assert.Empty(result.Races);
        Assert.Empty(result.PossibleDeadlocks);
        AssertIsCycle(Assert.Single(result.Deadlocks), count);
    }

    [Theory]
    [InlineData("Task")]
    [InlineData("TaskResult")]
    [InlineData("Join")]
    public async Task ThreadThatWaitsForWorkThatNeedsItsLock_IsReported(string scenario)
    {
        var result = await Execution.RunAsync("BlockedLocks", scenario);

        var deadlock = Assert.Single(result.Deadlocks);
        Assert.Equal(2, deadlock.Sides.Count);
        var waiter = Assert.Single(deadlock.Sides, side => side.Requests.Kind == "work");
        var worker = Assert.Single(deadlock.Sides, side => side.Holds.Kind == "work");
        Assert.NotEqual(waiter.Thread, worker.Thread);
        Assert.Equal(Monitors + "First", waiter.Holds.Name);
        Assert.Equal(Monitors + "First", worker.Requests.Name);
        Assert.NotEmpty(waiter.Requests.Stack);
        Assert.NotEmpty(worker.Requests.Stack);
    }

    [Fact]
    public async Task Report_HasTheNamesAndTheLinesOfTheLocks()
    {
        var result = await Execution.RunAsync("RacyLocks", "TwoLocks");

        var deadlock = Assert.Single(result.PossibleDeadlocks);
        Assert.All(deadlock.Sides, side =>
        {
            foreach (var use in new[] { side.Holds, side.Requests })
            {
                Assert.Equal("Possible", use.Stack[0].Method);
                Assert.Equal($"lock (m.{use.Name[Monitors.Length..]})", use.Stack[0].Text);
            }
        });
        Assert.Equal([Monitors + "First", Monitors + "Second"], deadlock.Sides.Select(side => side.Holds.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Deadlocks_CanBeDisabled()
    {
        var result = await Execution.RunWithAsync(new() { ["MEZIANTOU_RACE_DEADLOCKS"] = "0" }, "RacyLocks", "TwoLocks");

        Assert.Empty(result.PossibleDeadlocks);
    }

    /// <summary>Each thread holds the lock that another one requests.</summary>
    private static void AssertIsCycle(Deadlock deadlock, int count, bool areThreadsDifferent = true)
    {
        Assert.Equal(count, deadlock.Sides.Count);
        if (areThreadsDifferent)
        {
            Assert.Equal(count, deadlock.Sides.Select(side => side.Thread).Distinct().Count());
        }

        Assert.Equal(count, deadlock.Sides.Select(side => side.Holds.Number).Distinct().Count());
        Assert.Equal(deadlock.Sides.Select(side => side.Holds.Number).Order(), deadlock.Sides.Select(side => side.Requests.Number).Order());
        Assert.All(deadlock.Sides, side =>
        {
            Assert.NotEqual(side.Holds.Number, side.Requests.Number);
            Assert.NotEmpty(side.Holds.Stack);
            Assert.NotEmpty(side.Requests.Stack);
        });
    }
}
