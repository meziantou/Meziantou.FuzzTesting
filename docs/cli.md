# Command-line reference

The `dotnet fuzz` tool is in the `Meziantou.FuzzTesting.Tool` package.

```shell
dotnet tool install Meziantou.FuzzTesting.Tool
dotnet fuzz --help
dotnet fuzz run --help
```

## Choosing the targets

Every command except `selftest` works on the targets of a project or an assembly:

| Option | Description |
| --- | --- |
| `--project`, `-p` | The project containing the fuzz targets. Default: the project in the current directory. |
| `--assembly`, `-a` | A built assembly containing the fuzz targets, instead of a project. |
| `--configuration`, `-c` | The build configuration. Default: `Release`. |
| `--framework`, `-f` | The target framework to build. Default: the first one of the project. |
| `--no-build` | Don't build the project. |
| `--target`, `-t` | The fuzz target: method name, `Type.Method` or full name. Optional when there is only one target. |

The project is built with `dotnet build`. The target is looked up first, like `list` does, so a wrong name (or a missing `--target` when the project has several targets) is reported before anything is instrumented.

`run`, `cmin` and `coverage` instrument the assemblies of the output folder. The instrumented assemblies are cached in `<project>/.fuzz/.instrumented/`, one folder per build output and instrumentation options (`--include`, `--exclude`, `--no-cmplog`, concolic, coverage): all the targets of the project share it, and a new build gives a new folder. Several commands can start at the same time: the first one instruments, the others wait for it and use the result. A folder in use is kept when the project is rebuilt, and deleted by the next instrumentation once no command uses it. With `--assembly`, `run` caches them in `<output>/.instrumented/` when `--output` is given, and `cmin` and `coverage` use a temporary folder.

They print one line about the instrumentation:

```
INFO: Instrumented 32 assemblies (32 from cache, 91751 blocks, 15408 comparisons) in 12ms; 41 package assemblies not instrumented (use --include to add them, -v to list them)
```

The list of the instrumented assemblies follows when it changed since the previous build, or with `--verbose` (`-v`), which also lists the package assemblies not instrumented and the folder of the instrumented assemblies.

## Limits

`run`, `repro`, `race`, `minimize`, `cmin` and `coverage` accept the limits of the agent process. They override the values of the `[FuzzTarget]` attribute.

| Option | Description |
| --- | --- |
| `--timeout` | Maximum duration of one execution (`500ms`, `10s`, `1m`). Default: 10s. |
| `--memory-limit` | Memory limit of the agent process (`2GB`, `512MB`). Default: 2GB. |
| `--malloc-limit` | Maximum memory allocated by one execution. Default: the memory limit. |
| `--stack-size` | Stack size of the thread running the target (`256KB`, `1MB`). Default: 1MB. |

## `list`

Lists the targets, with their parameters and their [custom mutator](writing-fuzz-targets.md#custom-mutators), if any. Invalid targets (e.g. a `FuzzInput` that is not the last parameter) are listed with the reason, and the exit code is 2.

It also checks the folders of the project (see [Project layout](#project-layout)) and prints a warning for:

- each subfolder of `Corpus/` and `Regressions/` that matches no target: its inputs are ignored. It is usually a naming mistake, e.g. `Corpus/MyLib.Fuzzing.ParserFuzzTargets.ParseHeader` instead of `Corpus/ParserFuzzTargets.ParseHeader`; the warning suggests the folder of the target when it can guess it;
- the targets that share their folders: types with the same name in different namespaces (`A.Parsers.Parse` and `B.Parsers.Parse` both use `Parsers.Parse`), or overloads of a method. Rename a type or a method so each target has its own seeds, regressions and corpus.

```shell
dotnet fuzz list -p tests/MyLib.Fuzzing
```

## `run`

Fuzzes a target until it crashes, or until `--max-time` or `--runs`.

A run resumes from the inputs of its corpus directory, and from `fuzzer-state.json` in its output directory: the current maximum length (`lim`), the operands of the recent comparisons and the dictionary words that found new coverage, saved when the run stops (also on Ctrl+C or a crash; with `-j`, the merged state of the workers). The run prints `INFO: State: <path> (lim: …, … word(s))`, or why the file is ignored: missing, or saved by another target. Without it, a run starts again from the length of the largest corpus input, which can be much shorter than the limit reached before: the large seeds are often replaced by smaller inputs with the same coverage. To fuzz a little at a time (e.g. every night on CI), keep both between the runs. See [Continuous fuzzing with GitHub Actions](continuous-fuzzing.md).

```shell
dotnet fuzz run -t ParseHeader --max-time 10m
dotnet fuzz run -t ParseHeader --seeds samples/headers --dict http.dict -j 4 --keep-going
```

| Option | Description |
| --- | --- |
| `--output`, `-o` | Directory of the corpus, crashes and statistics. Default: `<project>/.fuzz/<Type.Method>` (the current directory without `--project`). |
| `--corpus` | Corpus directory. Default: `<output>/corpus`. Its inputs are loaded at startup, and the new interesting inputs are added to it. |
| `--crashes` | Directory where the crashes are saved. Default: `<output>/crashes`. |
| `--seeds` | Directories of initial inputs, in addition to `Corpus/<Type.Method>` and `Regressions/<Type.Method>` of the project (see [Project layout](#project-layout)). They are not modified. |
| `--dict` | Dictionary files (AFL/libFuzzer format). |
| `--max-len` | Maximum input length. Default: the target's `MaxLength`, or 4096. |
| `--max-time` | Stop after this duration (`30s`, `10m`, `2h`). |
| `--runs` | Stop after this number of executions. |
| `--seed` | Seed of the random generator. With `--deterministic`, the same seed and `--runs` run the same inputs. |
| `--deterministic` | Make the run depend only on `--seed` and the target, not on the speed or the load of the machine: the stages (input-to-state on mutants, joins, concolic execution) are budgeted in executions instead of time, the batches have a fixed size, the corpus doesn't prefer the faster inputs, the fuzzer waits for the results of the solvers, which stop after an amount of work instead of a time, and concolic execution starts only when the coverage stalls in executions. Slower: the solvers don't run while the fuzzer mutates. Use it for tests and to reproduce a run; a target that isn't deterministic (that compares string hash codes, which .NET randomizes in each process, or the time) still makes runs differ, as does an execution that reaches `--timeout`. Not supported with `-j`. |
| `--include`, `--exclude` | Assemblies to instrument in addition to the user code, or not to instrument (globs on the assembly name; repeat the option for several values: `--include YamlDotNet --include Markdig`). Default: the projects of the target (see [What is instrumented](writing-fuzz-targets.md#what-is-instrumented)). An assembly of the shared framework is instrumented when a pattern names it (`--include System.Text.Json`). |
| `--keep-going` | Keep fuzzing after a crash. Each unique crash is saved once. |
| `--ignore-known-crashes` | Exit with 0 when the only crashes are known crashes: seeds of `Regressions/` that still crash (see [Crashes](#crashes)). A new crash still exits with 1. For a scheduled run that should fail only on new crashes. |
| `--no-cmplog` | Don't instrument comparisons, and don't use their operands. |
| `--literals` | Also use the string literals and UTF-8 literals of the instrumented assemblies as a dictionary (`LitDict`). It helps when the keywords are looked up where the comparison hooks don't see them (a custom hash table, an assembly that is not instrumented); on the [benchmark](../bench/README.md) it doesn't improve the coverage of the parsers and slows down some targets that the comparison hooks solve, so it is off by default. |
| `--value-profile` | Also keep the inputs that get closer to satisfying a comparison (more equal bits, a longer common prefix) or that match a new value at a comparison (like libFuzzer's `-use_value_profile`, see [Feedback](how-it-works.md#feedback)). Larger corpus, slower executions. |
| `--no-states` | Don't use the transitions of the state variables (fields and locals of an enum type), nor the values of the counters (`int` locals incremented by one), as coverage. |
| `--no-solver` | Don't solve the comparisons that mutations can't flip. |
| `--solver` | `Auto` (default: built-in, then Z3 when it can be loaded, see [Requirements](../README.md#requirements)), `BuiltIn` or `Z3`. |
| `--no-auto-concolic` | Don't start concolic execution when the coverage stalls (no new edge for as many executions, or as long, as it took to find the last one: 20,000 to 200,000 executions, 10 seconds to 2 minutes), or at a quarter of `--max-time`. See [Concolic execution](how-it-works.md#concolic-execution). |
| `--concolic` | Also explore the corpus inputs with concolic execution from the start (it also starts by itself when the coverage stalls): the target is instrumented a second time to track how integer values derive from the input, and the solver negates the branches of each path. Slower; finds conditions that depend on several fields (`a + b == c && a - b == d`). Requires the solver. |
| `--jobs`, `-j` | Number of workers fuzzing in parallel. They share the corpus directory. Default: 1. `0` starts one worker per core. |
| `--batch-size` | Maximum number of inputs the agent runs in one round trip (default: 64, at most 4096; `1` disables batches). Batches are smaller for slow targets, so a batch runs for about 1 ms. |
| `--verbose`, `-v` | Show more details, such as the list of the instrumented assemblies. |
| `--in-process` | Run the target in the fuzzer process, without an agent (see [In-process execution](how-it-works.md#in-process-execution)). Faster for fast targets, but a crash that ends the process (stack overflow, `FailFast`, access violation) ends the fuzzer: its input is saved as a crash at the next run with the same output directory. A timeout saves the input and exits. The memory limit is not enforced. The target must run on the runtime of the fuzzer, without another shared framework (ASP.NET Core), and runs with the runtime options of the fuzzer, not those of its `runtimeconfig.json` (a warning tells when it disables dynamic code, see [Libraries for native AOT](writing-fuzz-targets.md#libraries-for-native-aot)). Not supported with `-j`. |

`Ctrl+C` stops fuzzing and writes the statistics.

### Output

```
.fuzz/.instrumented/           The instrumented assemblies, shared by the targets of the project (see Choosing the targets)
.fuzz/<Type.Method>/
  corpus/                      Interesting inputs (named by their SHA-1)
  crashes/
    exception-1ad427114a7b521f      The input
    exception-1ad427114a7b521f.txt  The crash: kind, message, stack trace
    race-39f9bc4cbbae6c0a           The input of a race (see race), with its report
  fuzzer-stats.json            Executions, coverage, corpus, crashes... (fuzzer-stats-<n>.json for the workers of -j)
  fuzzer-state.json            What the run learned besides the corpus, for the next run: maximum length and dictionaries
  .work/                       Shared memory and logs of the agent (.work-<n> for the workers of -j), in-process.shm with --in-process
  .work-concolic/              Shared memory and logs of the concolic agent (with --concolic)
```

### Crashes

Crash kinds:

| Kind | Description |
| --- | --- |
| `exception` | The target threw an exception (not one of `IgnoredExceptions`). |
| `unhandled-exception` | An exception on another thread terminated the process. |
| `timeout` | One execution took longer than `--timeout`. |
| `stackoverflow` | Stack overflow. The repeated frames are folded before deduplication. |
| `oom` | Out of memory, or the process went over `--memory-limit`. |
| `large-alloc` | One execution allocated more than `--malloc-limit`. |
| `failfast` | `Environment.FailFast` was called. |
| `access-violation` | Access violation or segmentation fault. |
| `exit` | The process exited during the execution (e.g. `Environment.Exit`). |

Crashes are deduplicated by kind and by the top frames of the stack trace: the hash in the file name identifies the crash. A crash already saved by a previous run is reported again (and stops the run, without `--keep-going`), but its files are kept.

When the crashing input is a seed, the output names it (`INFO: The crashing input is the seed ...`). A seed of `Regressions/<Type.Method>/` that crashes is a known crash: a crash promoted before its fix, or whose fix is on another branch. It doesn't stop the run, even without `--keep-going`, otherwise every run would end at startup until the bug is fixed: fuzzing continues, and the crash is reported at the end (`INFO: Stopped: MaxTime, 1 unique crash(es) (1 known, from Regressions/)`, `Crash: Regressions/<Type.Method>/<file> (known, from Regressions/)`) and in the exit code (1), like any crash, unless `--ignore-known-crashes` is set. The input of a known crash is not copied to the crash directory: the file of `Regressions/` is the input. The seeds of `Regressions/` run before the other seeds, so any input with the same crash hash (e.g. in the working corpus) is a duplicate of the known crash. A crash of another seed (`Corpus/`, `--seeds`, the corpus) stops the run, without `--keep-going`.

### Messages

Lines starting with `INFO:` describe the run, and lines starting with `WARNING:` are problems to look at (e.g. `Cannot apply the memory limit to the agent`: the memory of the agent is then checked periodically). A platform without hard memory limits (Linux without cgroup v2) is not a problem: the `INFO: Max length: ...` line says so (`memory limit: 2048MB (no hard limit: cgroup v2 is not available, GC heap hard limit, working set polling every 2ms)`). On macOS, the agent limits the growth of its own address space (`address space limit of the agent (RLIMIT_AS)`). Each warning is printed once, by every command. Before the seeds are loaded, `run` prints where it looks for them, and how many inputs each directory has:

```
INFO: Seeds: .fuzz/ParserFuzzTargets.ParseHeader/corpus (working corpus, 120 input(s))
INFO: Seeds: Corpus/ParserFuzzTargets.ParseHeader (12 input(s))
INFO: Seeds: Regressions/ParserFuzzTargets.ParseHeader (not found)
INFO: Loading 132 seed input(s)
```

It also prints the warnings of [`list`](#list) about the folders of the project that concern the target.

### Status lines

```
#912	NEW cov: 31 ft: 44 corp: 9/87b new: 2 lim: 14 exec/s: 8803 rss: 31Mb L: 9/4096 MS: ChangeByte-I2S
```

| Field | Description |
| --- | --- |
| `#912` | Number of executions. |
| `INITED`, `NEW`, `REDUCE`, `pulse`, `CRASH`, `DONE` | Event: corpus loaded, new coverage, smaller input with the same coverage (it replaces the entries that no longer own any feature), periodic status, crash, end. |
| `cov` | Edges covered. |
| `ft` | Features: edges and hit-count buckets. |
| `corp` | Number of inputs in the corpus / total size. |
| `new` | Number of new features of this input. |
| `lim` | Current maximum length (it grows when the corpus stops growing). Not shown before `INITED`: the length control starts after the seeds. |
| `exec/s`, `rss` | Speed and memory of the agent. |
| `L` | Length of the input / maximum length. |
| `MS` | Mutations that produced the input. `Custom` and `CustomCrossOver` are mutations of the custom mutator. `I2S` is a comparison operand put in the input, `SOLVE` an input from the solver, `CONCOLIC` an input from concolic execution, `SYNC` an input of another worker. |

## `repro`

Runs inputs and prints the result: the crash with its stack trace, or OK. Use it to check a fix, or under a debugger with `--no-build`.

```shell
dotnet fuzz repro -t ParseHeader .fuzz/ParserFuzzTargets.ParseHeader/crashes/exception-1ad427114a7b521f
dotnet fuzz repro -t ParseHeader .fuzz/ParserFuzzTargets.ParseHeader/crashes   # all the files of the directory
dotnet fuzz repro -t ParseHeader --dir Regressions/ParserFuzzTargets.ParseHeader  # the regressions of the target
```

```
INFO: Target: ParserFuzzTargets.ParseHeader (runtime 10.0.0)
CRASH: .fuzz/ParserFuzzTargets.ParseHeader/crashes/exception-1ad427114a7b521f (14 bytes, 0.4ms)
==exception== System.IndexOutOfRangeException Index was outside the bounds of the array.
System.IndexOutOfRangeException: Index was outside the bounds of the array.
   at MyParser.Parse(String text) in /src/MyParser/MyParser.cs:line 42
   at ParserFuzzTargets.ParseHeader(String text) in /src/MyParser.Fuzz/ParserFuzzTargets.cs:line 12
Hash: 1ad427114a7b521f
Executed 1 input(s), 1 crash(es)
```

The stack trace stops at the fuzz target: the frames of the fuzzer that call it are removed, here and in the crash reports (`*.txt`).

The files of the directories (and their subdirectories) are run in order, except the crash reports (`*.txt`) and the hidden files. The exit code is 1 when an input crashes, so `repro --dir` can check the regressions in a script.

The file of a race (`race-*`, see [`race`](#race)) runs under the race detector instead, in a new process for each attempt, until the same race is seen: at most 20 times. The attempts use the seed of the delays, and the other input, that are in the report next to it (`*.txt`). If `race` had `--include` or `--exclude`, give the same ones to `repro`: the command that `race` prints at the end has them.

## `race`

Finds two kinds of bugs that the other commands only see by chance:

- **Data races**: two threads use the same memory without synchronization, and one of them writes.
- **Deadlocks**: threads take the same locks in different orders, so they can block each other.

```shell
dotnet fuzz race -t ParseHeader                                        # the corpus, the regressions and the seeds of the target
dotnet fuzz race -t ParseHeader .fuzz/ParserFuzzTargets.ParseHeader/corpus/0a1b2c   # some inputs, or directories
dotnet fuzz race -- dotnet test                                        # any command that starts .NET, with its child processes
```

```
==race== MyParser.Cache.Entry.Count
First: write by thread 4
   at MyParser.Cache.Add in /src/MyParser/Cache.cs:line 42
   at MyParser.Parser.Parse (lambda) in /src/MyParser/Parser.cs:line 17
Then: read by thread 6
   at MyParser.Cache.Trim in /src/MyParser/Cache.cs:line 58
   at MyParser.Parser.Parse (lambda) in /src/MyParser/Parser.cs:line 21
Seen: 3 time(s)
Hash: 39f9bc4cbbae6c0a
Input: .fuzz/ParserFuzzTargets.ParseHeader/corpus/0a1b2c (5 bytes)
Saved: .fuzz/ParserFuzzTargets.ParseHeader/crashes/race-39f9bc4cbbae6c0a

1 race(s), 0 publication(s), 0 deadlock(s)
```

The two accesses don't have to happen at the same time: the race is found when nothing orders them. So one run is often enough, and a correct program stays silent even when it is slow.

[Finding data races and deadlocks](race-detector.md) explains the reports, how to fix them, and the limitations.

It is the same for a deadlock. The threads don't have to block each other, each one only has to run:

```
==possible deadlock== MyBank.Account.Gate
These threads take the same locks in different orders: they can block each other.
Thread 4 holds lock 0 (MyBank.Account.Gate)
   at MyBank.Bank.Transfer in /src/MyBank/Bank.cs:line 12
  and requests lock 1 (MyBank.Account.Gate)
   at MyBank.Bank.Transfer in /src/MyBank/Bank.cs:line 14
Thread 6 holds lock 1 (MyBank.Account.Gate)
   at MyBank.Bank.Transfer in /src/MyBank/Bank.cs:line 12
  and requests lock 0 (MyBank.Account.Gate)
   at MyBank.Bank.Transfer in /src/MyBank/Bank.cs:line 14
```

The same thread can be there twice: these are two tasks that ran one after the other on it, but that could run at the same time.

When threads really block each other, the report says `==deadlock==`. This includes a thread that waits for a task or for another thread (`Wait`, `Result`, `Join`) while it holds a lock that this one needs.

| Option | Description |
| --- | --- |
| `--repeat` | Number of times each input runs. Default: 1. |
| `--delay` | Make the threads wait for a short random time around their synchronization, to show the races that an unrelated lock usually hides. Slower. |
| `--seed` | The seed of the delays, with `--delay`. Default: random. It is in each report. The same seed gives the same delays, not always the same schedule. |
| `--include`, `--exclude` | The assemblies to check, as for `run`: by default, the projects and the assemblies that they reference by path, but not the packages. The other ones are still followed, so their locks count. |
| `--suppress` | A file with the reports to hide. Each line is the name of a method, a field, a collection or a lock (`*` is a wildcard, `#` starts a comment). The output says how many were hidden. |
| `--no-deadlocks` | Only look for races. |
| `--publication` | Exit with 1 for a `publication` too. |
| `--detector-memory` | What the detector can use in each process before it forgets the oldest accesses. Default: 1GB. A warning says when it happens, as races may then be missed. |
| `--output`, `-o` | The directory of the corpus and crashes, as for `run`. |

- **A race is saved in the crash directory**: `race-<hash>` is the smallest input that showed it, and `race-<hash>.txt` the report. The hash depends on the methods and on the fields, not on the lines, so it is the same after an unrelated change. Check the fix with [`repro`](#repro). `minimize` doesn't work on it.
- **A deadlock is saved in the same way**, as `deadlock-<hash>`.
- **The locks that count** are `lock`, `Monitor`, `Lock`, synchronized methods, `Mutex`, the write and upgradeable locks of `ReaderWriterLockSlim`, and the semaphores with an initial count of 1 that are released by the thread that took them. A lock requested with a time limit, or with `SemaphoreSlim.WaitAsync`, is not reported.
- **A command whose threads are blocked** is stopped after 30 seconds, as it may never end.
- **A server** doesn't end by itself: `Ctrl+C` stops the command, and writes what was found.
- **A race between two inputs** happens when the work that an input left running uses the same memory as a later one. The report names both.
- **A `publication`** is an object given to another thread through an ordinary field. .NET guarantees that its fields are visible, so it is often harmless: it is printed, but not saved.
- **The limits** apply to the target, not to the detector: its memory is added to `--memory-limit`, and the timeouts are multiplied by 10. `--malloc-limit` is ignored, as the detector also allocates objects in the target: use `run` or `repro` to check it. The crashes and the timeouts of the target are saved, as `run` does.
- **Exit codes**: 0 when nothing is found, 1 for a race, a deadlock or a crash, 2 for an error. With `-- <command>`, when nothing is found, it is the exit code of the command.
- **Requirements**: .NET 10 or 11, x64 or Arm64, and no other profiler. When the detector can't work, or when no assembly is checked, the command fails: it never says that there is no race in that case. Native AOT isn't supported.

## `promote`

Copies a crash into the regressions of the target (`<project>/Regressions/<Type.Method>/`), to keep it as a test once the bug is fixed. The name of the file is kept: its prefix is the crash kind, which tells the [xUnit integration](writing-fuzz-targets.md#running-the-inputs-as-unit-tests) whether to run it in an agent process.

```shell
dotnet fuzz promote -t ParseHeader .fuzz/ParserFuzzTargets.ParseHeader/crashes/exception-1ad427114a7b521f
dotnet fuzz promote -t ParseHeader --minimize .fuzz/ParserFuzzTargets.ParseHeader/crashes/stackoverflow-0c9e1f3a5d7b2468
```

| Option | Description |
| --- | --- |
| `--target`, `-t` | Required: the regressions are stored by target. With `Type.Method` or the full name, the project is not built; with the method name or the name of the target, it is built (or `--assembly` is used) to find the type of the target. |
| `--output`, `-o` | The directory of the regressions. Default: `<project>/Regressions/<Type.Method>`. |
| `--minimize` | Minimize the input first (see `minimize`). The project is built, unless `--assembly` is given. |
| `--runs` | Maximum number of executions to minimize. Default: 10000. |

## Project layout

A fuzzing project uses three folders per target, named `Type.Method` after the method of the target (here `ParserFuzzTargets.ParseHeader`):

```
MyLib.Fuzzing/
  Corpus/ParserFuzzTargets.ParseHeader/        Seed inputs: valid samples of the format. Committed.
  Regressions/ParserFuzzTargets.ParseHeader/   Inputs of fixed crashes (dotnet fuzz promote). Committed.
  .fuzz/ParserFuzzTargets.ParseHeader/         The working directory of `run`: corpus, crashes, statistics. Not committed.
  .fuzz/.instrumented/                         The instrumented assemblies, shared by the targets. Not committed.
```

- `run` loads `Corpus/<Type.Method>/` and `Regressions/<Type.Method>/` as seeds, with the seeds of the target defined in code (`[FuzzSeed]`, `[FuzzSeedSource]`), so the fuzzer starts from the inputs that found bugs before. It prints the directories it looks for (see [Messages](#messages)). A regression that crashes again doesn't stop the run (see [Crashes](#crashes)).
- `Type` is the simple name of the type, without its namespace (nor its declaring types): `Corpus/MyLib.ParserFuzzTargets.ParseHeader/` is not used. `run` and `list` warn about the subfolders of `Corpus/` and `Regressions/` that match no target.
- The folder doesn't depend on how the target is given to `--target` (`ParseHeader`, `ParserFuzzTargets.ParseHeader` or `MyLib.ParserFuzzTargets.ParseHeader`) nor on its name (`[FuzzTarget("header")]`). Targets with the same method name in different types (`JsonTargets.Parse`, `XmlTargets.Parse`) have their own folders, but types with the same name in different namespaces (`A.Parsers.Parse`, `B.Parsers.Parse`) share them: `run` and `list` warn about it.
- Hidden files and folders (starting with `.`) and the crash reports (`*.txt`) are not inputs.
- `run` writes a `.gitignore` into `.fuzz/`, so the working files are never committed.
- `Meziantou.FuzzTesting.Abstractions` removes `Corpus/` and `Regressions/` from the items of the project (`Compile`, `EmbeddedResource`, `Content`, `None`): an input named like a source file (e.g. `*.cs`) is not compiled, and the inputs are not embedded or copied to the output. The folders are set by the `FuzzCorpusDirectory` and `FuzzRegressionsDirectory` MSBuild properties (see [Running the inputs as unit tests](writing-fuzz-targets.md#running-the-inputs-as-unit-tests)).
- With `Meziantou.FuzzTesting.Xunit`, `Corpus/` and `Regressions/` are copied to the output of the test project, and each input is a test case.

## `minimize`

Shrinks a crashing input while it gives the same crash (same kind and hash): it removes chunks of bytes, then replaces bytes with simpler ones (`0`, `'0'`, space).

```shell
dotnet fuzz minimize -t ParseHeader .fuzz/ParserFuzzTargets.ParseHeader/crashes/exception-1ad427114a7b521f
```

| Option | Description |
| --- | --- |
| `--output`, `-o` | Where to write the minimized input. Default: `<input>.min`. |
| `--runs` | Maximum number of executions. Default: 10000. |
| `--max-time` | Maximum duration. Default: 5m. |

## `cmin`

Selects a minimal set of inputs with the same coverage as all the inputs, like libFuzzer's `-merge=1`. Use it to shrink a corpus that grew over a long time, or to merge corpora. Inputs that crash are skipped.

```shell
dotnet fuzz cmin -t ParseHeader .fuzz/ParserFuzzTargets.ParseHeader/corpus other-corpus -o merged-corpus
```

The output directory is required and must not be one of the inputs. The inputs run in parallel, on one agent per core by default: use `--jobs 1` (`-j`) when the target can't run several times at once (e.g. it uses a fixed port or file), or a lower number to use less memory. The number of agents doesn't change the selection when the coverage of the target only depends on the input. `-v` lists the instrumented assemblies.

## `coverage`

Runs inputs (e.g. the corpus) and reports the code they cover: `coverage.txt` (blocks covered per method) and `coverage.html` (the source files, with the covered, partially covered and not covered lines). The source lines come from the PDB files.

```shell
dotnet fuzz coverage -t ParseHeader .fuzz/ParserFuzzTargets.ParseHeader/corpus -o fuzz-coverage
```

`-v` lists the instrumented assemblies.

## `selftest`

Checks that the crashes are detected on this machine: it fuzzes built-in targets that throw, overflow the stack, use too much managed and unmanaged memory, allocate a large array, hang, call `Environment.FailFast` and read address 0. Each must be found, with the right kind, reproduced, and fuzzing must continue after it.

```shell
dotnet fuzz selftest
dotnet fuzz selftest --case stack-overflow --case hang -v
```

With `-v`, the output of the fuzzer also shows which memory limits are used (Job Object, cgroup, address space limit, GC heap hard limit, polling). Run it once on a new machine or CI image.

## Exit codes

| Code | Description |
| --- | --- |
| 0 | Success: no crash found, or the command succeeded. |
| 1 | A crash was found (`run`, `repro`), or a self-test failed. With `run --ignore-known-crashes`, only a crash that is not a known crash of `Regressions/`. |
| 2 | Error: invalid arguments, build failure, target not found, invalid target... |
