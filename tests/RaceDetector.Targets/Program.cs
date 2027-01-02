using System.Globalization;
using RaceDetector.Targets;

// The programs that the tests run under the race detector, one execution per process.
// Usage: RaceDetector.Targets <name> [option]

var option = args.ElementAtOrDefault(1);
return args.FirstOrDefault() switch
{
    "Probe" => Probe.Run(),
    "ProbeAddress" => Probe.RunWithAddress(),
    "LostUpdate" => PlantedBugs.LostUpdate(option),
    "LostUpdateThenWait" => PlantedBugs.LostUpdateThenWait(option!),
    "SharedDictionary" => PlantedBugs.SharedDictionary(option),
    "HiddenByCounter" => PlantedBugs.HiddenByCounter(option),
    "OrderedByCounter" => PlantedBugs.OrderedByCounter(),
    "LockOrder" => PlantedBugs.LockOrder(option),
    "CheckThenAct" => PlantedBugs.CheckThenAct(),
    "AwaitAtomicity" => await PlantedBugs.AwaitAtomicity(),
    "UseAfterClose" => PlantedBugs.UseAfterClose(),
    "Children" => await Children.Run(),
    "Stacks" => Stacks.Run(option),
    "ExceptionLines" => Stacks.ExceptionLines(),
    "SharedServices" => Orders.SharedServices(option),
    "Ordered" => Orders.Ordered(),
    "OrderedTypes" => Types.Ordered(option),
    "RacyTypes" => Types.Racy(option),
    "ElementValues" => Elements.Values(),
    "ContentValues" => Contents.Values(),
    "OrderedContents" => Contents.Ordered(option),
    "RacyContents" => Contents.Racy(option),
    "OrderedElements" => Elements.Ordered(option),
    "RacyElements" => Elements.Racy(option),
    "OrderedPublication" => Publication.Ordered(option),
    "RacyPublication" => Publication.Racy(option),
    "OrderedTimers" => await Timers.Ordered(option),
    "OrderedSchedulers" => await Schedulers.Ordered(option),
    "RacySchedulers" => Schedulers.Racy(option),
    "OrderedSynchronization" => await Synchronization.Ordered(option),
    "RacySynchronization" => Synchronization.Racy(option),
    "OrderedTransfers" => await Transfers.Ordered(option),
    "RacyTransfers" => await Transfers.Racy(option),
    "OrderedMemory" => Memory.Ordered(option),
    "RacyMemory" => Memory.Racy(option),
    "OrderedSelection" => Selection.Ordered(option),
    "RacySelection" => Selection.Racy(option),
    "OrderedDelays" => Delays.Ordered(option),
    "RacyDelays" => Delays.Racy(),
    "OrderedLocks" => await Deadlocks.Ordered(option),
    "RacyLocks" => await Deadlocks.Possible(option),
    "BlockedLocks" => Deadlocks.Actual(option),
    "RacyInputs" => Inputs.Racy(option),
    "RacyContainerWrites" => Containers.TwoWrites(option),
    "RacyContainerRead" => Containers.ReadAfterWrite(option),
    "RacyContainerWriteAfterRead" => Containers.WriteAfterRead(option),
    "OrderedContainerReads" => Containers.OnlyReads(option),
    "OrderedContainerLocked" => Containers.Locked(option),
    "OrderedContainerUse" => Containers.OrderedUse(option),
    "RacyContainerAcrossCollection" => Containers.RaceAcrossCollection(),
    "OrderedAtomics" => Atomics.Ordered(option),
    "RacyAtomics" => Atomics.Racy(option),
    "OrderedHandles" => WaitHandles.Ordered(option),
    "RacyHandles" => WaitHandles.Racy(option),
    "RacyTimers" => Timers.Racy(option),
    "RaceAcrossCollection" => Collections.RaceAcrossCollection(),
    "ReusedAddresses" => Collections.ReusedAddresses(),
    "CollectionTime" => Collections.CollectionTime(),
    "GenerateRandomPrograms" => RandomPrograms.Generate(args[1], int.Parse(args[2], CultureInfo.InvariantCulture), int.Parse(args[3], CultureInfo.InvariantCulture)),
    "RandomPrograms" => RandomPrograms.Run(args[1]),
    _ => UnknownTarget(args.FirstOrDefault()),
};

static int UnknownTarget(string? name)
{
    Console.Error.WriteLine($"Unknown target: '{name}'");
    return 2;
}
