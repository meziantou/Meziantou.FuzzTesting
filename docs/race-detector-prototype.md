# Race detector: results of the prototype

The first milestone of the [specification](race-detector-spec.md): what was built, the answers to its four [questions](race-detector-spec.md#questions-for-the-prototype), and what must change in the specification.

**Recommendation: continue, once CI has passed on the eight platforms.** The milestone says to stop if a hook can't be called safely on one of them. Nothing of this kind was seen, but Windows and macOS x64 were not tested yet.

## Results

`LostUpdate`, one process per run, on macOS Arm64:

| Program | .NET 10 | .NET 11 |
|---|---|---|
| `LostUpdate` | race in 40 of 40 | race in 40 of 40 |
| Corrected with `lock` on an `object` | silent in 100 of 100 | silent in 100 of 100 |
| Corrected with `lock` on a `Lock` | silent in 100 of 100 | silent in 100 of 100 |

Each race has both stacks. The reports give the module, the token of the method and the offset of the instruction. The tests find the line in the PDB, and check that it is the one of `c.Value++`.

`tests/Meziantou.FuzzTesting.RaceDetector.Tests` runs these counts and the checks described below. What was really tested:

| Platform | Tested | Where |
|---|---|---|
| macOS Arm64 | yes | Development machine |
| Linux Arm64, glibc | yes | Official images of .NET 10 and 11, AlmaLinux 8 (glibc 2.28) |
| Linux Arm64, musl | yes | Official Alpine images of .NET 10 and 11, Alpine 3.21 |
| Linux x64, glibc | by emulation only | 10 runs of `LostUpdate`, of its two corrected versions and of four other programs, on both versions of .NET |
| Linux x64, musl | by emulation only | All the tests on .NET 10. On .NET 11, 20 runs of `LostUpdate`, of its two corrected versions and of one stack |
| Windows x64 and Arm64, macOS x64 | **no** | The code compiles and passes clippy for them. The CI jobs are written, and never ran |

On Linux, the library only needs the C library and `libgcc_s.so.1`, which the official images already have. The musl build needs `-C target-feature=-crt-static`, as expected. The glibc build needs the symbols of glibc 2.28 when it is linked on AlmaLinux 8.

The emulation is the one of Docker on macOS (Rosetta). The test host, which doesn't load the detector, stopped responding there once on .NET 11, so the programs were started by a script instead.

## 1. How does rewritten code call a hook?

**With `calli` and the managed calling convention, on the address of a native function.**

The address is a constant in the code: `ldc.i8 <address>; conv.i; calli void (…)`. The signature is the one of a static managed method with simple arguments, which uses the same registers as the C convention of the platform. For the runtime, it is a call to another managed method: the thread stays in cooperative mode, so a collection waits for the end of the hook.

The probe compares three ways. A hook reads a `ref long` argument 100,000 times while another thread forces compacting collections. "Moved" counts the calls after which the object had another address.

| Call | Calls | Moved | ns/call |
|---|---|---|---|
| Managed convention, `ref` argument | ~1,150 | 0 | 1.8 |
| Unmanaged C convention, `ref` argument | ~1,250 | 1 | 4 |
| Unmanaged C convention, address as an integer | ~1,250 | ~64% | 4.1 to 4.5 |

- The first is the fastest, and no object moves during the call.
- In the second, the runtime generates a stub that pins the object. It is a correct alternative for a platform where the first one fails.
- The third is the mistake to avoid: the address is wrong most of the time. The value that it reads is often still the right one, as the old copy stays in memory for a while, so a test that only reads the value doesn't see the problem.

A consequence: a hook must be short, must not wait for another managed thread, and must not call the runtime, as all the collections wait for it.

This relies on the managed and C conventions being the same for a few integers and pointers. It is true today on the platforms tested, but it is not documented as a guarantee. The probe is the test that fails if it changes.

## 2. How are stacks recorded?

**Checked methods record their own entry, calls and exit**, as the specification suggested. This needs no code specific to a platform.

Exceptions are the difficult part: a method that is left by an exception doesn't run its exit hook. Each frame is therefore identified by the address of a local variable added to the method. Frames that are deeper than the current one don't exist anymore, so each hook removes them. The detector also listens to the unwinding of exceptions, for the handlers of .NET that call checked code at the same depth.

A method that records its frame can't be inlined, otherwise two frames would have the same one. Methods without anything to check are left to the compiler.

To ignore the local variables, the detector needs the end of the stack of each thread. It must not use `pthread_getattr_np` for the main thread: musl then calls `mremap` on each page below the stack until one is not mapped. Under the emulation of x64 on macOS, nothing separates the stack from the rest, so it went through 35 GB of memory, damaged it, and .NET crashed in each run. The detector reads `/proc/self/maps` instead.

The stacks are exact in the eight cases tested, on both versions: nested calls, recursion, an exception caught by the program, an exception caught by .NET, an exception filter, code after an `await`, an async method called by another one, and an iterator. In .NET 11, the programs use runtime async: its methods are rewritten like the others, and their stacks are the same.

The lines of the exceptions of the program don't change, because the detector gives the map of the offsets to the runtime.

The cost, in a loop on one thread of macOS Arm64:

| | Without the detector | With it |
|---|---|---|
| Read a field | 0.2 ns | 57 ns |
| Call a method without any access | 1.7 ns | 43 ns |
| Call a method that reads a field | 1.2 ns | 107 ns |

So recording the stack costs about as much as checking the access. In this prototype, all the hooks took a single lock, so several threads were slower than that. The sixteenth part below changes this. `LostUpdate` takes 0.14 s instead of 0.02 s, mostly to compile the code of .NET, whose precompiled version can't be used.

## 3. How are accidental orders avoided?

**The atomic operations of .NET are followed, except in a short list of methods whose meaning is known.**

Following everything is correct but hides most races. In `SharedServices`, two work items only have a pool in common, and run 100 ms apart. Runs that find the race, out of 20, the same on .NET 10 and 11 unless noted:

| Both work items use | Everything followed | With the list |
|---|---|---|
| Nothing | 0 | 20 |
| `ArrayPool<byte>.Shared` | 0 | 20 |
| `Task` and its continuation | 0 | 20 |
| `ThreadPool.QueueUserWorkItem` | 0 | 20 |
| The message of an exception | 0 | 20 |
| `new Timer` | 0 | 2 (.NET 10), 8 (.NET 11), and 20 since the fourth part below |
| `LostUpdate`, for comparison | 19 (.NET 10), 18 (.NET 11) | 20 |

The list has 68 entries, all in `System.Private.CoreLib`, and 59 more for what is in other assemblies, such as `ReaderWriterLock` and the sockets, and for details that only exist on some systems or versions:

- **Locks** (`Monitor`, `Lock`) order the threads that leave and enter the lock. What they do inside is ignored: a thread that fails to take a lock learns nothing.
- **The queues of the thread pool** don't order the threads that use them. Instead, the item itself is ordered: queueing it is before running it.
- **The texts of .NET** come from tables with locks that the whole process shares. Every exception loads its default message from them, so without this entry, two threads that throw are ordered. CI found it.
- **Each work item, task and thread is its own unit**, which the code calls a *strand*. It is only ordered after who started it, and not after what ran before on the same thread. This also solves O10.

Everything else works without being listed, which is what O8 asks: `await`, `Task.WhenAll`, `SemaphoreSlim`, `Parallel`, continuations, `Volatile` and `Interlocked`. A correct program that uses them all, 50 times per run, was silent in every run.

If a method of the list doesn't exist in the running version of .NET, the detector reports an error: a new version can't make it silently wrong.

**Timers.** All the timers share a few queues, each with its own lock, so two threads that used timers were ordered. This was a gap of the prototype, which the fourth part below solves.

## 4. What is done at a garbage collection?

**The history follows the objects.** The runtime gives the ranges of memory that moved or survived. What is in a collected range and isn't in these lists is dead, and is forgotten.

| | Following | Forgetting |
|---|---|---|
| Race between two accesses separated by a collection | 20 of 20 | 0 of 20 |
| Correct program where objects reuse the addresses of others | silent, 30 of 30 | silent, 10 of 10 |
| Compacting collection, with 1,000,000 objects in the history | 56 to 60 ms | 15 to 17 ms |
| The same without the detector | 5 to 7 ms | |

It is reliable: with a modified detector that doesn't follow the moves, the second program gives false races in 10 of 10 runs, so the test would see a mistake. It costs about 40 ms per million objects in the history, which is acceptable as speed is not a goal.

Two consequences:

- Orders must always follow the objects, even if the history doesn't: losing one would give a false race.
- Listening to collections disables the concurrent ones. Nothing moves while a hook runs.

## Proposed changes to the specification

1. **`redundant_pub_crate` must be allowed.** This rule of `nursery` asks for `pub` where `unreachable_pub`, which is also in the list, asks for `pub(crate)`. No code satisfies both. `Cargo.toml` allows it, with the reason, which the specification accepts for `nursery`; the block of settings should have the same line.
2. **Question 2 is answered:** entries and exits, with frames identified by their address.
3. **O9 is answered:** a list of known methods, checked at startup. Each service has a test.
4. **T3 and T4:** there is no official image of .NET 10 on Alpine 3.21. CI tests the official images, and Alpine 3.21 with the files of .NET copied in it.
5. **The pinned toolchain installs itself.** With `rust-toolchain.toml`, `cargo` in `src/race-detector` downloads Rust 1.100.1 through rustup if it is missing. The documentation for contributors should say so.
6. **D2** should also exclude two requests that are ordered by something else than a lock, such as the end of a thread. Otherwise, correct programs that work in phases are reported.
7. **C6 and the pass criteria contradict each other.** C6 always excludes `Meziantou.FuzzTesting.*`, but the detector must find the races of this repository, whose code has this name. Only the agent and the runtime assemblies, which run in the process of the target, must always be excluded. The other ones are excluded by default, and checked with `--include "Meziantou.FuzzTesting.*"`.

## Added since the prototype

The first part of the second milestone removes the false races of what .NET orders by itself for a type.

- **Static constructors:** the end of a static constructor is before the uses of its type. Before an access to a static field, the added code computes the address of the field: this makes .NET run the constructor, or wait for the thread that runs it, so the order is always recorded after it. An explicit static constructor also runs before the static methods and the constructors of its type, so these start with the same order.
- **Synchronized methods:** they take the lock of their object, which is the same one as `lock (this)`. The static ones take a lock of their type. When an exception leaves the method, .NET releases the lock after the `finally` blocks, whose accesses are still protected.

Two limits remain. All the instances of a generic type share the order of their static constructors, which can hide a race. A static synchronized method and `lock (typeof(T))` use the same lock, but the detector sees two, which can give a false race.

The second part checks more accesses than those to fields.

- **Elements of arrays, `ref` variables, spans and whole structures.** The added code computes the address of the element with the `readonly.` prefix, as an array can contain a more precise type than the one of the instruction. The exceptions are the same as before. Accesses through a pointer are not checked: native memory can be freed and allocated again without any order, which would give false races.
- **`ArrayPool<T>.Shared`:** the next user of an array can see what the previous one wrote in it, but the two are not ordered for the rest of the memory. Otherwise, the pool would hide races (O9).
- **Thread-static fields and `ThreadLocal<T>`:** two work items of the same thread are not ordered, except from the moment when the second one uses the data that the thread keeps.

The size of an object is needed to know which accesses are in the array. The runtime refuses to give it to a hook, so the detector reads it in the header of the object, as the garbage collector does. Each collection compares some of these sizes with those of the runtime, and a difference is an error in the log.

`Get` and `Set` on an array with several dimensions are not checked.

A field of a structure is only an access to the memory when the structure is in an object, not when it is a copy on the stack. The detector finds it by following the instructions backward, in all the branches that give the value, as `a ??= b` and `a ? b : c` have two.

A method of a structure of .NET reads its fields in code that is not checked. So the call itself is a read of the structure, for the types whose methods never change it: `Nullable<T>`, the dates, the numbers, the tuples... It is recorded after the arguments are computed, as one of them can take a lock. The other structures are not read by their methods, as some of them change or order the threads, such as an enumerator or a `SpinLock`. `ImmutableArray<T>` is one of these too: it only contains a reference, and is often a cache that any thread can fill. So a race on the array itself is only seen when it is copied.

The third part follows the rules on the publication of objects.

- **Content (O5):** when a read of a reference is not ordered with its write, the detector looks for what the writer had finished at that time. The accesses to the object from before that point are not reported anymore. This only applies to the object: the two threads are still not ordered for the rest of the memory, and a change of the object after its publication is a race.
- **Chains:** an object that is found in a published one was visible at the same time as the first one, so it gets the same rights. The chain also goes through the `readonly` fields, whose reads are followed but not checked.
- **References (O6):** the reference itself is written in the log as a `publication`, and not as a `race`. A structure that only contains a reference, such as `ImmutableArray<T>`, is one too. A structure with something else is a race, as a thread can see a part of each of two writes.
- **Type parameters:** whether a `T` is a reference is only known when the program runs, so the added code converts the value to an object to see it. When this gives null, the type of an empty array of `T` tells it.
- **Structures:** when one is read as a whole, each of its references is followed. The added code converts it to an object too, and the detector reads where the references are in the description of its type, as the garbage collector does. The structures of the program that contain no reference are found before, without running anything. A structure of another assembly that is read through a `ref` is not followed when nothing proves that it isn't a span, which can't be converted to an object.
- **Immutable collections:** the code of `System.Collections.Immutable` is not checked, but the references that it reads are followed. So the items of a shared `ImmutableArray<T>`, `ImmutableList<T>` or `ImmutableDictionary<TKey, TValue>` are visible.
- **Cost:** these conversions make an allocation at each read of a structure of 8 bytes or more that can contain a reference, at each write when it has exactly 8 bytes, and at each read of a null `T`.

When another strand learned something after it stored the reference, the detector can also excuse it. This can hide a race, but keeping each past clock would need too much memory.

The detector only follows the references that the checked code reads. So the content of an object can still give a **false race** when its reference goes through the code of .NET, such as the variables captured by a delegate, or the items of a `List<T>`, when the delegate or the list is shared without any order.

The fourth part handles the timers and the handles of the system, such as the events.

- **Timers:** the callback is only ordered after who set the timer. Its end is before the end of `DisposeAsync`, but not before the one of `Dispose()`, which doesn't wait. Two callbacks are not ordered, even when they belong to the same timer. `Task.Delay`, `PeriodicTimer` and `CancelAfter` use timers, so they follow these rules.
- **Handles:** signaling an event, a mutex or a semaphore is before the end of the wait that it allows. `WaitAny` only orders with the handle that it returns. Before, .NET gave this order by accident on Unix, where all the waits share a lock that ordered everyone else too.
- **Reference counts:** each use of a `SafeHandle` counts its users with atomic operations. This doesn't order them anymore, except with the end of the handle.
- **Variables on the stack:** the work items of a thread put their local variables at the same addresses. An atomic operation on one of them doesn't order the next work items anymore.

.NET signals a few handles without giving their object: the one of `Timer.Dispose(WaitHandle)` and the one of `RegisteredWaitHandle.Unregister`. They are all seen as one handle, which can hide a race. The same happens with the callbacks of `RegisterWaitForSingleObject`, which are ordered after all the signals.

These cases can still give a **false race**: two objects for the same named handle, or two objects that share a `SafeWaitHandle`.

The fifth part completes the rules on the atomic operations.

- **Ignored results (O3):** `Interlocked.Increment(ref calls);` only releases. So two threads that share a statistics counter are not ordered by it. This is for the numbers, and not for `CompareExchange`. It also applies to the code of .NET.
- **Ordinary writes (O4):** a write that conflicts with an atomic update of the same number is a race, in both directions, as one of the two can be lost. The report calls it an `atomic update`. An ordinary read doesn't conflict with it.
- **Updates that follow each other:** a thread can write a number, then update it atomically. The updates of the other threads come after this write, even when they don't order the threads, so there is no race.

The sixth part tests the other types of .NET that order threads (O7): 35 correct programs and 13 programs with a race. Most types worked without being listed: `SemaphoreSlim`, `Barrier`, `CountdownEvent`, `SpinLock`, channels, concurrent collections, `Lazy<T>`, `LazyInitializer`, cancellation, `TaskCompletionSource`, `Parallel.ForEachAsync`, asynchronous streams and `System.IO.Pipelines`. These needed rules:

- **Reader-writer locks:** `ReaderWriterLockSlim` and `ReaderWriterLock` protect their own fields with atomic operations, which ordered the readers with each other and hid a write made under a read lock. Now everyone comes after the writers, but only the writers come after the readers. Upgradeable readers also come after each other, as only one thread at a time can be one.
- **`ReaderWriterLock.RestoreLock`:** it is followed as if it always took the lock for writing. So it can hide a race after a read lock is restored, but never report a false one.
- **Asynchronous streams on .NET 10:** `ManualResetValueTaskSourceCore.OnCompleted` reads a field without an atomic operation when the result is already there. This gave a false race in half of the runs. The ordinary reads of this method are now followed like volatile reads.
- **Waiting for a task in the thread pool:** the thread looks for the task in its queue, moves its other tasks to the shared queue, and counts what it ran. All the threads of the pool use these, so `Parallel.For` hid a race in about one run of ten. These three methods are now ignored, and the race was found in 400 of 400 runs.

The seventh part checks the ordinary collections of .NET (C3) and `StringBuilder`.

- **The whole collection:** each public method tells that it reads or changes its collection, when it starts. So changing two different elements of a `List<T>` from two threads is a race, as the documentation of .NET doesn't allow it. The fields of the collections are not checked.
- **Every way to use them:** the methods themselves are changed, and not the calls. So `foreach`, LINQ, the interfaces, the keys of a dictionary, `CollectionsMarshal` and the classes that inherit from a collection are covered.
- **The report** starts at the code that called .NET, and names the method that it called, such as `System.Collections.Generic.List`1.Add`.
- **Only the collections of the program:** a collection is checked once the checked code creates it or calls it. .NET also shares collections between its own work items, in ways that are correct but not followed. Without this rule, a correct program that uses HTTP, JSON and exceptions had 3 or 4 false races. With it, there were none.
- **Cost:** no difference could be measured for the tests of xunit. A program that only creates collections used about 10% more processor time.

These uses are not found:

- **A collection inside another type of .NET**, such as the list of a `JsonArray`.
- **`Hashtable`**, which allows one thread to change it while others read.
- **A part of a `SortedSet<T>`** given by `GetViewBetween` is not linked to its set.

The eighth part orders who receives data after who sent it, through the sockets, the pipes and the files (O11).

- **Connections:** the two ends of a connection are different objects, but both know its two addresses. The detector asks them to the system at the first use of a socket, and keeps them: macOS forgets them once both directions are closed, when the last data may not be received yet.
- **One order for each direction** of each connection, so the requests of a server that come from different connections stay unordered. The end of the data counts as data.
- **No identity:** the datagrams, the pipes, and the Unix sockets on Windows share one order. All the connections to the same Unix socket share one too. This can hide a race, but can't give a false one.
- **Files** are recognized by their path. Reading a file comes after the previous writes to it. Two threads that only write to the same file, such as a log, are not ordered.
- **Bounded memory:** the connections and the files are spread over 8,192 numbers. Two of them can share a number, which can hide a race.
- **The socket engine of .NET** follows all the sockets with one thread, and .NET 10 handles several connections in the same work item. Both ordered the requests of a server. Each connection is now handled in its own strand.

With ASP.NET Core, a correct program where the client and the server change the same objects in turn had 4 false races before, and has none now. A race between two requests was found in 27 of 30 runs. In the traced runs where it was missed, the second request used a cache or a lock of .NET after the first one.

These uses can still give a false race:

- **Accepting a connection** is not ordered after the connection: only the data is.
- **Libraries that don't use the sockets of .NET**, such as HTTP/3 and `HttpListener` on Windows.
- **A file used with different paths**, such as a link or a file that was renamed after the write, and memory-mapped files.

The ninth part limits the memory of the detector (R2), and says when races may be missed (R6).

- **The limit** is 1 GB. `MEZIANTOU_RACE_MEMORY` changes it, in megabytes. The detector counts the bytes that it allocates itself, so the memory of the program is not included. The last line of the log has the highest value.
- **The oldest accesses are forgotten first.** While its memory grows, the detector marks points of the execution. At the limit, it forgets what was done before the oldest mark, which is about one eighth of the memory.
- **The orders follow the accesses.** Forgetting an order that is still needed would give a false race. But an order about something that was finished before the mark isn't needed anymore, as the accesses of that time are forgotten too. So both are forgotten up to the same point.
- **One warning:** the first time that something is forgotten, the detector writes that races may be missed. Without this warning, nothing was forgotten.
- **Stacks are never forgotten.** They can use a quarter of the limit. After that, the new ones only have the two innermost calls, which doesn't hide any race. Another warning says it.

The detector can use more than its limit in two cases: for a moment during a garbage collection, and when what can't be forgotten, such as the methods of the program, already needs more.

The memory is also used better, so the limit is reached later:

- **Accesses:** one of them used about 300 bytes, mostly for lists with empty places. It now uses about 30, and the accesses to the same 256 bytes are stored together.
- **Orders:** each lock had its own copy of the time of all the strands. They now share the parts that are the same.

| Program | Memory of the process before | Now |
|---|---|---|
| Two threads that fill arrays of 500,000 numbers | 720 MB | 160 MB |
| Two threads that create 200,000 objects at a time | 778 MB | 181 MB |
| 50,000 small tasks | 1,329 MB | 177 MB |

With the default limit, the history of about 36 million numbers of 8 bytes fits in the memory. When the limit is reached, the program waits while the detector forgets: up to 0.3 seconds with 1 GB, and 0.07 seconds with 256 MB. A garbage collection doesn't touch the history of the memory that didn't move, so a million remembered objects that move add about 40 ms.

These programs were measured once, on macOS Arm64.

The tenth part chooses which code is checked (C2), with the same rules as the instrumentation of the fuzzer.

- **By default, only the code of the user:** the projects and the assemblies referenced by their path. The detector reads the `.deps.json` files of the folder of each assembly. Without such a file, everything is checked except .NET and the test frameworks.
- **`MEZIANTOU_RACE_INCLUDE` and `MEZIANTOU_RACE_EXCLUDE`** are lists of patterns separated by semicolons. The assemblies of .NET and the test frameworks are only checked when a pattern names them, such as `System.Text.Json`. The exclusions win.
- **The synchronization is followed everywhere.** A package that isn't checked can contain the lock that protects the data of the user. So its static fields and its static constructors are followed, and not only those of the user.
- **The log** has a `checked` line for each assembly whose accesses are checked.

There is one difference with the instrumentation: when a folder has several `.deps.json` files, they are all read. An assembly is the code of the user when one of them says so.

A program that uses Newtonsoft.Json and Polly from 8 threads has no false race. When the packages are checked too, the detector finds that Newtonsoft.Json fills a cache without synchronization.

- **Checking .NET** works, but it reports the fields that .NET shares without synchronization on purpose, in its sockets and its channels for example. It can also hide a race between two work items that run on the same thread, when .NET keeps data for this thread.
- **Packages:** an object stored by a package in an ordinary field, and found by another thread without any order, can give a false race when the package isn't checked.
- **Skipped methods:** a method that uses a field of a value whose type is unknown is not checked. There was one in Newtonsoft.Json.

The eleventh part adds random delays (R7). The detector only sees that two accesses are not ordered when nothing orders them by accident, such as an unrelated lock taken in between. The delays change who takes this lock first.

- **`MEZIANTOU_RACE_DELAY=1`** makes the threads of the checked code wait before and after their synchronization: locks, atomic operations, volatile fields, concurrent collections, and the end of an `await`. They don't wait around the start of a thread or of a task, because that gives time to the ones that already started and hides races.
- **The length** is between 1 microsecond and 10 milliseconds. A thread waits once in two calls at first, then less and less at the same place, but at least once in 1,024 calls. Small work items given at the same place count together.
- **`MEZIANTOU_RACE_SEED`** gives the same delays again. Without it, each run has its own seed, which is in the `ready` line and in each report. A delay depends on the seed, on the place, on the number of calls, and on who gave the work item, but not on the schedule. So the same calls give the same delays, but not always the same schedule.
- **A garbage collection doesn't wait** for a thread that is waiting: this hook is called with the convention of C, which tells .NET that the thread left managed code. Otherwise, the longest collections of a test took 9 ms instead of less than 1 ms.

How many runs find a race that is often hidden, out of 12 (6 with .NET 10 and 6 with .NET 11). Each run tries 30 times:

| Race | Without delays | With delays |
|---|---|---|
| Before a lock in one thread, after it in the other | 4 | 11 |
| The same with two locks | 3 | 12 |
| In a `Dictionary`, and after a semaphore | 12 | 12 |

The price is time:

| Program, .NET 11 | Without delays | With delays |
|---|---|---|
| 50,000 tasks that take a lock | 811 ms | 1,381 ms |
| `Parallel.For` with a million atomic operations | 849 ms | 983 ms |
| 4 async loops of 2,000 `Task.Yield` | 80 ms | 532 ms |

- **A loop that waits** for something, such as `while (!done) Thread.Sleep(1)`, makes a number of calls that depends on the schedule. Its delays are not always the same.

The twelfth part prepares the reports for `dotnet fuzz race`:

- **The input of each access** is in the reports. The agent calls `StartInput` with a number before each input. An access belongs to the last input whose start is ordered before it, so the work that an input left running keeps its input, even when it runs during the next one. Without any order, it is the input that is running.
- **Each race is written once**, at once, so a process that crashes keeps its reports. The same race with other inputs adds a short line, and the number of times is written at each power of two and at the end.
- **One file per process**: when `MEZIANTOU_RACE_LOG` is a folder, a command that starts several processes gives one log for each.
- **The .NET SDK isn't checked** by default, like .NET itself: with `dotnet test`, it runs in the same processes as the code of the user or next to them.

The thirteenth part finds the deadlocks (D1 to D7):

- **A possible deadlock** comes from a graph: each time a thread requests a lock, the detector remembers the locks that it already holds, with the two stacks. A cycle is reported when its threads are different, when no other lock keeps them apart, and when nothing orders them.
- **A second order** is kept for this, without the locks. Two threads that used a lock one after the other could have done it in the other order, so this must not count. But the order given by the start or the end of a thread, a task, an event or `Monitor.Pulse` does: a program that takes its locks in one order, waits for the end of its threads, and then takes them in the other order is correct.
- **An actual deadlock** is found when its last thread starts to wait: at this time, each thread waits for something that another one has. When a task or a thread is a part of it, the report waits for 2 seconds without any change, as the end of a task is seen a little late.
- **A semaphore** counts as a lock once the thread that took it releases it. When another thread releases it, it is a signal from then on.
- **A synchronized method** takes and releases its lock in the runtime. .NET 10 does it with two methods of `Monitor`, and the detector follows both: with only the first one, the thread seemed to keep the lock for ever.
- **The name of a lock** is the field where the code just read it. The locks in local variables have no name.
- **Limits**, for each pair of locks: the last 8 different requests. A program with more than 131,072 pairs of locks at the same time gives a warning.
- **At the memory limit**, all the requests are forgotten, with the locks that no thread uses at this time. Deadlocks may then be missed, like races.

The price of the second order, on macOS Arm64 with .NET 11 (median of 5 runs):

| Program | Time without deadlocks | Time with them | Memory of the detector without | With |
|---|---|---|---|---|
| 20,000 locks, each used once | 532 ms | 688 ms | 88 MB | 101 MB |
| 5,000 tasks | 2,886 ms | 3,496 ms | 93 MB | 177 MB |
| Many objects, without locks | 1,306 ms | 1,211 ms | 61 MB | 74 MB |
| Two tasks that share a lock | 175 ms | 174 ms | 8 MB | 8 MB |

The fourteenth part checks the pass criteria:

- **Random programs:** `RandomPrograms.cs` writes programs made of random valid IL. Each batch of 500 must give the same output with and without the detector. 30,000 of them did. The optimizations of .NET 10 can move the check of a null reference after a call, so a few programs have two right results without the detector.
- **The number of runs** of the specification needs `MEZIANTOU_RACE_RELEASE_TESTS=1`. The workflow `race-detector.yml` sets it when it is started by hand, on the eight platforms.
- **The tests of this repository:** in the code of January 2027, before the accesses of the watchdog to the process of the agent had a lock, the detector finds 2 distinct races in `AgentProcessTests` and `FuzzerTests`, in 2 runs of 2. Both are real.

The fifteenth part removes the false races found on Meziantou.Framework:

- **Task schedulers:** a scheduler that is not the thread pool can rely on running its tasks one after the other, like the exclusive one of `ConcurrentExclusiveSchedulerPair`, or the one of a user interface. So a task that runs in `TaskScheduler.TryExecuteTask` is ordered after what its caller did, and before what its caller does next. The tasks that a scheduler runs in two different work items are still not ordered. But when a scheduler allows several tasks at the same time, and runs two of them one after the other in the same work item, a race between the two is missed.
- **The private collections of `System.Collections.Immutable`:** it keeps a `Stack<T>` for each thread, and the work items of this thread use it without any order. The detector took it for a collection of the program when the program gave an immutable collection to `List<T>.AddRange`. The collections that this library creates are now ignored: it never gives them to the program.

The sixteenth part lets the threads record their accesses at the same time:

- **Without the lock of the detector:** the usual accesses, and the start and the end of the methods. A thread only locks what its strand knows, which is rarely used by others, and one of the 64 parts of the history.
- **With it:** the synchronization, the collections, the first use of a stack by a thread, the accesses that are not ordered with a past one, and the references to objects that were published without synchronization.
- **Forgetting at the memory limit** happens while the other threads record. An access is recorded while the clock of its strand is locked, and the accesses are forgotten before the orders. So an order is never forgotten while an access still needs it. A unit test with five threads fails when this is done in the other order.
- **The memory limit** is checked at least once every 256 accesses of a thread.
- **What is found without the lock can be out of date** once the thread has it: the orders that made an access correct can be forgotten in between. The detector then ignores what it found. Without this, the tests of the memory limit gave a false race in 15 of 16 runs.

Millions of accesses per second for all the threads, each in its own part of one array, measured once on macOS Arm64 (5 fast cores and 10 slower ones) with .NET 11:

| Threads | Before | Now |
|---|---|---|
| 1 | 8.3 | 11.3 |
| 2 | 4.5 | 18.7 |
| 4 | 2.4 | 25.6 |
| 8 | 2.4 | 27.2 |
| 15 | 2.6 | 24.1 |

## What the prototype doesn't do

These are rules of the specification, for the next milestones. The causes of **false races** that are known are described above. These only miss races:

- An ordinary access that conflicts with `Volatile` or with a `volatile` field is not found.
- A deadlock with a thread that waits at the start of a synchronized method is only reported as possible, and only when the threads don't block each other: .NET takes the lock before the first hook of the method.
- A thread that waits for several tasks (`Task.WaitAll`), or for the task of an `async` lambda given to `Task.Run`, is not a part of an actual deadlock.
- The locks taken with `SemaphoreSlim.WaitAsync` are not followed (D8).
