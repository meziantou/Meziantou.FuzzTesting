# How it works

```
dotnet fuzz (engine)                                  agent process
┌──────────────────────────────┐    named pipe     ┌──────────────────────────────┐
│ corpus, scheduler, mutations │ ◄── Run / Done ──► │ loads the instrumented target│
│ coverage feedback            │                   │ decodes the parameters       │
│ input-to-state, solver       │   shared memory   │ runs the target on a thread  │
│ crash detection & storage    │ ◄───────────────► │ with a fixed stack size      │
└──────────────────────────────┘ input, coverage,  └──────────────────────────────┘
                                 comparisons, reads
```

## Processes

The engine never runs the code under test. It starts an **agent** process (`dotnet Meziantou.FuzzTesting.Agent.dll`, with the runtime version of the target), which loads the instrumented assemblies in its own `AssemblyLoadContext` and runs the target in a loop:

1. the engine writes the input into the shared memory and sends `Run` on a named pipe;
2. the agent clears the coverage map and the logs, decodes the parameters from the input, and calls the target on a dedicated thread with the configured stack size;
3. the agent answers `Done` (success, ignored exception, or the exception with its stack trace) on the pipe. The stdout and stderr of the agent are captured for the crash reports.

The shared memory is a memory-mapped file in the work directory (named mappings don't exist on Linux and macOS). It contains a header with the protocol version and the offsets, the input, the coverage map (64 KiB), the comparison log, the read log, and the block trace used by `coverage`.

The engine always has the input that is running, so when the agent dies it knows which input killed it. It then reads the exit code and the stderr of the agent to classify the crash, and starts a new agent.

## Instrumentation

The assemblies of the target folder are rewritten with System.Reflection.Metadata (`Meziantou.FuzzTesting.Metadata`), except the framework and the fuzzing assemblies (`--include`/`--exclude` change the selection). Strong-name signatures are removed and a reference to `Meziantou.FuzzTesting.Runtime` is added. The result is cached by the hash of the input files and the options.

For each method, the instrumenter computes the basic blocks (the first instruction, the targets of branches, the instructions after a branch, the handlers of `try` blocks) and inserts `Coverage.Hit(blockId)` at the start of each block. Branches and exception handlers pointing to a block are moved to the inserted instructions. The block ids are derived from the module, the method token and the IL offset, so they are the same on every run. A `*.fuzzmap.json` file next to each instrumented assembly maps ids to methods, IL offsets and source lines (read from the portable or embedded PDB; Windows PDBs aren't read, so their lines are missing).

`Coverage.Hit` records **edges**, like AFL: `map[current ^ previous]++`, then `previous = current >> 1`. The previous block is thread-static.

Comparisons are instrumented too (unless `--no-cmplog`):

- integer comparisons and branches (`beq`, `blt`, `ceq`, `clt`…): the operands are copied to locals and logged with the comparison kind and the result;
- `switch`: the value and the number of cases;
- calls to `string.Equals`, `==`, `string.Compare`, `StartsWith`, `EndsWith`, `Contains`, `IndexOf`, span `SequenceEqual`/`StartsWith`… are replaced by wrappers with the same signature that log the operands and call the original method.

When the instrumented code runs outside the fuzzer, the hooks write to a private buffer and do nothing else.

## Feedback

After each execution, the hit counts of the coverage map are put into buckets (1, 2, 3, 4-7, 8-15, 16-31, 32-127, 128+). A **feature** is an (edge, bucket) pair. An input is interesting when it has a feature never seen before: it is added to the corpus (`NEW`). An input that has the same features as a corpus entry but is smaller replaces it (`REDUCE`).

Each feature is owned by the smallest input that has it. Entries that don't own any feature are removed from the corpus. The scheduler chooses the entries to mutate with weights: favored (owning many features), small, fast entries, and entries whose mutations found new inputs, are chosen more often.

The maximum length starts small and grows when no new input is found for a while, like libFuzzer's `-len_control`: short inputs are faster and easier to explore.

## Mutations

An input is mutated by a stack of 1 to 5 mutations, like libFuzzer:

| Mutation | Description |
| --- | --- |
| `EraseBytes`, `InsertByte`, `InsertRepeatedBytes` | Change the length |
| `ChangeByte`, `ChangeBit`, `ShuffleBytes` | Change bytes |
| `ChangeASCIIInt`, `ChangeBinInt` | Change an integer written in decimal, or in binary (little- and big-endian) |
| `CopyPart`, `CrossOver` | Copy bytes from the input itself, or from another entry of the corpus |
| `ManualDict` | Insert or overwrite with a word of the `--dict` files |
| `CmpDict` | A word from the operands of the comparisons of the last executions |
| `PersAutoDict` | A word that led to new coverage before |
| `TypedField` | Change a value read by the target as a whole: an integer with interesting values (0, -1, ±1, min, max, powers of 2), a string with a dictionary word… |

The **read log** makes the last one possible: `FuzzInput` (and the decoding of typed parameters) records the offset, the length and the type of each value read. The fuzzer knows that bytes 4 to 7 are an `int` and bytes 8 to 20 a string.

## Comparisons

The comparison log contains, for each comparison executed, its site, its kind, its result and its operands. It's used in three ways.

**Dictionary**: the operands are added to `CmpDict` (the "table of recent compares" of libFuzzer).

**Input-to-state** (`I2S`, like RedQueen): when an operand appears in the input (little- or big-endian, 1 to 8 bytes, in decimal or hexadecimal text, ±1), it is replaced by the other operand. `if (header == 0xDEADBEEF)` is solved in a few executions: the value of `header` is in the input, it is replaced by `0xDEADBEEF`. The same works for strings: `"admin"` replaces the string read from the input.

**Solver** (`SOLVE`): input-to-state works when the operand is a copy of the input. When it's computed (`x * 3 + 7 == 0x12345678`), the solver takes over:

1. A comparison site is **stuck** when it was executed many times with the same result. It is retried later with a backoff, and given up after a few attempts.
2. **Colorization**: the fields of the read log are changed one by one (two values per field) and the input is run again, to find which fields the operands depend on, and how. When an operand changes as `a * field + b` (modulo 2ⁿ, with sign or zero extension), the relation is kept; otherwise the operand is opaque.
3. A **problem** is built: one bit-vector variable per field, with its width and range (`ReadInt32InRange`); the target comparison with the other result; and the other comparisons of the execution that depend on the same fields, with their observed results (the **path prefix**), so that the solution still reaches the comparison.
4. The problem is solved by the built-in solver (linear equations modulo 2ⁿ with modular inverses, boundary values, backtracking) and, when it fails and Z3 is available, by Z3 with a timeout (200 ms).
5. The solution is written into the fields of the input (the input is re-encoded when the values have a different size), and the input is run: if it has new coverage, it is added to the corpus.

The solver runs on a background task, so it doesn't slow down the mutations. Opaque operands (hashes, values from a table) are not solved: the other strategies may find them.

## Concolic execution

The solver above models one field per operand. With `--concolic`, the fuzzer also runs **concolic execution**: concrete execution of an input, plus a symbolic record of how integer values derive from it. Conditions on several fields (`a + b == 0x2222221 && a - b == 0x2468AD`), or on values computed across method calls, fields and arrays, can then be solved.

**Instrumentation.** The target is instrumented a second time, into `.concolic/`, in a separate mode (no coverage, no comparison log). Each frame gets a **shadow**: one slot per argument, local and evaluation stack position (known statically from a stack type analysis). A slot holds an expression node, or 0 when the value is concrete. The integer instructions (`add`, `mul`, `xor`, shifts, conversions, comparisons, `ldelem`/`stelem`…) are replaced by calls that compute the concrete result and create the node. Each branch on a value that depends on the input (`brtrue`, `beq`, `blt`…, `switch`) records the node and the outcome. Calls pass the argument nodes to the callee and get the return node back; class fields, static fields and arrays have shadows too. The values read from the `FuzzInput` (and the typed parameters) are the variables: an integer read, or a byte of a byte array read. Everything else (floats, strings, spans, framework code) is concrete.

**Trace.** The nodes and branches are written into a region of the shared memory of a second agent, started on first use. Each new corpus input is traced once.

**Exploration** (generational search, like SAGE): for each branch of the trace whose other outcome was never seen, a problem is built: the negated branch, plus the branches before it that share variables with it (the path prefix, at most 64). Each branch outcome is targeted at most three times. The problems are solved on a background task (built-in solver, then Z3), and the solutions are written into the input: bytes in place, integer fields re-encoded with the read log. The new inputs are run (`CONCOLIC`), and those with new coverage are added to the corpus, then traced in turn.

Concolic execution is much slower per execution than fuzzing, but it runs once per corpus input. The other stages keep running while the solver works.

## Crash detection

Several mechanisms, because no single one catches everything:

| Crash | Detection |
| --- | --- |
| Exception | Caught by the agent and reported with the stack trace. Exceptions of `IgnoredExceptions` are not crashes. `Trace.Assert` failures throw. |
| Timeout | No answer from the agent before `--timeout`: it is killed. |
| Stack overflow | The process dies with `0xC00000FD` (Windows) or `SIGABRT` (Unix), and the runtime writes `Stack overflow.` and the stack to stderr. The recursive frames are folded so that the same recursion with a different depth gives the same crash. The target runs on a thread with `--stack-size`, so the depth is the same on every machine. |
| Managed out of memory | The agent runs with `DOTNET_GCHeapHardLimit`: the allocation throws `OutOfMemoryException`. The agent is restarted after that. |
| Process out of memory | Windows: the agent is in a Job Object with a process memory limit (and is killed with the engine). Linux: a cgroup v2 with `memory.max` when one can be created. Otherwise, and in addition: the working set of the agent is polled. |
| Large allocation | The agent compares `GC.GetTotalAllocatedBytes` before and after the execution with `--malloc-limit`. |
| FailFast, access violation, exit | Exit code and stderr of the agent. |

Crashes are deduplicated by their kind and a hash of the top frames of the stack. Each unique crash is saved once, with a `.txt` file describing it.

When the memory of the agent gets close to the limit between executions (a slow leak in a static cache, for example), the agent is restarted: this is not reported as a crash.

`dotnet fuzz selftest` checks all these mechanisms on the current machine.

## Parallel workers

With `-j N`, N engines run in the same process, each with its own agent, random seed, and work directory. They write to the same corpus directory, and each one regularly loads the new files written by the others (`SYNC`). The first crash stops all the workers (unless `--keep-going`), and the statistics are merged.

## Tools

- `minimize` runs the crashing input with chunks removed (from half the input down to single bytes), then with bytes replaced by simpler ones, and keeps a change when the crash has the same kind and hash.
- `cmin` runs every input, then takes the inputs from the smallest to the largest, keeping those that add a feature.
- `coverage` instruments the target with the block trace (one bit per block, set by `Coverage.HitTraced`), runs the inputs, and maps the blocks to source lines with the `*.fuzzmap.json` files.
