# Specification: race and deadlock detector

Status: draft. Nothing described here exists yet.

The fuzzer finds crashes, but it can't find most threading bugs: an input that triggers a data race usually still gives the right result, and a crash caused by timing often doesn't happen again. This document specifies a detector that reports data races and lock-order deadlocks while the corpus runs. It is a native .NET profiler written in Rust.

It says **what** the detector must do and how to check it. It doesn't say how the detector works inside, except where .NET leaves no choice.

- [Goals](#goals)
- [Terms](#terms)
- [What is checked](#what-is-checked)
- [What orders threads](#what-orders-threads)
- [Data races](#data-races)
- [Deadlocks](#deadlocks)
- [Reports](#reports)
- [Fuzzer integration](#fuzzer-integration)
- [Platforms and packaging](#platforms-and-packaging)
- [Constraints on the implementation](#constraints-on-the-implementation)
- [Tests](#tests)
- [Pass criteria](#pass-criteria)
- [Milestones](#milestones)
- [Decisions](#decisions)
- [Sources](#sources)

## Goals

1. Report a data race from a single execution, even when the two accesses don't collide and the result is right.
2. Report two locks taken in opposite orders, even when the threads don't block each other.
3. Say which input caused the report, and save it.
4. Work on Windows, macOS, Linux glibc and Linux musl, on x64 and Arm64.
5. Need no other project at run time, and no change to the code under test.

**Finding issues comes before speed.** A slow detector that finds a race is better than a fast one that misses it. When a choice trades one for the other, keep the detection. There is no target for the speed or the memory for now.

**Out of scope:**

- Choosing the schedule of the threads. A tool that controls it can find more ordering bugs and replay them exactly; this one doesn't.
- Logic bugs under correct locks, such as a check and an action in two separate critical sections. These are not data races. Only a test that checks the result finds them.
- Bugs caused only by the memory ordering of a CPU, such as a missing barrier between two `volatile` fields.
- .NET Framework, Mono, native AOT applications, and 32-bit processes.

## Terms

| Term | Meaning |
|---|---|
| Access | A read or a write of memory by one thread, with the bytes it touches |
| Conflict | Two accesses by different threads that share a byte, when at least one is a write |
| Order | *A* is ordered before *B* when a chain of program order and synchronization leads from *A* to *B* |
| Data race | A conflict where neither access is ordered before the other, and at least one is an ordinary access |
| Release | Makes what the thread did so far visible to whoever acquires the same object later |
| Acquire | Puts the thread after the releases of the same object that came before |
| Checked code | The code whose memory accesses are checked |
| Hook | A call to the detector, added to a method |

**MUST** marks a requirement with a test. **SHOULD** marks a preference that can be dropped with a written reason.

## What is checked

**C1.** In checked code, these accesses MUST be checked: instance and static fields, array elements, accesses through `ref`, `Span<T>` and pointers, structs copied as a whole, and block copies and fills.

**C2.** Checked code is the same selection as for the instrumentation: the user code of the target by default, changed with `--include` and `--exclude`.

**C3.** The ordinary collections of .NET (`List<T>`, `Dictionary<TKey, TValue>`, `HashSet<T>`, `Queue<T>`, `Stack<T>`, `SortedDictionary<TKey, TValue>`…) and `StringBuilder` MUST be checked too. Two threads that use one without a lock is a bug of the caller, and the report MUST point to the caller.

**C4.** The synchronization inside .NET MUST be followed, although its memory accesses are not checked. Most of the ordering of a program comes from there.

**C5.** These MUST NOT be reported:

- `readonly` fields, which only a constructor writes;
- thread-static fields;
- the fields that the compiler generates for its own use: cached delegates, and the state of async methods and iterators;
- the stack of the current thread;
- races where both sides are inside .NET and no checked code is responsible.

**C6.** The fuzzing assemblies (`Meziantou.FuzzTesting.*`) MUST be excluded. Their shared memory and logs are not synchronized the way user code is.

**C7.** A method that the detector can't rewrite MUST run unchanged, and be counted. The counts are shown with `-v`. A method of the checked code that is skipped MUST give a warning.

## What orders threads

The rules follow the [.NET memory model](https://github.com/dotnet/runtime/blob/main/docs/design/specs/Memory-model.md), not ECMA-335, which is weaker.

### Atomic operations

**O1.** `Volatile.Read` and reads with the `volatile.` prefix acquire. `Volatile.Write` and writes with the prefix release.

**O2.** The methods of `Interlocked` release and acquire, except as in O3. They don't conflict with each other or with volatile accesses.

**O3. An update whose result is not used only releases.** In `Interlocked.Increment(ref calls);`, the thread learns nothing about who updated the counter before. Ordering it after them would hide races between threads that only share a statistics counter.

- It applies when the value returned by `Increment`, `Decrement`, `Add`, `And`, `Or` or `Exchange` is discarded, for a numeric type.
- It MUST NOT apply to `CompareExchange`: code often ignores its result and reads the field again to see who won.
- It MUST NOT apply to references.
- Someone who later reads the counter with `Volatile.Read`, or uses the result of an `Interlocked` method, is still ordered after the update.

**O4.** An ordinary write that conflicts with an `Interlocked` update of a number is a race: one of the two can be lost.

### Publishing an object

**O5.** .NET guarantees that whoever reads a reference sees what was written to the object before the reference was stored, even with ordinary accesses. So reading the content of the object MUST NOT be reported because of how its reference was shared.

**O6.** The reference itself can still be a race, when it is read and written with ordinary accesses. It is reported as a *publication* race, a separate kind, because it is often harmless (a cache that any thread can fill).

### Synchronization of .NET

**O7.** These MUST order threads:

| Operation | Order |
|---|---|
| `lock`, `Monitor`, `System.Threading.Lock`, synchronized methods | Leaving is before the next entry |
| `Monitor.Wait` | Releases the lock, then takes it again |
| `Thread.Start`, `Thread.Join` | The start is before the thread's first action; its last action is before the return of `Join` |
| `ThreadPool`, `Task`, `Parallel`, timers | Queueing a work item is before running it; its end is before whoever waits for it |
| `await` | What was awaited is before the continuation, with compiler-generated and runtime async |
| `SemaphoreSlim`, `Semaphore`, `Mutex`, events, `Barrier`, `CountdownEvent` | The signal is before the wait that it ends |
| `ReaderWriterLockSlim` | Writers are ordered with everyone. Readers are **not** ordered with each other |
| Channels and concurrent collections | Adding an item is before taking it |
| `Lazy<T>`, `LazyInitializer` | The creation is before each use of the value |
| Static constructors | The end is before any use of the type by another thread |
| `CancellationToken` | The cancellation is before its callbacks |
| `Thread.MemoryBarrier`, `Interlocked.MemoryBarrier` | Not followed. Code ordered only by a barrier can give a false report, which the documentation MUST say |

**O8.** Types built on these operations, in .NET or in packages, MUST work without being listed.

**O9. No accidental order inside .NET.** Two unrelated work items MUST NOT be ordered because both use the thread pool, the allocator, a logger of the runtime or any other shared service. This is as important as O7: too much order hides races without any sign.

**O10.** Two work items that run one after the other on the same pool thread SHOULD NOT be ordered because of it. If this isn't done, it is a documented limitation.

**O11.** Data sent through a socket, a pipe or a file is before its reception in the same process, when .NET's own types are used. This can be approximate, in the direction of more order.

## Data races

**R1.** A race MUST be reported when the second access happens, if the detector still remembers the first.

**R2.** The detector MAY forget old accesses when its memory is full, but it SHOULD keep as many as it can. Forgetting MUST only cause missed races, never false ones. It MUST NOT forget an order that it would still need.

**R3.** A garbage collection moves objects. The detector MUST NOT confuse an object with another that had the same address before. It MAY lose the history.

**R4.** The same applies to memory that is freed and allocated again: pooled arrays returned by the program are still the same memory, but native memory and thread stacks are not.

**R5.** When the order of two accesses is uncertain, the detector assumes that they are ordered. The only accepted exception is the memory barriers of O7.

**R6.** When the detector runs out of a resource and may miss something that it normally finds, it MUST say so once in the output. A quiet run must mean something.

**R7.** Delays: with `--delay`, the detector makes threads wait for a short random time around synchronization, to open narrow windows. The decisions come from a seed, which is in each report. The same seed gives the same decisions for a thread that makes the same calls. It doesn't promise the same schedule.

## Deadlocks

**D1.** A *possible deadlock* MUST be reported when threads take the same locks in different orders, in a cycle of two or more locks, even if the threads never wait for each other.

**D2.** It MUST NOT be reported when:

- a single thread uses both orders;
- another lock, held in both cases, keeps the threads apart;
- the second lock is requested with a time limit, or with a `TryEnter` that doesn't wait.

**D3.** It covers `lock`, `Monitor`, `Lock`, synchronized methods, `Mutex`, and the write and upgradeable locks of `ReaderWriterLockSlim`. `Monitor.Wait` takes its lock again, which counts as a request.

**D4.** `SemaphoreSlim` and `Semaphore` with an initial count of 1 count as a lock only while the thread that takes them is the one that releases them. Otherwise they are signals, and are ignored.

**D5.** An *actual deadlock* MUST be reported within 5 seconds, when threads wait for each other's locks and can't continue. The detector MUST NOT report threads that are only slow.

**D6.** The actual deadlocks include a thread that blocks on a task or on another thread (`Wait`, `Result`, `Join`) while it holds a lock that this one needs.

**D7.** The order of locks MUST survive garbage collections.

**D8. Later, optional:** follow `SemaphoreSlim.WaitAsync` as a lock that belongs to an async operation rather than a thread. No tool tried during the evaluation found a lock-order bug of this kind without controlling the schedule.

## Reports

**P1.** A report has:

- its kind: `race`, `publication`, `possible-deadlock` or `deadlock`;
- for each side: read, write or `Interlocked` update, the field, element or type, the thread, and the stack with methods, files and lines;
- for a deadlock: each lock, with the name that the code gives it when it is certain;
- the input of each side, and the seed of the delays.

**P2.** Both stacks are required. A report with a single stack is hard to act on.

**P3.** The stacks start at the code under test. The frames of .NET above it are removed, as in the crash reports.

**P4.** The same pair of places is reported once per run, with the number of times it was seen and the smallest input that showed it.

**P5.** `--suppress <file>` hides the reports with a method, field or lock that matches a line of the file (`*` is a wildcard, `#` starts a comment). The output says how many were hidden.

**P6.** If the detector was requested but is not active, the command MUST fail. The runtime continues without a profiler that it can't load, and `DOTNET_EnableDiagnostics=0` disables profilers, so the engine MUST check that the detector answers before it runs an input. It must never print "no race" when nothing was checked.

## Fuzzer integration

**F1.** `dotnet fuzz race` runs inputs of a target under the detector:

```shell
dotnet fuzz race -t ParseHeader                      # the corpus and the regressions
dotnet fuzz race -t ParseHeader crashes/race-1ad427  # one input
dotnet fuzz race -- dotnet test                      # any command that starts .NET
```

| Option | |
|---|---|
| `--repeat <n>` | Run each input *n* times (default: 1) |
| `--delay`, `--seed <n>` | See R7 |
| `--include`, `--exclude` | See C2 |
| `--suppress <file>` | See P5 |
| `--no-deadlocks` | Only look for races |

**F2.** The target runs without the coverage and comparison instrumentation. Their hooks write to shared memory without synchronization, which would give false reports, and some use `Interlocked`, which would hide races.

**F3.** The agent tells the detector when each input starts and ends. All the reports of an input MUST be available before the agent sends its result.

**F4.** Work that an input leaves running can race with the next input. The report then names both inputs, and is saved with both.

**F5.** A finding is saved in `crashes/` as `race-<hash>` or `deadlock-<hash>`, with its report. The hash depends on the kind, the methods and the members, not on addresses, thread ids or timing.

**F6.** `repro` on such a file runs it under the detector, with its seed. It reports whether the race was seen again, and how many attempts it took.

**F7.** The exit codes are those of the other commands: 0 when nothing is found, 1 for a finding, 2 for an error. Publication races are printed, but don't change the exit code unless `--publication` is used. With `-- <command>`, when nothing is found and the command fails, its own exit code is returned.

**F8.** The memory limit and the timeout of the target MUST take the detector into account: its own memory is not counted against the target, and the timeout is multiplied by a documented factor. Otherwise, the engine would report false memory and timeout crashes.

**F9.** With `-- <command>`, the child processes are checked too. The reports of all the processes are merged.

**F10. Later, optional:** use the detector during `run`, on the inputs that enter the corpus.

## Platforms and packaging

**T1.** .NET 10 and 11, in Debug and Release, with and without tiered compilation, including assemblies built with runtime async. The libraries of .NET 11 are themselves built with it.

**T2.** Eight builds. Each one MUST be built **and tested** on its platform:

| Platform | Rust target | CI |
|---|---|---|
| Windows x64 | `x86_64-pc-windows-msvc` | `windows-latest` |
| Windows Arm64 | `aarch64-pc-windows-msvc` | `windows-11-arm` |
| macOS Arm64 | `aarch64-apple-darwin` | `macos-latest` |
| macOS x64 | `x86_64-apple-darwin` | `macos-15-intel` |
| Linux x64 | `x86_64-unknown-linux-gnu` | `ubuntu-latest` |
| Linux Arm64 | `aarch64-unknown-linux-gnu` | `ubuntu-24.04-arm` |
| Linux musl x64 | `x86_64-unknown-linux-musl` | Alpine container on `ubuntu-latest` |
| Linux musl Arm64 | `aarch64-unknown-linux-musl` | Alpine container on `ubuntu-24.04-arm` |

**T3.** The glibc builds MUST load on the oldest distribution that .NET 11 supports (RHEL 8, glibc 2.28), and the musl builds on the oldest Alpine that .NET 10 supports (3.21). CI checks the symbol versions of the library and loads it there.

**T4.** The musl builds MUST link the C library dynamically (`-C target-feature=-crt-static`): a second copy of it in the process is not supported. They MUST load in the official .NET Alpine images without installing anything.

**T5.** The eight libraries ship in the package of the engine, `Meziantou.FuzzTesting.Engine`, like the agent. `dotnet fuzz` contains all of them, as the tool is the same on all platforms. A project that references the engine only gets the library of its own platform in its output: the one of its `RuntimeIdentifier`, or of the machine that builds it. The release fails if one of the eight is missing. Together, they SHOULD add less than 10 MB to the package.

**T6.** `dotnet build` and `dotnet test` MUST work without Rust. The tests of the detector are then skipped with a message. On CI, a missing library is an error.

**T7.** An unsupported platform or version of .NET gives a clear error, not a partial result.

## Constraints on the implementation

### Imposed by .NET

- Only one profiler can be loaded in a process. If another is configured, `race` fails and says so.
- The `DOTNET_` names of the profiler variables exist only since .NET 11. Use the `CORECLR_` names, which both versions accept, with the path variable of the architecture (`CORECLR_PROFILER_PATH_64`, `CORECLR_PROFILER_PATH_ARM64`).
- Precompiled code must be disabled, otherwise the code of .NET runs without hooks.
- A method body can be replaced when its module loads, before it is compiled. Everything that is needed must be known by then.
- Runtime async methods restrict the rewriter: a `ref` local or a span doesn't survive a suspension, `localloc` and the `tail.` prefix are forbidden, and a suspension can't be inside an exception handler. A method can resume on another thread, so nothing about the current thread can be kept across an `await`.
- A hook runs inside a managed method. It must not call back into the runtime, allocate managed memory, or block a garbage collection for long.
- Asynchronous stack walks through the profiling API are not reliable on all platforms.

### Rust

- One `cdylib` crate, with `panic = "abort"`. No panic can cross the boundary with .NET.
- No third-party crate at run time. The few functions needed from the system are declared by hand.
- The declarations of the profiling interfaces come from the headers of `dotnet/runtime`, under the MIT licence, with its notice.
- The core (order, memory history, lock graph) doesn't depend on .NET, and can be tested by replaying a list of events.
- Each `unsafe` block has one unsafe operation, and a `// SAFETY:` comment that says why it is valid.
- The toolchain is pinned in `rust-toolchain.toml`, so a new version of clippy doesn't break the build by surprise.
- `cargo fmt --check` and `cargo clippy --all-targets` run on CI, and block the pull request.

#### Clippy

The code runs inside the process of the user, with a lot of `unsafe`: the rules are strict from the first commit. These are in `Cargo.toml`:

```toml
[lints.rust]
warnings = "deny"
unsafe_op_in_unsafe_fn = "deny"
unreachable_pub = "deny"
unused_qualifications = "deny"
missing_docs = "deny"

[lints.clippy]
all = { level = "deny", priority = -1 }
pedantic = { level = "deny", priority = -1 }
nursery = { level = "deny", priority = -1 }
undocumented_unsafe_blocks = "deny"
multiple_unsafe_ops_per_block = "deny"
unwrap_used = "deny"
expect_used = "deny"
panic = "deny"
indexing_slicing = "deny"
unreachable = "deny"
todo = "deny"
unimplemented = "deny"
arithmetic_side_effects = "deny"
as_conversions = "deny"
mem_forget = "deny"
let_underscore_must_use = "deny"
print_stdout = "deny"
print_stderr = "deny"
dbg_macro = "deny"
exit = "deny"
allow_attributes = "deny"
allow_attributes_without_reason = "deny"
```

- **Clippy runs for each of the eight targets.** It only checks the code compiled for the current one, so the code specific to another platform would be missed.
- **An exception is local and explained**: `#[expect(clippy::…, reason = "…")]` on the smallest item possible. `#[allow]` is refused by the rules above. With `expect`, an exception that isn't needed anymore is an error.
- **No rule is disabled for the whole crate**, except a rule of `nursery` that is wrong, as these are still experimental. A comment in `Cargo.toml` gives the reason.
- **Arithmetic is explicit**: `wrapping_`, `checked_` or `saturating_`. An overflow of a counter of the detector would give wrong orders without any sign.
- **Tests can use** `unwrap`, `expect`, `panic!` and indexing (`clippy.toml`). The other rules apply to them too.

### Questions for the prototype

These have several answers. The prototype must measure before choosing:

1. **How does rewritten code call a hook?** The call must keep `ref` arguments valid if a collection starts, and work on all platforms.
2. **How are stacks recorded?** One way is to read the machine stack, which needs specific code for some platforms. Another is for the rewritten methods to record their own entry and exit, as ThreadSanitizer does for C++. The second one is the same on all platforms and only costs in checked code, but it needs care with exceptions and `await`. Try it first.
3. **How are accidental orders avoided (O9)?** It requires knowing which synchronization of .NET means something for its callers.
4. **What is done at a garbage collection (R3)?** Forgetting is simple. Following the moves keeps more history, so it finds more races, and may be slower. Prefer it if it is reliable.

## Tests

The tests are C# programs, with a racy and a correct version whenever possible. They run on all the platforms, with .NET 10 and 11.

### Planted bugs

These come from the evaluation of the existing tools. Each has a corrected version that must stay silent.

| Target | Bug | Expected |
|---|---|---|
| `LostUpdate` | Two tasks do `c.Value++` | Race |
| `SharedDictionary` | Two tasks add to a `Dictionary` | Race, in the caller |
| `InputGated` | The lock is skipped when the input starts with `FAST` | Race, only for that input |
| `HiddenByCounter` | `LostUpdate`, and both tasks also do `Interlocked.Increment(ref calls);` | Race |
| `LockOrder` | Two tasks take two locks in opposite orders | Possible deadlock |
| `AsyncLockOrder` | The same with `SemaphoreSlim.WaitAsync` | Silent (see D8) |
| `CheckThenAct` | `ContainsKey`, then an add, on a `ConcurrentDictionary` | Silent: not a data race |
| `AwaitAtomicity` | A balance is read and written under a lock, with an `await` between the two | Silent: not a data race |
| `UseAfterClose` | The object is closed between a check and a use, each under a lock | Silent: not a data race |

`OrderedByCounter` is a correct program close to `HiddenByCounter`: the second task waits until it sees the counter change. It must stay silent.

### Races

At least one test for each: an instance field, a static field, an array element, a generic type, a struct copied as a whole, a field of a struct in an array, a `ref` local, a span, a pointer, a block copy, two fields that overlap, a byte next to another (which must stay silent), a closure, an iterator, an async method, each collection of C3, and `StringBuilder`.

And for the synchronization: the wrong lock, an access after the lock is released, a write under a read lock, `Interlocked` against an ordinary write, `WaitAny` followed by the data of the other task, a publication race, and two work items that only share the thread pool (O9).

### Correct programs

At least one test for each line of the table of O7, with and without `--delay`. And:

- an object taken from a pool and returned to it;
- a reference published with an ordinary write (only the publication race is reported, not the content);
- `CompareExchange` whose result is ignored, followed by a read of the field;
- a counter where the last thread to decrement it reads the data of the others;
- many garbage collections, with objects that reuse the same addresses;
- thread-static fields, and `readonly` fields of a shared object;
- threads that end while others start, several thousand times;
- a program that uses `System.Text.Json`, HTTP on the local machine, dependency injection and logging.

### Deadlocks

At least one test for each rule of D1 to D7: two and three locks, each type of lock, a cycle that `Monitor.Wait` closes, each case of D2, an actual deadlock, a slow program that isn't blocked, a thread that waits for a task, and two orders separated by a garbage collection.

### Rewriter

A bug in the rewriter breaks a correct program, which is worse than a missed race.

1. **Same behaviour:** programs made of random valid IL give the same output with and without the detector. They cover exception handlers and filters, `switch`, `tail.`, `volatile.` and `unaligned.` prefixes, generics, and loops to the first instruction.
2. **Real code:** all the tests of this repository pass under the detector.
3. **Exceptions:** the line numbers of the stack traces don't change.

### Core

Lists of events are replayed in the core without .NET, and compared with a slow and simple implementation that keeps the complete history. Random lists are generated, and a failure is reduced to a minimal one. The core is also a good target for our own fuzzer.

### Integration

- The report names the right input when 1 of 1,000 inputs has the race.
- A race between two inputs names both.
- The same seed gives the same decisions.
- The detector is missing, the path is wrong, diagnostics are disabled, another profiler is set, the architecture is wrong: the command fails with exit code 2 and a clear message.
- A target that reaches its memory limit or its timeout is reported as without the detector.
- A stack overflow, a `FailFast` and a killed process keep the reports written before.

## Pass criteria

### Reference

Measured during the evaluation on macOS Arm64, .NET 11, one execution per process. The *reference tool* is an existing detector, and "with O3" is the same tool with the rule O3 added. It is not part of this repository.

| | Reference tool | Reference tool, with O3 |
|---|---|---|
| `LostUpdate`, `SharedDictionary`, `InputGated`, `LockOrder` | 10 of 10 each | 10 of 10 each |
| `HiddenByCounter` | 12 of 40 | 40 of 40 |
| The silent targets, and all the corrected versions | No report | No report |
| This repository: 4 test classes, 2 runs | 2 distinct races, both real | The same 2 |

### Required for a release

On **each** of the eight platforms, with .NET 10 and 11:

| Criterion | Value |
|---|---|
| Planted bugs expected to be found | 40 of 40 runs, one execution each |
| Other racy and deadlock tests | Found in 10 of 10 runs; a test that depends on timing says so, and uses `--delay` |
| Correct programs | No report in 100 runs, half of them with `--delay` |
| Random IL programs | The same output for 500 programs |
| Tests of this repository under the detector | All pass. Each report is a real race, or is explained and fixed |
| Input named in the report | Right in 100 of 100 runs |

On one machine per operating system, the detector finds at least the same races in the tests of this repository as the reference tool with O3.

The time and the additional memory are measured and written in the documentation, but they don't block a release.

A criterion that isn't met is a decision to make, not a number to change silently.

## Milestones

Each one ends with a decision to continue or stop.

1. **Prototype.** Two parts that can be done at the same time:
   - On one platform: rewrite field accesses and `lock`, find `LostUpdate` in 40 of 40 runs, and stay silent on its corrected version. Answer the four [questions](#questions-for-the-prototype).
   - On all eight platforms: an empty detector that loads, rewrites one method and answers the engine, from CI.

   *Stop if* a hook can't be called safely on one of the platforms.
2. **Races.** All of C, O and R, with their tests, on all the platforms. This is the largest part.
3. **Fuzzer.** `dotnet fuzz race`, the inputs in the reports, `repro`, the libraries in the package of the engine.
4. **Deadlocks.** All of D, except D8.
5. **Release.** All the pass criteria, and the user documentation, with its limitations.

The fuzzer comes before the deadlocks because races are useful without them, and real use will show what to fix.

## Decisions

| Question | Decision |
|---|---|
| Versions of .NET | 10 and 11. The repository already targets them |
| Third-party crates | None at run time. Allowed for tests and tools, each with a reason |
| Publication races (O6) | Printed, but they don't fail the command |
| Any command (`race -- <command>`) | Included: it is needed to run the tests of this repository under the detector |
| Package (T5) | The package of the engine. All the packages are published together, so a separate one would not isolate a problem of the native build |

## Sources

- [.NET memory model](https://github.com/dotnet/runtime/blob/main/docs/design/specs/Memory-model.md)
- [Profiling API](https://learn.microsoft.com/dotnet/core/unmanaged-api/profiling/) and [its configuration](https://learn.microsoft.com/dotnet/core/runtime-config/debugging-profiling)
- [Notes on writing a profiler](https://github.com/dotnet/runtime/tree/main/docs/design/coreclr/profiling), in `dotnet/runtime`
- [Runtime async](https://github.com/dotnet/runtime/blob/main/docs/design/specs/runtime-async.md)
- ECMA-335, for the format of IL and metadata
- C. Flanagan and S. Freund, [*FastTrack: Efficient and Precise Dynamic Race Detection*](https://www.cs.williams.edu/~freund/papers/10-cacm.pdf)
- K. Serebryany and T. Iskhodzhanov, *ThreadSanitizer: data race detection in practice*, and the [documentation of ThreadSanitizer](https://clang.llvm.org/docs/ThreadSanitizer.html)
- [Linkage in the Rust reference](https://doc.rust-lang.org/reference/linkage.html), for musl
- [Supported systems of .NET 11](https://github.com/dotnet/core/blob/main/release-notes/11.0/supported-os.md)
- [GitHub-hosted runners](https://docs.github.com/en/actions/reference/runners/github-hosted-runners)
