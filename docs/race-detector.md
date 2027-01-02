# Finding data races and deadlocks

A **data race** happens when two threads use the same memory without synchronization, and at least one of them writes. The result depends on the timing, so the bug is rare and hard to reproduce. A **deadlock** happens when threads wait for each other for ever.

`dotnet fuzz race` runs your code with a detector that records which thread uses which memory, and what orders the threads. It reports the problem even when nothing went wrong in this run.

- [Start](#start)
- [Read a race](#read-a-race)
- [Read a deadlock](#read-a-deadlock)
- [Find more](#find-more)
- [Hide a report](#hide-a-report)
- [What is checked](#what-is-checked)
- [Limitations](#limitations)
- [Cost](#cost)
- [When it doesn't work](#when-it-doesnt-work)

## Start

On a fuzz target, with the inputs that the fuzzer already found:

```shell
dotnet fuzz run -t ParseHeader --max-time 60s
dotnet fuzz race -t ParseHeader
```

On your tests, or on any other program:

```shell
dotnet fuzz race -- dotnet test
dotnet fuzz race -- dotnet MyApp.dll
```

The code under test must use several threads. A target that only parses its input on one thread has no race to find.

The exit code is 1 when there is a race or a deadlock, so the command can run in a CI job. All the options are in the [command-line reference](cli.md#race).

## Read a race

```
==race== MyParser.Cache.Entry.Count
First: write by thread 4
   at MyParser.Cache.Add in /src/MyParser/Cache.cs:line 42
Then: read by thread 6
   at MyParser.Cache.Trim in /src/MyParser/Cache.cs:line 58
```

The first line is the field, the array element or the collection. Then come the two accesses, with their stacks. Nothing orders them: in another run, they can happen in the other order, or at the same time.

The usual fixes are:

- use the same lock for **both** accesses, including the one that only reads;
- use `Interlocked` for a counter, in all the places that use it;
- use a concurrent collection, or give each thread its own object;
- wait for the end of the other thread before the access, with `await` or `Join`.

A `==publication==` is an object that a thread gives to another one through an ordinary field. .NET guarantees that the other thread sees the content of the object, so this is often harmless. It doesn't change the exit code, unless you use `--publication`.

## Read a deadlock

`==possible deadlock==` means that threads take the same locks in different orders. Each thread of the report holds a lock that another one requests. Take the locks in the same order everywhere, or use a single lock.

`==deadlock==` means that the threads are really blocked.

## Find more

The detector only sees the code that runs. To find more:

- **run more inputs**: fuzz first, then give the corpus to `race`;
- **use `--delay`**: an unrelated lock or an atomic operation can order two accesses by accident, and hide a race. The delays change the timing, so that this happens less often;
- **use `--repeat`** when the work of the threads depends on the timing.

## Hide a report

Write the name of the method, the field, the collection or the lock in a file, and use `--suppress`:

```
# The statistics don't have to be exact
MyParser.Statistics.*
```

Each hidden report is counted in the last line of the output.

## What is checked

By default, the detector checks the accesses of your projects, and of the assemblies that they reference by path. **The packages are not checked**: use `--include` with the name of their assemblies, such as `--include "MyCompany.*"`. The assemblies `System.*` and `Microsoft.*` must be named: `--include "*"` doesn't add them. `--exclude` removes some assemblies. The synchronization is followed everywhere, so a lock taken in a package counts.

It knows `lock`, `Monitor`, `Lock`, `Interlocked`, `Volatile`, the reader-writer locks, semaphores, mutexes and events, threads, tasks, `async` methods, timers, channels, `Lazy<T>`, the concurrent collections, and the data sent through sockets, pipes and files.

It checks the fields, the elements of arrays, spans and `ref` variables, and the collections of .NET such as `List<T>`, `Dictionary<TKey, TValue>` and `StringBuilder`. For a collection, a method that can change it counts as a write, even when it doesn't change anything.

## Limitations

**No report doesn't mean no bug.** These are not found:

- the code that didn't run, and the races between processes;
- a race hidden by an accidental order (see [Find more](#find-more));
- an ordinary access that conflicts with a `volatile` field or with `Volatile`;
- bugs that are not data races: a check and an action that are each under a lock, but not together;
- a collection inside another type of .NET, and `Hashtable`;
- a race between two tasks that a custom `TaskScheduler` runs one after the other in the same work item, when it could also run them at the same time;
- a deadlock with `SemaphoreSlim.WaitAsync`, or between a thread and a `Task.WaitAll`;
- a race on a field whose type is an enumeration, or a structure of .NET that is not a common value (`int?`, `DateTime`, `Guid`, numbers, tuples...), when it is only used through its methods;
- what was forgotten at the memory limit. A warning says when this happens.

**A report can be wrong** when the detector doesn't see what orders the threads:

- memory-mapped files, a file used under two different paths, and named mutexes or events opened more than once;
- a connection that is accepted without any data, and HTTP/3;
- synchronization written in native code;
- an object that a package stores in an ordinary field, when this package isn't checked.

Please report the other cases: a correct program must have no report.

**Platforms:** .NET 10 and 11, on Windows, macOS and Linux (glibc 2.28 or later, and musl), x64 and Arm64. Native AOT isn't supported. The .NET Framework isn't supported.

## Cost

The detector records each access of the checked code, so the cost depends on what this code does. On macOS Arm64, with .NET 11:

| Program | Without the detector | With it |
|---|---|---|
| 1,078 tests, where the checked code is a small part of the work | 45 s | 151 s |
| 124 tests that run long loops in the checked code | 22 s | 7 to 9 minutes |

The detector uses up to 1 GB in each process, or the value of `--detector-memory`. Small programs need less than 10 MB. To go faster, exclude the code that does long computations on one thread with `--exclude`, or use `--no-deadlocks`.

## When it doesn't work

The command fails with exit code 2, and never says that there is no race, when:

- diagnostics are disabled with `DOTNET_EnableDiagnostics=0` or `DOTNET_EnableDiagnostics_Profiler=0`;
- another profiler is active, such as one for code coverage or for monitoring;
- no assembly is checked: use `--include`.
