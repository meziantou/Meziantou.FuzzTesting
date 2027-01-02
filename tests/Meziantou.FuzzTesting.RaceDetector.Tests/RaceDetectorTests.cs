using System.Globalization;
using System.Text.RegularExpressions;

namespace Meziantou.FuzzTesting.RaceDetector.Tests;

/// <summary>The criteria of the first milestone of docs/race-detector-spec.md.</summary>
public sealed partial class RaceDetectorTests
{
    [Fact]
    public async Task RewritesAMethod_AndKeepsTheReferencesValid()
    {
        var result = await Execution.RunWithAsync(new() { ["MEZIANTOU_RACE_MODE"] = "probe" }, "Probe");

        Assert.Contains("Version: 1", result.Output, StringComparison.Ordinal);
        var calls = ProbeLine().Matches(result.Output);
        Assert.Equal(["Managed", "Unmanaged"], calls.Select(call => call.Groups["name"].Value));
        Assert.All(calls, call =>
        {
            Assert.Equal("0", call.Groups["wrong"].Value);
            Assert.NotEqual(0, int.Parse(call.Groups["calls"].Value, CultureInfo.InvariantCulture));
            Assert.NotEqual(0, int.Parse(call.Groups["collections"].Value, CultureInfo.InvariantCulture));
        });
    }

    [Fact]
    public async Task RewritesNothing_WithoutTheDetector()
    {
        _ = DetectorLibrary.GetPath();
        var result = await Execution.StartAsync(library: null, variables: [], "Probe");

        Assert.Equal(3, result.ExitCode);
        Assert.Contains("Version: 0", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WrongSetting_IsReported_AndTheProgramRuns()
    {
        var result = await Execution.StartAsync(DetectorLibrary.GetPath(), new() { ["MEZIANTOU_RACE_GC"] = "unknown" }, "LostUpdate");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("MEZIANTOU_RACE_GC: unknown value 'unknown'", Assert.Single(result.Log).GetProperty("message").GetString());
    }

    [Fact]
    public async Task LostUpdate_IsAlwaysFound()
    {
        var results = await Execution.RunManyAsync(40, "LostUpdate");

        Assert.All(results, result =>
        {
            Assert.NotEmpty(result.Races);
            Assert.All(result.Races.SelectMany(race => race.Accesses), access =>
            {
                Assert.EndsWith("Counter.Value", access.Field, StringComparison.Ordinal);
                Assert.Equal("LostUpdate", access.Stack[0].Method);
                Assert.Equal("_ => () => c.Value++,", access.Stack[0].Text);
            });
            Assert.All(result.Races, race => Assert.Contains(race.Accesses, access => access.Operation == "write"));
        });
    }

    [Theory]
    [InlineData("--monitor")]
    [InlineData("--lock")]
    public async Task LostUpdate_Corrected_IsSilent(string option)
    {
        var results = await Execution.RunManyAsync(100, "LostUpdate", option);

        Assert.All(results, result => Assert.Empty(result.Races));
    }

    [Theory]
    [InlineData("Calls", "Level3 < Level2 < Level1 < Run")]
    [InlineData("Recursion", "Recurse < Recurse < Recurse < Run")]
    [InlineData("Caught", "Level3 < Caught < Run")]
    [InlineData("CaughtByDotNet", "Level3 < CaughtByDotNet < CaughtByDotNet < Run")]
    [InlineData("Filter", "Level3 < Filter < Run")]
    [InlineData("Async", "Level3 < ResumeAsync")]
    [InlineData("AsyncCalls", "Level3 < AsyncLevel1")]
    [InlineData("Iterator", "Level3 < Iterate < Run")]
    public async Task Stacks_AreComplete(string scenario, string expected)
    {
        var result = await Execution.RunAsync("Stacks", scenario);

        Assert.NotEmpty(result.Races);
        Assert.All(result.Races.SelectMany(race => race.Accesses), access =>
        {
            var stack = string.Join(" < ", access.Stack.Select(frame => frame.Method));
            Assert.True(stack == expected || stack.StartsWith(expected + " < ", StringComparison.Ordinal), $"Expected: {expected}\nActual: {stack}");
        });
    }

    [Fact]
    public async Task Stacks_HaveTheLinesOfTheCalls()
    {
        var result = await Execution.RunAsync("Stacks", "Calls");

        Assert.All(result.Races.SelectMany(race => race.Accesses), access => Assert.Equal(
            [
                "private static void Level3(Counter c) => c.Value++;",
                "private static void Level2(Counter c) => Level3(c);",
                "private static void Level1(Counter c) => Level2(c);",
            ],
            access.Stack.Take(3).Select(frame => frame.Text)));
    }

    /// <summary>The instructions added to a method must not change the lines in the stacks of its exceptions.</summary>
    [Fact]
    public async Task Exceptions_KeepTheirLines()
    {
        var expected = await Execution.StartAsync(library: null, variables: [], "ExceptionLines");
        var actual = await Execution.RunAsync("ExceptionLines");

        Assert.Contains("Stacks.cs:line ", expected.Output, StringComparison.Ordinal);
        Assert.Equal(expected.Output, actual.Output);
    }

    [Theory]
    [InlineData("Nothing")]
    [InlineData("ArrayPool")]
    [InlineData("TaskId")]
    [InlineData("Pool")]
    [InlineData("Exception")]
    [InlineData("Timer")]
    [InlineData("Delay")]
    [InlineData("LocalVariable")]
    [InlineData("SafeHandle")]
    [InlineData("WaitHandle")]
    public async Task ServicesOfDotNet_DoNotHideARace(string service)
    {
        var results = await Execution.RunManyAsync(5, "SharedServices", service);

        Assert.All(results, result => Assert.NotEmpty(result.Races));
    }

    [Theory]
    [InlineData("ReadOnlyField")]
    [InlineData("Field")]
    [InlineData("FieldAddress")]
    [InlineData("StaticMethod")]
    [InlineData("Constructor")]
    [InlineData("Generic")]
    [InlineData("Instance")]
    [InlineData("Static")]
    [InlineData("Exception")]
    [InlineData("Lock")]
    public async Task OrdersOfATypeByDotNet_AreSilent(string scenario)
    {
        var result = await Execution.RunAsync("OrderedTypes", scenario);

        Assert.Empty(result.Races);
    }

    [Theory]
    [InlineData("Field")]
    [InlineData("Static")]
    [InlineData("OneSide")]
    [InlineData("AfterException")]
    public async Task OrdersOfATypeByDotNet_DoNotHideARace(string scenario)
    {
        var result = await Execution.RunAsync("RacyTypes", scenario);

        Assert.NotEmpty(result.Races);
    }

    /// <summary>It is often a cache that any thread can fill.</summary>
    [Fact]
    public async Task TwoWritesOfAReference_AreAPublication()
    {
        var result = await Execution.RunAsync("RacyElements", "Object");

        Assert.Empty(result.Races);
        Assert.Single(result.Publications);
    }

    /// <summary>The instructions added to an access must not change its value, nor its exceptions.</summary>
    [Fact]
    public async Task Elements_KeepTheirValues()
    {
        var expected = await Execution.StartAsync(library: null, variables: [], "ElementValues");
        var actual = await Execution.RunAsync("ElementValues");

        Assert.Contains("IndexOutOfRangeException", expected.Output, StringComparison.Ordinal);
        Assert.Equal(expected.Output, actual.Output);
        Assert.Empty(actual.Races);
    }

    [Theory]
    [InlineData("OtherElement")]
    [InlineData("NextByte")]
    [InlineData("Lock")]
    [InlineData("ArrayPool")]
    [InlineData("ArrayPoolAndCollection")]
    [InlineData("ThreadStatic")]
    [InlineData("ThreadLocal")]
    [InlineData("Stack")]
    [InlineData("MemberWithLock")]
    [InlineData("MemberAfterLockInArgument")]
    [InlineData("MemberOfReadOnlyField")]
    [InlineData("MembersOfTwoReaders")]
    public async Task OrderedElements_AreSilent(string scenario)
    {
        var result = await Execution.RunAsync("OrderedElements", scenario);

        Assert.Empty(result.Races);
    }

    [Theory]
    [InlineData("Element", "an element of an array")]
    [InlineData("Structure", "an element of an array")]
    [InlineData("FieldOfElement", "Pair.Left")]
    [InlineData("Generic", "an element of an array")]
    [InlineData("Ref", "a reference to a variable")]
    [InlineData("RefToField", "Counter.Value")]
    [InlineData("Span", "a reference to a variable")]
    [InlineData("CopiedStructure", "Counter.Pair")]
    [InlineData("Initialized", "Counter.Pair")]
    [InlineData("JoinedReferences", "Pair.Left")]
    [InlineData("JoinedValues", "Counter.Pair")]
    [InlineData("Member", "Counter.Number")]
    [InlineData("MemberWithArgument", "Counter.Date")]
    [InlineData("MemberOfBaseType", "Counter.Number")]
    [InlineData("MemberOfElement", "an element of an array")]
    [InlineData("MemberAndAssignment", "Counter.Optional")]
    [InlineData("UseAfterReturn", "an element of an array")]
    public async Task RacyElements_AreFound(string scenario, string name)
    {
        var result = await Execution.RunAsync("RacyElements", scenario);

        Assert.NotEmpty(result.Races);
        Assert.All(result.Races.SelectMany(race => race.Accesses), access => Assert.EndsWith(name, access.Field, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Field", true)]
    [InlineData("StaticField", true)]
    [InlineData("Element", true)]
    [InlineData("Generic", true)]
    [InlineData("Reference", true)]
    [InlineData("Nested", true)]
    [InlineData("ChangedBeforePublication", true)]
    [InlineData("Array", true)]
    [InlineData("GivenToOther", true)]
    [InlineData("Collection", true)]
    [InlineData("EmptyString", true)]
    [InlineData("ChangedByReader", true)]
    [InlineData("CompareExchange", false)]
    [InlineData("VolatileRead", false)]
    [InlineData("VolatileField", false)]
    [InlineData("MethodAsDelegate", false)]
    public async Task ContentOfPublishedObject_IsNotARace(string scenario, bool isReported)
    {
        var result = await Execution.RunAsync("OrderedPublication", scenario);

        Assert.Empty(result.Races);
        Assert.Equal(isReported, result.Publications.Count > 0);
    }

    [Theory]
    [InlineData("ChangedAfter")]
    [InlineData("OtherMemory")]
    [InlineData("TwoReaders")]
    [InlineData("GenericNumber")]
    [InlineData("GenericLong")]
    public async Task Publication_DoesNotHideARace(string scenario)
    {
        var result = await Execution.RunAsync("RacyPublication", scenario);

        Assert.NotEmpty(result.Races);
    }

    /// <summary>The objects are found through a read-only field, a structure, or an immutable collection.</summary>
    [Theory]
    [InlineData("ReadOnlyField", true)]
    [InlineData("ReadOnlyGenericField", true)]
    [InlineData("ReadOnlyStructure", true)]
    [InlineData("Structure", true)]
    [InlineData("StructureCopied", false)]
    [InlineData("StructureWithReadOnlyField", false)]
    [InlineData("StructureInArray", true)]
    [InlineData("StructureByReference", true)]
    [InlineData("GenericStructure", true)]
    [InlineData("LargeStructure", true)]
    [InlineData("NullableStructure", true)]
    [InlineData("GenericNull", true)]
    [InlineData("ImmutableArrayCache", true)]
    [InlineData("ImmutableArrayItem", false)]
    [InlineData("ImmutableArrayLoop", false)]
    [InlineData("ImmutableArrayQuery", true)]
    [InlineData("ImmutableList", true)]
    [InlineData("ImmutableDictionary", true)]
    public async Task WhatAPublishedObjectContains_IsNotARace(string scenario, bool isReported)
    {
        var result = await Execution.RunAsync("OrderedContents", scenario);

        Assert.Empty(result.Races);
        Assert.Equal(isReported, result.Publications.Count > 0);
    }

    [Theory]
    [InlineData("ReadOnlyField", "Child.Value")]
    [InlineData("Structure", "Child.Value")]
    [InlineData("ImmutableArray", "Child.Value")]
    [InlineData("OtherMemory", "Child.Value")]
    [InlineData("TwoReferences", "Root.Two")]
    [InlineData("FieldOfStructure", "Child.Value")]
    [InlineData("EmptyNullable", "Generic`1._value")]
    public async Task WhatAPublishedObjectContains_CanStillRace(string scenario, string name)
    {
        var result = await Execution.RunAsync("RacyContents", scenario);

        Assert.Contains(result.Races.SelectMany(race => race.Accesses), access => access.Field.EndsWith(name, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Structures_KeepTheirValues()
    {
        var expected = await Execution.StartAsync(library: null, variables: [], "ContentValues");
        var actual = await Execution.RunAsync("ContentValues");

        Assert.Equal(0, expected.ExitCode);
        Assert.Equal(expected.Output, actual.Output);
        Assert.Empty(actual.Races);
    }

    [Theory]
    [InlineData("Create")]
    [InlineData("Change")]
    [InlineData("DisposeAsync")]
    [InlineData("DisposeAsyncDuringCallback")]
    [InlineData("SeveralCallbacks")]
    [InlineData("Delay")]
    [InlineData("PeriodicTimer")]
    [InlineData("CancelAfter")]
    public async Task OrdersOfATimer_AreSilent(string scenario)
    {
        var results = await Execution.RunWithAndWithoutDelaysAsync("OrderedTimers", scenario);

        Assert.All(results, AssertSilent);
    }

    [Theory]
    [InlineData("AfterCreation")]
    [InlineData("TwoTimers")]
    [InlineData("SeveralCallbacks")]
    [InlineData("Dispose")]
    public async Task Timers_DoNotHideARace(string scenario)
    {
        var result = await Execution.RunAsync("RacyTimers", scenario);

        Assert.NotEmpty(result.Races);
    }

    [Theory]
    [InlineData("OneThread")]
    [InlineData("Await")]
    [InlineData("Inline")]
    [InlineData("Exception")]
    [InlineData("Exclusive")]
    [InlineData("ConcurrentThenExclusive")]
    [InlineData("SynchronizationContext")]
    [InlineData("ImmutableCollection")]
    [InlineData("ImmutableCollectionInterface")]
    public async Task OrdersOfAScheduler_AreSilent(string scenario)
    {
        var results = await Execution.RunWithAndWithoutDelaysAsync("OrderedSchedulers", scenario);

        Assert.All(results, AssertSilent);
    }

    [Theory]
    [InlineData("Starter", "Counter.Value")]
    [InlineData("TwoSchedulers", "Counter.Value")]
    [InlineData("OutsideOfTheScheduler", "Counter.Value")]
    [InlineData("Concurrent", "Counter.Value")]
    [InlineData("ImmutableCollection", "List`1")]
    public async Task Schedulers_DoNotHideARace(string scenario, string name)
    {
        var result = await Execution.RunAsync("RacySchedulers", scenario);

        Assert.Contains(result.Races.SelectMany(race => race.Accesses), access => access.Field.Contains(name, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("ManualResetEvent")]
    [InlineData("AutoResetEvent")]
    [InlineData("Mutex")]
    [InlineData("Semaphore")]
    [InlineData("WaitAll")]
    [InlineData("WaitAny")]
    [InlineData("SignalAndWait")]
    [InlineData("Registered")]
    [InlineData("TimerDispose")]
    [InlineData("ManualResetEventSlim")]
    [InlineData("CancellationToken")]
    [InlineData("SafeHandle")]
    public async Task OrdersOfAHandle_AreSilent(string scenario)
    {
        var results = await Execution.RunWithAndWithoutDelaysAsync("OrderedHandles", scenario);

        Assert.All(results, AssertSilent);
    }

    [Theory]
    [InlineData("OtherEvent")]
    [InlineData("WaitAny")]
    [InlineData("Timeout")]
    public async Task Handles_DoNotHideARace(string scenario)
    {
        var result = await Execution.RunAsync("RacyHandles", scenario);

        Assert.NotEmpty(result.Races);
    }

    [Theory]
    [InlineData("VolatileRead")]
    [InlineData("UsedResult")]
    [InlineData("CompareExchange")]
    [InlineData("Reference")]
    [InlineData("SpinLock")]
    [InlineData("OnlyUpdates")]
    [InlineData("OrdinaryRead")]
    [InlineData("VolatileWrite")]
    [InlineData("WriteBeforeUpdate")]
    public async Task OrdersOfAnAtomicOperation_AreSilent(string scenario)
    {
        var result = await Execution.RunAsync("OrderedAtomics", scenario);

        Assert.Empty(result.Races);
    }

    [Theory]
    [InlineData("Increment")]
    [InlineData("Decrement")]
    [InlineData("Add")]
    [InlineData("Or")]
    [InlineData("Exchange")]
    [InlineData("WriteAfterUpdate")]
    [InlineData("UpdateAfterWrite")]
    [InlineData("WriteAfterOwnUpdate")]
    [InlineData("Element")]
    [InlineData("CompareExchange")]
    public async Task AtomicOperations_DoNotHideARace(string scenario)
    {
        var result = await Execution.RunAsync("RacyAtomics", scenario);

        Assert.NotEmpty(result.Races);
    }

    [Theory]
    [InlineData("SemaphoreSlim")]
    [InlineData("SemaphoreSlimAsync")]
    [InlineData("Monitor")]
    [InlineData("Barrier")]
    [InlineData("BarrierAction")]
    [InlineData("CountdownEvent")]
    [InlineData("ReaderWriterLockSlim")]
    [InlineData("ReaderWriterLock")]
    [InlineData("SpinLock")]
    [InlineData("UnboundedChannel")]
    [InlineData("BoundedChannel")]
    [InlineData("SingleReaderChannel")]
    [InlineData("ConcurrentQueue")]
    [InlineData("ConcurrentStack")]
    [InlineData("ConcurrentBag")]
    [InlineData("ConcurrentDictionary")]
    [InlineData("ConcurrentDictionaryOtherData")]
    [InlineData("BlockingCollection")]
    [InlineData("Lazy")]
    [InlineData("LazyPublicationOnly")]
    [InlineData("LazyInitializer")]
    [InlineData("CancellationToken")]
    [InlineData("CancellationRequested")]
    [InlineData("TaskCompletionSource")]
    [InlineData("WhenAny")]
    [InlineData("ParallelForEachAsync")]
    [InlineData("AsyncEnumerable")]
    [InlineData("ValueTaskSource")]
    [InlineData("Pipe")]
    [InlineData("WriterAfterReader")]
    [InlineData("WriterAfterUpgradeableReader")]
    [InlineData("OnlyUpgradeableReaders")]
    [InlineData("OldWriterAfterReader")]
    [InlineData("OldWriterReleasedAsReader")]
    [InlineData("OldLockRestored")]
    public async Task SynchronizationOfDotNet_OrdersTheThreads(string scenario)
    {
        var results = await Execution.RunWithAndWithoutDelaysAsync("OrderedSynchronization", scenario);

        Assert.All(results, AssertSilent);
    }

    [Theory]
    [InlineData("Socket")]
    [InlineData("SocketOfIPv6")]
    [InlineData("SocketReply")]
    [InlineData("SocketWithBuffers")]
    [InlineData("SocketAsync")]
    [InlineData("SocketAsyncWithBuffers")]
    [InlineData("NetworkStream")]
    [InlineData("SendFile")]
    [InlineData("Shutdown")]
    [InlineData("Close")]
    [InlineData("ReceiveAfterTheEnd")]
    [InlineData("Collection")]
    [InlineData("UnixSocket")]
    [InlineData("Datagram")]
    [InlineData("ConnectedDatagram")]
    [InlineData("HttpClient")]
    [InlineData("AnonymousPipe")]
    [InlineData("NamedPipe")]
    [InlineData("NamedPipeAsync")]
    [InlineData("File")]
    [InlineData("FileAsync")]
    public async Task DataSentThroughTheSystem_OrdersTheThreads(string scenario)
    {
        var results = await Execution.RunWithAndWithoutDelaysAsync("OrderedTransfers", scenario);

        Assert.All(results, AssertSilent);
    }

    [Theory]
    [InlineData("ChangeAfterSend")]
    [InlineData("OtherDirection")]
    [InlineData("TwoConnections")]
    [InlineData("TwoRequests")]
    [InlineData("SameLog")]
    [InlineData("TwoFiles")]
    public async Task DataSentThroughTheSystem_DoesNotHideARace(string scenario)
    {
        var result = await Execution.RunAsync("RacyTransfers", scenario);

        Assert.NotEmpty(result.Races);
    }

    /// <summary>It depends on timing: .NET shares caches and locks between the requests, and they sometimes order the two requests.</summary>
    [Fact]
    public async Task RaceBetweenTwoHttpRequests_IsFound()
    {
        var results = await Execution.RunManyAsync(10, "RacyTransfers", "TwoHttpRequests");

        Assert.Contains(results, result => result.Races.Count > 0);
    }

    /// <summary>The seed gives the delays again.</summary>
    private static void AssertSilent(Execution result)
        => Assert.True(result.Races.Count == 0, $"seed {result.Seed}: {string.Join('\n', result.Races)}");

    [Fact]
    public async Task SameSeed_GivesTheSameDelays()
    {
        var results = await Task.WhenAll(new ulong[] { 1, 1, 2 }.Select(seed => Execution.RunDelayedAsync(seed, "OrderedDelays", "SameCalls")));

        // The threads don't run in the same order
        var delays = results.Select(result => result.OfKind("delay").Select(line => line.ToString()).Order(StringComparer.Ordinal).ToArray()).ToArray();
        Assert.Equal([1UL, 1UL, 2UL], results.Select(result => result.Seed));
        Assert.InRange(delays[0].Length, 20, 1000);
        Assert.Equal(delays[0], delays[1]);
        Assert.NotEqual(delays[0], delays[2]);
        Assert.All(results, AssertSilent);
        Assert.All(results, result => Assert.Equal(result.OfKind("delay").Count(), Assert.Single(result.OfKind("end")).GetProperty("waits").GetInt32()));

        // The main thread, 2 other ones, 8 work items and 2 callbacks of a timer have their own ones
        Assert.Equal(13, results[0].OfKind("delay").Select(line => line.GetProperty("strand").GetString()).Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public async Task WithoutSeed_TheDelaysAreDifferentEachTime()
    {
        var results = await Task.WhenAll(Execution.RunDelayedAsync(seed: null, "OrderedDelays", "SameCalls"), Execution.RunDelayedAsync(seed: null, "OrderedDelays", "SameCalls"));

        Assert.NotNull(results[0].Seed);
        Assert.NotEqual(results[0].Seed, results[1].Seed);
    }

    [Fact]
    public async Task WithoutDelays_TheThreadsDoNotWait()
    {
        var result = await Execution.RunAsync("OrderedDelays", "SameCalls");

        Assert.Null(result.Seed);
        Assert.Equal(0, Assert.Single(result.OfKind("end")).GetProperty("waits").GetInt32());
    }

    /// <summary>Each program runs one instruction many times. The threads can wait before it and after it.</summary>
    [Theory]
    [InlineData("AtomicOperation", 2)]
    [InlineData("VolatileField", 4)]
    [InlineData("TaskStart", 0)]
    public async Task WaitsOfAThread_AreAroundTheSynchronization(string scenario, int places)
    {
        var result = await Execution.RunDelayedAsync(seed: 1, "OrderedDelays", scenario);

        // The other places run only once
        var waits = result.OfKind("delay").GroupBy(line => line.GetProperty("place").GetString(), StringComparer.Ordinal).Where(group => group.Count() > 1);
        Assert.Equal(places, waits.Count());
    }

    /// <summary>It depends on timing. When the waits block the garbage collector, the longest collections take about 9 milliseconds.</summary>
    [Fact]
    public async Task CollectionDoesNotWait_ForTheDelays()
    {
        var pauses = new List<int>();
        for (var i = 0; i < 3; i++)
        {
            var result = await Execution.RunDelayedAsync(seed: null, "OrderedDelays", "Collections");
            pauses.Add(int.Parse(result.Output, CultureInfo.InvariantCulture));
        }

        Assert.InRange(pauses.Min(), 0, 4000);
    }

    /// <summary>It depends on timing. Without the delays, this race is found in a few runs out of 100.</summary>
    [Fact]
    public async Task Delays_ShowARareRace()
    {
        var results = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => Execution.RunDelayedAsync(seed: null, "RacyDelays")));

        var found = results.Where(result => result.Races.Count > 0).ToArray();
        Assert.InRange(found.Length, 3, 10);
        Assert.All(found, result => Assert.All(result.OfKind("race"), race => Assert.Equal(result.Seed, race.GetProperty("seed").GetUInt64())));
    }

    /// <summary>The origin of the library in the <c>.deps.json</c> file, the patterns, and what must be checked.</summary>
    [Theory]
    [InlineData("project", null, null, true, true)]
    [InlineData("reference", null, null, true, true)]
    [InlineData("package", null, null, true, false)]
    [InlineData("package", "RaceDetector.Lib*", null, true, true)]
    [InlineData("package", "Other; *", null, true, true)]
    [InlineData("package", "*", "*.Library", true, false)]
    [InlineData("project", null, "racedetector.library", true, false)]
    [InlineData("project", null, "*", false, false)]
    [InlineData(null, null, null, true, true)]
    public async Task OnlyTheSelectedCode_IsChecked(string? origin, string? include, string? exclude, bool isProgramChecked, bool isLibraryChecked)
    {
        using var application = new Application(origin);
        foreach (var (scenario, isFound) in new[]
        {
            ("InProgram", isProgramChecked),
            ("CalledByLibrary", isProgramChecked),
            ("ListGivenToLibrary", isProgramChecked),
            ("InLibrary", isLibraryChecked),
        })
        {
            var result = await application.RunAsync(include, exclude, "RacySelection", scenario);

            Assert.True(result.Races.Count > 0 == isFound, $"{scenario}: {string.Join('\n', result.Races)}");
            string[] names = [.. isProgramChecked ? ["RaceDetector.Targets.dll"] : Array.Empty<string>(), .. isLibraryChecked ? ["RaceDetector.Library.dll"] : Array.Empty<string>()];
            var modules = result.OfKind("checked").Select(line => Path.GetFileName(line.GetProperty("module").GetString())).Order(StringComparer.Ordinal);
            Assert.Equal(names.Order(StringComparer.Ordinal), modules);
        }
    }

    /// <summary>The synchronization is followed everywhere, also in a library that is not checked.</summary>
    [Theory]
    [InlineData("LibraryLock", "project")]
    [InlineData("LibraryLock", "package")]
    [InlineData("LibrarySingleton", "project")]
    [InlineData("LibrarySingleton", "package")]
    [InlineData("LibraryExplicitSingleton", "project")]
    [InlineData("LibraryExplicitSingleton", "package")]
    public async Task SynchronizationOfALibrary_IsFollowed(string scenario, string origin)
    {
        using var application = new Application(origin);
        for (var i = 0; i < 3; i++)
        {
            var result = await application.RunAsync(include: null, exclude: null, "OrderedSelection", scenario);

            Assert.Empty(result.Races);
        }
    }

    /// <summary>An assembly of .NET is checked only when a pattern names it.</summary>
    [Theory]
    [InlineData("System.Collections.Immutable", true)]
    [InlineData("System.*", true)]
    [InlineData("*", false)]
    public async Task AssemblyOfDotNet_CanBeChecked(string include, bool isChecked)
    {
        var result = await Execution.RunWithAsync(new() { ["MEZIANTOU_RACE_INCLUDE"] = include }, "OrderedSelection", "Framework");

        Assert.Empty(result.Races);
        Assert.Equal(isChecked, result.OfKind("checked").Any(line => line.GetProperty("module").GetString()!.EndsWith("System.Collections.Immutable.dll", StringComparison.Ordinal)));
        Assert.DoesNotContain(result.OfKind("checked"), line => line.GetProperty("module").GetString()!.Contains("System.Private.", StringComparison.Ordinal));
    }

    /// <summary>.NET uses static counters that the whole process shares. They must not order the program when they are checked.</summary>
    [Fact]
    public async Task CheckingDotNet_DoesNotHideTheRacesOfTheProgram()
    {
        var result = await Execution.RunWithAsync(new() { ["MEZIANTOU_RACE_INCLUDE"] = "System.*;Microsoft.*" }, "RacySelection", "AroundCounterOfDotNet");

        Assert.Contains(result.Races, race => race.Accesses.All(access => access.Field.StartsWith("RaceDetector.Targets.", StringComparison.Ordinal)));
    }

    /// <summary>The methods with a known meaning keep it when their assembly is checked.</summary>
    [Fact]
    public async Task CheckingDotNet_KeepsTheOrderOfItsMethods()
    {
        var result = await Execution.RunWithAsync(new() { ["MEZIANTOU_RACE_INCLUDE"] = "System.Net.Sockets" }, "OrderedTransfers", "SocketAsync");

        Assert.Contains(result.OfKind("checked"), line => line.GetProperty("module").GetString()!.EndsWith("System.Net.Sockets.dll", StringComparison.Ordinal));
        Assert.DoesNotContain(result.Races, race => race.Accesses.Any(access => access.Field.StartsWith("RaceDetector.Targets.", StringComparison.Ordinal)));
    }

    /// <summary>A collection is still checked as a whole, and not field by field.</summary>
    [Theory]
    [InlineData("LinkedList")]
    [InlineData("SortedDictionary")]
    public async Task CheckingDotNet_KeepsTheRacesOfItsCollections(string collection)
    {
        var result = await Execution.RunWithAsync(new() { ["MEZIANTOU_RACE_INCLUDE"] = "System.Collections" }, "RacyContainerRead", collection);

        Assert.Contains(result.OfKind("checked"), line => line.GetProperty("module").GetString()!.EndsWith("System.Collections.dll", StringComparison.Ordinal));
        Assert.Single(result.Races);
    }

    /// <summary>The limit is much lower than what these programs need.</summary>
    [Theory]
    [InlineData("Objects")]
    [InlineData("Array")]
    [InlineData("Locks")]
    [InlineData("Tasks")]
    [InlineData("Published")]
    [InlineData("Recursion")]
    public async Task MemoryLimit_GivesNoFalseRace_AndIsReportedOnce(string scenario)
    {
        var result = await Execution.RunWithAsync(new() { ["MEZIANTOU_RACE_MEMORY"] = "8" }, "OrderedMemory", scenario);

        Assert.Empty(result.Races);
        var warning = Assert.Single(result.OfKind("warning"), warning => warning.GetProperty("resource").GetString() == "memory");
        Assert.Contains("races may be missed", warning.GetProperty("message").GetString(), StringComparison.Ordinal);
        // A garbage collection needs a little more for a moment
        Assert.InRange(Assert.Single(result.OfKind("end")).GetProperty("memory").GetInt64(), 1, 12 * 1024 * 1024);
    }

    [Theory]
    [InlineData("Objects")]
    [InlineData("Tasks")]
    public async Task DefaultMemoryLimit_IsNotReachedByASmallProgram(string scenario)
    {
        var result = await Execution.RunAsync("OrderedMemory", scenario);

        Assert.Empty(result.Races);
        Assert.InRange(Assert.Single(result.OfKind("end")).GetProperty("memory").GetInt64(), 1, 256 * 1024 * 1024);
    }

    [Fact]
    public async Task MemoryLimit_ForgetsTheOldestAccessesFirst()
    {
        Dictionary<string, string> limit = new() { ["MEZIANTOU_RACE_MEMORY"] = "8" };

        Assert.NotEmpty((await Execution.RunAsync("RacyMemory", "Old")).Races);
        Assert.NotEmpty((await Execution.RunWithAsync(limit, "RacyMemory", "Recent")).Races);
        var old = await Execution.RunWithAsync(limit, "RacyMemory", "Old");
        Assert.Empty(old.Races);
        Assert.NotEmpty(old.OfKind("warning"));
    }

    [Theory]
    [InlineData("WriteUnderReadLock")]
    [InlineData("WriteUnderOldReadLock")]
    [InlineData("AfterWriteLock")]
    [InlineData("Lazy")]
    [InlineData("CancellationToken")]
    [InlineData("ConcurrentDictionary")]
    [InlineData("OwnChannel")]
    [InlineData("OwnSemaphoreSlim")]
    [InlineData("OwnBlockingCollection")]
    [InlineData("OwnTasks")]
    [InlineData("OwnReaderWriterLockSlim")]
    [InlineData("WriteUnderUpgradeableLock")]
    [InlineData("ReadAfterUpgradeableLock")]
    public async Task SynchronizationOfDotNet_DoesNotHideARace(string scenario)
    {
        var results = await Execution.RunWithAndWithoutDelaysAsync("RacySynchronization", scenario);

        Assert.All(results, result => Assert.NotEmpty(result.Races));
    }

    [Theory]
    [InlineData("RacyContainerWrites")]
    [InlineData("RacyContainerRead")]
    [InlineData("RacyContainerWriteAfterRead")]
    public async Task CollectionChangedWithoutLock_IsARace(string scenario)
    {
        var result = await Execution.RunAsync(scenario);

        // Each collection is created, with its change, on a different line
        var lines = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Sources", "Containers.cs"));
        var expected = lines.Select(line => line.Trim()).Where(line => line.StartsWith("return new(", StringComparison.Ordinal)).Order(StringComparer.Ordinal);
        var changes = result.Races.Select(race => race.Accesses.First(access => access.Operation == "write").Stack[0].Text);
        Assert.Equal(expected, changes.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("OrderedContainerReads")]
    [InlineData("OrderedContainerLocked")]
    public async Task CollectionUsedCorrectly_IsSilent(string scenario)
    {
        var result = await Execution.RunAsync(scenario);

        Assert.Empty(result.Races);
    }

    [Theory]
    [InlineData("Published")]
    [InlineData("CopyOnWrite")]
    [InlineData("OwnCollections")]
    [InlineData("Synchronized")]
    [InlineData("AfterCollection")]
    [InlineData("InsideDotNet")]
    [InlineData("ThreadStatic")]
    public async Task CorrectSharingOfACollection_IsSilent(string scenario)
    {
        var result = await Execution.RunAsync("OrderedContainerUse", scenario);

        Assert.Empty(result.Races);
    }

    [Fact]
    public async Task RaceOfACollection_StartsAtTheCaller()
    {
        var result = await Execution.RunAsync("RacyContainerRead", "Dictionary");

        var race = Assert.Single(result.Races);
        Assert.Equal(["write", "read"], race.Accesses.Select(access => access.Operation));
        Assert.Equal(
            ["System.Collections.Generic.Dictionary`2.set_Item", "System.Collections.Generic.Dictionary`2.TryGetValue"],
            race.Accesses.Select(access => access.Field));
        Assert.All(race.Accesses, access => Assert.Equal("""return new(() => dictionary["b"] = 2, () => dictionary.TryGetValue("a", out _));""", access.Stack[0].Text));
    }

    [Fact]
    public async Task RaceOfACollection_NamesTheMethodThatWasCalled()
    {
        // List.Add calls other methods of the list when the array is full
        var result = await Execution.RunAsync("RacyContainerAcrossCollection");

        var race = Assert.Single(result.Races);
        Assert.All(race.Accesses, access => Assert.Equal("System.Collections.Generic.List`1.Add", access.Field));
        Assert.All(race.Accesses, access => Assert.Equal("Unordered.Run(() => list.Add(1));", access.Stack[0].Text));
    }

    [Fact]
    public async Task OrderedAccesses_AreSilent()
    {
        var results = await Execution.RunManyAsync(10, "Ordered");

        Assert.All(results, result => Assert.Empty(result.Races));
    }

    /// <summary>The test framework has thousands of methods that were not written for these tests.</summary>
    [Fact]
    public async Task LargeProgram_Works()
    {
        var path = typeof(RaceDetectorTests).Assembly.Location;
        // By default, the program creates this folder next to itself, where it may not have the right to write
        var directory = Directory.CreateTempSubdirectory("race-");
        Execution result;
        try
        {
            result = await Execution.StartProgramAsync(path, DetectorLibrary.GetPath(), new() { ["MEZIANTOU_RACE_INCLUDE"] = "*;xunit*" }, "--list-tests", "--results-directory", directory.FullName);
        }
        finally
        {
            directory.Delete(recursive: true);
        }

        Assert.True(result.ExitCode == 0, $"Exit code {result.ExitCode}\n{result.Output}\n{result.Error}");
        Assert.Contains(nameof(LargeProgram_Works), result.Output, StringComparison.Ordinal);
        Assert.Empty(result.OfKind("error"));
        Assert.Empty(result.OfKind("skipped"));
        Assert.Single(result.OfKind("end"));
        Assert.Contains(result.OfKind("checked"), line => line.GetProperty("module").GetString()!.EndsWith("xunit.v3.core.dll", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Race_IsFound_WhenTheObjectMoves()
    {
        var results = await Execution.RunManyAsync(5, "RaceAcrossCollection");

        Assert.All(results, result => Assert.NotEmpty(result.Races));
    }

    [Fact]
    public async Task ReusedAddresses_AreSilent()
    {
        var results = await Execution.RunManyAsync(5, "ReusedAddresses");

        Assert.All(results, result => Assert.Empty(result.Races));
    }

    [GeneratedRegex("^(?<name>[A-Za-z]+): calls=(?<calls>[0-9]+) moved=[0-9]+ wrong=(?<wrong>[0-9]+) collections=(?<collections>[0-9]+)", RegexOptions.ExplicitCapture | RegexOptions.Multiline, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ProbeLine();

    /// <summary>The work that an input leaves running still belongs to it.</summary>
    [Theory]
    [InlineData("SameInput", 11, 11)]
    [InlineData("WorkLeftRunning", 10, 12)]
    [InlineData("LongLivedWorker", 11, 11)]
    [InlineData("StartedBefore", 10, 10)]
    [InlineData("WithoutInput", null, null)]
    public async Task Reports_GiveTheInputOfEachAccess(string scenario, int? first, int? second)
    {
        foreach (var result in await Execution.RunManyAsync(5, "RacyInputs", scenario))
        {
            Assert.NotEmpty(result.Races);
            Assert.All(result.Races, race => Assert.Equal([first, second], race.Accesses.Select(access => access.Input).Order()));
        }
    }

    [Fact]
    public async Task RaceSeenAgain_IsCountedAndGivesTheOtherInputs()
    {
        var result = await Execution.RunAsync("RacyInputs", "SameInput");

        var reports = result.OfKind("race").Select(race => race.GetProperty("report").GetInt32()).ToArray();
        Assert.Equal(reports.Distinct(), reports);
        var again = result.OfKind("again").Select(line => Assert.Single(line.GetProperty("inputs").EnumerateArray().Select(input => input.GetProperty("input").GetInt32()).Distinct())).ToHashSet();
        Assert.Equal([12, 13], again.Order());

        // Also before the end, as the process can be killed
        var counts = result.OfKind("count").GroupBy(line => line.GetProperty("report").GetInt32()).Select(group => string.Join(' ', group.Select(line => line.GetProperty("count").GetInt32())));
        Assert.Contains("2 3", counts);
    }
}
