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

1. the engine writes the input into the shared memory, clears the coverage map, and increments the request sequence of the control block;
2. the agent clears the logs, decodes the parameters from the input, and calls the target on a dedicated thread with the configured stack size;
3. the agent writes the result into the control block (success or ignored exception) and increments the response sequence. A result with a message (an exception with its stack trace, a large allocation) is sent on the named pipe first. The stdout and stderr of the agent are captured for the crash reports.

The two processes hand executions over through the shared memory, without a system call when both are busy: each side spins for a short time (200 µs) waiting for the sequence of the other, then blocks on the pipe after setting a flag that asks the other side to wake it up with a message. For a fast target, the latency of waking up a blocked thread was most of the cost of an execution: spinning makes fuzzing several times faster. Spinning uses a core per process, so it is disabled when the workers of `-j` (and their concolic agents) need more cores than the machine has.

The engine clears the coverage map, rather than the agent: the lines of the map stay in the cache of the core of the engine, and only the lines the target writes move between the processes. It clears it while it reads the features of an execution, in the same pass, and only the parts of the map that were hit.

### Batches

For a fast target, a round trip per execution still costs more than the target. The engine sends **batches** of mutated inputs instead (up to 64, `--batch-size`): the stacks of mutations of several corpus entries, written one after the other in a batch region of the shared memory. The agent runs them one after the other and decides itself whether an input is worth sending back: the engine publishes in the shared memory the buckets seen for each edge, and for each feature the length of its smallest corpus input. The agent stops the batch at the first input that crashes, or that hits a new feature or a feature with a larger smallest input (the same rule as the engine): the engine processes that input as any other execution, with its coverage in the map. The other inputs ran without finding anything: the agent clears the parts of the map they hit, and the engine only counts them. This check is most of the work of the agent for a fast target, so it is kept small: the map is scanned 64 bytes at a time, and only the chunks that were hit are cleared (the whole map when most of them were); the extra features (see [Feedback](#feedback)) are scanned only when the execution wrote one; and the engine also publishes, for each edge, the largest length of the owners of its features, so an input at least that long is rejected without looking up its features one by one. For one input in 16, the agent also counts the edges it hit in the shared memory, for the [scheduler](#feedback).

The batches are smaller for slow targets, so a batch runs for about 1 ms: the status lines and the stop conditions are not delayed. The timeout applies to each input: the agent writes the index of the input it runs in the shared memory, the watchdog of the engine restarts the timeout when it changes, and the engine knows which input crashed or killed the process. The comparisons are recorded on the first input of some batches, for the cmp dictionary. The input-to-state candidates run in batches too: most of them find nothing. Custom mutations, the solver and concolic stages, and the inputs added to the corpus (run again to record their reads and comparisons) run one at a time.

### In-process execution

With `--in-process`, the engine loads the instrumented assemblies in its own process, in a separate `AssemblyLoadContext` (sharing the runtime and abstractions assemblies, like the agent), and calls the target directly, on a thread with the stack size of the target: no round trip at all. An exception, an ignored exception, an assertion failure, a large allocation and an out of memory exception are reported as with the agent.

The target is not isolated. A stack overflow, `Environment.FailFast` or an access violation ends the process: the input of each execution is written to a memory-mapped file of the work directory (`in-process.shm`), with a marker while it runs, and the next run with the same output directory saves the input of an execution that never ended as a crash (`exit-*`), then stops (run it out of process to see the error). A timeout can't stop the target: the watchdog saves the input as a timeout crash and ends the process. An unhandled exception on another thread is saved before the process ends. The memory limit is not enforced (the malloc limit of each execution is). The coverage hooks are global to the process: `-j` is not supported in process.

The shared memory is a memory-mapped file in the work directory (named mappings don't exist on Linux and macOS). It contains a header with the protocol version and the offsets, the control block, the input, a second input (for the cross-over of a custom mutator), the coverage map (64 KiB), the comparison log, the read log, the block trace used by `coverage`, and the batch region with the feedback published for the batches.

The engine always has the input that is running (for a batch, the agent writes the index of the input it runs in the shared memory), so when the agent dies it knows which input killed it. It then reads the exit code and the stderr of the agent to classify the crash, and starts a new agent.

## Instrumentation

The user code of the target folder (the projects and direct references listed in the `.deps.json` file of the target) is rewritten with System.Reflection.Metadata (`Meziantou.FuzzTesting.Metadata`). Packages, the framework and the fuzzing assemblies are not (`--include`/`--exclude` change the selection). Strong-name signatures are removed and a reference to `Meziantou.FuzzTesting.Runtime` is added. The result is cached in `.fuzz/.instrumented/` of the project, shared by its targets: one folder per build output folder, target assembly and options, named after the hash of these and of the files of the build output (name, size, modification time). A folder is created under a lock (`.lock`) into a temporary folder, renamed when complete, and never modified afterwards, so a running session keeps its assemblies when the project is rebuilt. Each session holds a shared lock on the folder it uses; the older folders of the same build output and options, and those of build outputs that no longer exist, are deleted once no session holds them.

For each method, the instrumenter computes the basic blocks (the first instruction, the targets of branches, the instructions after a branch, the handlers of `try` blocks) and inserts `Coverage.Hit(blockId)` at the start of each block. Branches and exception handlers pointing to a block are moved to the inserted instructions. The block ids are derived from the module, the method token and the IL offset, so they are the same on every run. A `*.fuzzmap.json` file next to each instrumented assembly maps ids to methods, IL offsets and source lines (read from the portable or embedded PDB; Windows PDBs aren't read, so their lines are missing).

`Coverage.Hit` records **edges**, like AFL: `map[current ^ previous]++`, then `previous = current >> 1`. The previous block is thread-static.

Comparisons are instrumented too (unless `--no-cmplog`):

- integer comparisons and branches (`beq`, `blt`, `ceq`, `clt`…): the operands are copied to locals and logged with the comparison kind and the result;
- `switch`: the value and the number of cases;
- calls to `string.Equals`, `==`, `string.Compare`, `StartsWith`, `EndsWith`, `Contains`, `IndexOf`, span `SequenceEqual`/`StartsWith`… are replaced by wrappers with the same signature that log the operands and call the original method.

**State variables** are instrumented too (unless `--no-states`): before each store to a field or a local whose type is an enum (8 to 32 bits, not a `[Flags]` enum), a call records the transition from the previous value to the new one (see [Feedback](#feedback)). A field has the same id in every method that writes it.

When the instrumented code runs outside the fuzzer, the hooks write to a private buffer and do nothing else.

### Framework assemblies

An assembly of the shared framework (`System.Text.Json`, `System.Formats.Asn1`, `System.Reflection.Metadata`…) is instrumented when an `--include` pattern names it explicitly. The engine asks the runtime of the target (`dotnet exec` of the agent with the `runtimeconfig.json` of the target) for its framework folders, and instruments the assembly from there into the folder of the instrumented target: the version is the one the target runs with. ReadyToRun images are made IL-only. The agent loads the target in its own `AssemblyLoadContext`, which loads the instrumented copy instead of the one of the runtime; a framework assembly of the target folder that isn't instrumented is still loaded from the runtime. The fuzzing assemblies, `System.Private.*`, `System.Runtime`, `mscorlib` and `netstandard` are never instrumented.

Such an assembly is loaded only in the context of the target: the framework assemblies that depend on it (and the fuzzing runtime) keep using the one of the runtime. The comparison wrappers of the fuzzing runtime whose signature uses one of these assemblies (the `Regex` hooks when `System.Text.RegularExpressions` is instrumented) are not used: their types would be those of the other copy. The code of the assembly is instrumented instead, so its comparisons are recorded anyway. The `System.Text.Json` hooks are the exception: they are in their own assembly, `Meziantou.FuzzTesting.Runtime.Json`, which the context of the target loads (from the folder of the runtime) like an assembly of the target, so they take the types of the instrumented copy and keep recording the property names.

## Feedback

After each execution (or by the agent for the inputs of a batch, see [Batches](#batches)), the hit counts of the coverage map are put into buckets (1, 2, 3, 4-7, 8-15, 16-31, 32-127, 128+). A **feature** is an (edge, bucket) pair. An input is interesting when it has a feature never seen before: it is added to the corpus (`NEW`). An input that is smaller than the owner of one of its features is added too (`REDUCE`), and the entries that don't own any feature anymore are removed at once: like libFuzzer, a `REDUCE` that takes all the features of an entry replaces it, and the corpus count doesn't grow.

Each feature is owned by the smallest input that has it. Entries that don't own any feature are removed from the corpus (and from the corpus directory). The files of the corpus directory are written and deleted on a background thread, in order, so a burst of new inputs doesn't stop the fuzzing; the queue is flushed before the final statistics and when the engine stops on a crash. The scheduler chooses the entries to mutate with weights: favored (owning many features), small, fast entries, and entries whose mutations found new inputs, are chosen more often. So are the entries that reach **rare edges**, like the rare-edge schedules of AFL++ and FairFuzz: the engine (and the agent, for the inputs of the batches) counts how many executions hit each edge, on one execution in 16, and the weight of an entry grows with the rarity of its rarest edge (the square root of the ratio with the median entry, between 0.25× and 8×). The code few executions reach is the frontier of the exploration: mutating the inputs that reach it explores it further. The rarity is updated every 32,768 executions.

The map ends with 16 KiB of **extra features**, interesting in the same way as the edges, but not counted as edges (`extraFeatures` in `fuzzer-stats.json`):

- **State transitions** (like SGFuzz): a store to a state variable sets a feature for the variable and its previous and new values. A parser that keeps its state in an enum, in a loop over tokens or driven by a table, runs the same code for every state: an input that makes it go through a new transition is new coverage anyway, and the corpus keeps the inputs that move the state machine further. Each variable has 16 slots, shared by its transitions: a lexer that keeps the kind of the current token in an enum goes through thousands of transitions, which would otherwise fill the corpus with inputs that differ only by their sequence of tokens (on the benchmark, two thirds of the executions per second and 15 to 20 % of the coverage of the JavaScript and Markdown parsers). `--no-states` disables it.
- **Counters** (like the annotations of IJON): an `int` local incremented by one (`count++`, `matched += 1`) sets a feature for the variable and the bucket of its value (1 to 8, then powers of two up to 15 buckets). A loop that counts how far the input got (the keywords of a sequence matched so far, the fields of a record) runs the same code at each step: an input that gets one step further is new coverage. On the benchmark, `KeywordSequence` is found on 4 seeds of 6 in 2,000,000 executions (1 of 6 without counters). `--no-states` disables it too.
- **Value profile** (`--value-profile`, like libFuzzer's `-use_value_profile`): an integer comparison sets a feature for its site and the number of different bits of its operands (in 8 buckets: 0, 1, 2, 3, 4-5, 6-8, 9-16, 17+), and, when they are equal, for the low 3 bits of the value (a site that matches a value it never matched, such as the next keyword of a sequence, is new coverage); a string or memory comparison sets a feature for the length of the common prefix of its operands (up to 15). Like the state variables, each site has 16 slots: a parser has thousands of comparison sites, they can't fill the extra features. The inputs that get closer to satisfying a comparison are kept, even when input-to-state can't solve it (the operand isn't in the input). The corpus is larger and the executions slower, so it is off by default.

Only new edges count as new coverage for the length control and the start of concolic execution: the value profile finds extra features for a long time without reaching new code.

The maximum length starts small and grows when no new input is found for a while, like libFuzzer's `-len_control`: short inputs are faster and easier to explore.

## Mutations

An input is mutated by a stack of 1 to 5 mutations, like libFuzzer. The mutators are not chosen uniformly: like the mutator scheduling of MOpt and AFL++, each one is weighted by its rate of success, the number of new inputs whose mutation sequence contains it per use (smoothed toward the mean rate, so a mutator rarely applied keeps an average weight). A quarter of the choices stay uniform, so no mutator is abandoned, and the counts are halved regularly, so the weights follow the progress of the campaign. `-v` prints the final weights (`INFO: Mutators: CopyPart 11 %, ...`).

| Mutation | Description |
| --- | --- |
| `EraseBytes`, `InsertByte`, `InsertRepeatedBytes` | Change the length |
| `ChangeByte`, `ChangeBit`, `ShuffleBytes` | Change bytes |
| `ChangeASCIIInt`, `ChangeBinInt` | Change an integer written in decimal, or in binary (little- and big-endian) |
| `CopyPart`, `CrossOver` | Copy bytes from the input itself, or from another entry of the corpus |
| `ManualDict` | Insert or overwrite with a word of the `--dict` files |
| `LitDict` | With `--literals`, a literal of the instrumented code: the string literals and the UTF-8 literals (`"..."u8`) of up to 32 bytes, except the messages (strings with a space longer than 16 characters), those of the target assembly first, up to 8,192 (like the "autodictionary" of AFL++). It finds the keywords compared where the comparison hooks can't see them, e.g. a custom hash table or an assembly that is not instrumented. `-v` prints the number of literals. |
| `CmpDict` | A word from the operands of the comparisons of the last executions |
| `PersAutoDict` | A word that led to new coverage before |
| `TypedField` | Change a value read by the target as a whole: an integer with interesting values (0, -1, ±1, min, max, powers of 2), a string with a dictionary word… |
| `SpliceLines` | Insert lines of another text entry of the corpus at a line boundary, or replace lines with them: the sections and keys of two inputs come together (like the splicing of Grimoire) |
| `EditLines` | Duplicate, delete or swap lines |
| `Tokens` | Replace a token (a run of letters, digits and `_`) with a token of another text entry or a dictionary word, insert a word next to a token with the separator the input uses (a sequence of keywords grows by whole keywords), or after a separator (`key=` gets a value) |

The last three apply only to text inputs (90 % of printable ASCII, whitespace or UTF-8) of up to 4 KiB: a byte-level mutation rarely keeps the structure of a text format. On a binary input they do nothing, and the mutator scheduling soon stops choosing them.

When the target has a [custom mutator](writing-fuzz-targets.md#custom-mutators), each mutation of the stack is done by the custom mutator with its probability (`Custom`, or `CustomCrossOver` with another entry of the corpus for some of them), and by the mutators above otherwise. The custom mutator is code of the target: it runs in the agent, which mutates the input, writes the result to the shared memory (so the engine has it if the target kills the process), then runs it, in the same round trip.

The **read log** makes the last one possible: `FuzzInput` (and the decoding of typed parameters) records the offset, the length and the type of each value read. The fuzzer knows that bytes 4 to 7 are an `int` and bytes 8 to 20 a string.

## Comparisons

The comparison log contains, for each comparison executed, its site, its kind, its result and its operands. Each entry has a fixed size, so the hooks claim one with an atomic increment, without a lock or an allocation: operands longer than 128 bytes are truncated. A site keeps its last 8 comparisons. It's used in three ways.

**Dictionary**: the operands are added to `CmpDict` (the "table of recent compares" of libFuzzer).

**Hooked methods**: the calls to comparison methods are redirected to wrappers that call the original method, then record the operands. Besides the string and span comparisons (`string.Equals`, `StartsWith`, `Compare`, `IndexOf`, `MemoryExtensions`…) and the string comparers (`StringComparer`, `IEqualityComparer<string>`), the hooks cover comparisons done inside the framework, where coverage can't see them:

- **Keyword lookups**: `TryGetValue`, `ContainsKey` and the indexer of `Dictionary`, `IDictionary`, `IReadOnlyDictionary`, `ConcurrentDictionary`, `FrozenDictionary`; `Contains` of `HashSet`, `IReadOnlySet`, `ICollection`, `List`, `FrozenSet`, `Enumerable` (materialized collections only) and spans (C# 14 binds `array.Contains(x)` to `MemoryExtensions`); `Array.IndexOf`; `Enum.Parse` and `Enum.TryParse`. Only string keys are recorded. On a miss, the key is recorded against 4 keys of the collection (the next 4 at each call, up to 4,096 keys), as `KeyLookup` entries. These wrappers are generic: the call to `Dictionary<string, TValue>.TryGetValue` becomes a call to `CmpLog.DictionaryTryGetValue<TKey, TValue>`, instantiated with the arguments of the collection.
- **System.Text.Json**: `Utf8JsonReader.ValueTextEquals` records the token as it is in the input against the expected name. `JsonElement.TryGetProperty`/`GetProperty`, `JsonNode[name]`, `JsonObject.TryGetPropertyValue`/`ContainsKey` record, on a miss, existing names of the object against the missing name, and the quoted name for the dictionary. `JsonSerializer.Deserialize<T>` adds the quoted names of the properties of `T` to the dictionary (from its `JsonTypeInfo`, so naming policies and attributes apply). The JSON reader isn't instrumented by default, so the fuzzer can't build a document from nothing: give it a seed, or instrument it (`--include System.Text.Json`, see [Framework assemblies](#framework-assemblies)); the hooks keep working with the instrumented copy.
- **Parsing**: `Parse`, `TryParse`, `ParseExact` and `TryParseExact` of `DateTime`, `DateTimeOffset`, `DateOnly`, `TimeOnly`, `TimeSpan`, `Guid`, `bool`, `Version`, `IPAddress`, `int`, `long`, `double`, and `Uri.TryCreate`. When the parse fails, sample values are formatted (with the format of `ParseExact`), checked with the same arguments, and recorded as edits of the input (`Parse` entries). A later comparison of the parsed value (`date.Year == 2031`) is then solved by input-to-state on the text.

The lookup, JSON, parsing and regex hooks do more work than copying two operands (reading keys, formatting samples, running the regex). They skip it when the history of their site is already full in the execution: a lookup in a loop records its first calls instead of spending the work of every call on entries that overwrite each other. When the cmp log is disabled (most executions), the wrappers only call the original method and test a flag; they allocate nothing.

**Input-to-state** (`I2S`, like RedQueen): when an operand appears in the input (little- or big-endian, 1 to 8 bytes, in decimal or hexadecimal text, ±1), it is replaced by the other operand. `if (header == 0xDEADBEEF)` is solved in a few executions: the value of `header` is in the input, it is replaced by `0xDEADBEEF`. The same works for strings: `"admin"` replaces the string read from the input. The comparisons of each input that adds new features to the corpus are queued (not those of a `REDUCE`). To leave time to the mutations and the solver, input-to-state gets at most a quarter of the executions, and a comparison (its site and operands) is used for at most 4 inputs: an input found by input-to-state has the same comparisons as its parent, and would otherwise give the same candidates again and again.

Input-to-state also runs on **mutants**: the comparisons of one execution in 64 are recorded, and when that input finds nothing, up to 32 of its candidates run too. A value that the coverage doesn't distinguish (a configuration value compared at the end of the parsing, the key of a dictionary lookup) is often in such an input, with the other parts of the condition that the corpus inputs don't have together. And after input-to-state on a corpus entry, 8 of its candidates (the 4 from the deepest comparisons of the execution, the frontier, and 4 others) run again with the comparison log and are queued as mutants: a **second replacement** can satisfy a check that depends on the first one. This repairs checksums, like RedQueen: input-to-state writes a magic value in the payload, then the checksum that the target computed over the new payload replaces the one of the input. The chain goes on up to 3 replacements (4 candidates of each step run again with the comparison log), in a queue of its own that runs before the sampled mutants: a magic value, then the length field it changed, then the checksum over both. The sampled mutants, the second replacements and the chained ones get at most 15 % of the duration of the run (and stay within the quarter of the executions): their candidates run in batches, but those that run again with the comparison log run one at a time, an order of magnitude slower than a batch of mutations on a fast target. A share of the executions would not limit that cost; a share of the time does.

**Regular expressions**: `Regex.IsMatch` and `Regex.Match` (static and instance methods, source-generated regexes included) are hooked too. Their operands (the pattern and the input) can't be used as they are, so the hook, which runs in the agent, builds inputs that flip the result. To make the test match, it generates a matching string from the parsed pattern: the string alone, after the input or before it. To make the test fail, it removes or changes the matched text. Each candidate is checked with the real regex, then recorded as an edit: a part of the input (with a few characters of context) and its replacement, as a `RegexMatch` entry. Input-to-state applies the edit and the dictionary gets the replacement. The hook also records the literals of the pattern (runs of at least 2 fixed characters, and each alternative: `^(GET|POST) /api` gives `GET`, `POST` and ` /api`), 4 per call in turn, as `DictionaryOnly` entries: the dictionary keeps them, input-to-state ignores them. The generator handles the regular subset of the syntax plus backreferences. Anchors, lookarounds and word boundaries generate nothing, and Unicode categories are sampled from a few characters. Because every candidate is checked, an approximation only wastes a candidate. Balancing groups, conditionals and named blocks (`\p{IsGreek}`) are not supported.

**Solver** (`SOLVE`): input-to-state works when the operand is a copy of the input. When it's computed (`x * 3 + 7 == 0x12345678`), the solver takes over:

1. A comparison site is **stuck** when it was executed many times with the same result. It is retried later with a backoff, and given up after a few attempts.
2. **Colorization**: the fields of the read log are changed one by one (two values per field) and the input is run again, to find which fields the operands depend on, and how. When an operand changes as `a * field + b` (modulo 2ⁿ, with sign or zero extension), the relation is kept; otherwise the operand is opaque. The fields are the integer values read from the input (typed parameters, `ReadInt32`...), the enum values, choices and lengths (as their index), and each byte of the bytes and strings (`ReadOnlySpan<byte>`, `string`...): the bytes of strings stay in ASCII, so the UTF-8 stays valid. At most 32 fields are tried: the fields whose value is an operand of the stuck comparison first, then the others; in an input with more fields than that (a long text), only the bytes that are an operand are tried.
3. A **problem** is built: one bit-vector variable per field, with its width and range (`ReadInt32InRange`); the target comparison with the other result; and the other comparisons of the execution that depend on the same fields, with their observed results (the **path prefix**), so that the solution still reaches the comparison.
4. The problem is solved by the built-in solver (linear equations modulo 2ⁿ with modular inverses, boundary values, backtracking) and, when it fails and Z3 is available, by Z3 with a timeout (200 ms).
5. The solution is written into the fields of the input (the input is re-encoded when the values have a different size), and the input is run: if it has new coverage, it is added to the corpus.

The solver runs on a background task, so it doesn't slow down the mutations. Opaque operands (hashes, values from a table) are not solved: the other strategies may find them. Neither are the operands computed from several fields or bytes, such as a number parsed from its digits (`int.Parse`: concolic execution models it, see below), and the comparisons that don't depend on the input (a loop over a table of constants): they are frequent in text parsers, so many analyzed comparisons are left to the other strategies. At the end of the run, the fuzzer prints how many stuck comparisons were analyzed, sent to the solver and solved (`solverAnalyses`, `solverAttempts` and `solverSuccesses` in `fuzzer-stats.json`).

## Concolic execution

The solver above models one field per operand. With `--concolic`, the fuzzer also runs **concolic execution**: concrete execution of an input, plus a symbolic record of how integer values derive from it. Conditions on several fields (`a + b == 0x2222221 && a - b == 0x2468AD`), or on values computed across method calls, fields and arrays, can then be solved.

**Instrumentation.** The target is instrumented a second time (another folder of the cache), in a separate mode (no coverage, no comparison log). Each frame gets a **shadow**: one slot per argument, local and evaluation stack position (known statically from a stack type analysis). A slot holds an expression node, or 0 when the value is concrete. The integer instructions (`add`, `mul`, `xor`, shifts, conversions, comparisons, `ldelem`/`stelem`…) are replaced by calls that compute the concrete result and create the node. Each branch on a value that depends on the input (`brtrue`, `beq`, `blt`…, `switch`) records the node and the outcome. Calls pass the argument nodes to the callee and get the return node back; class fields, static fields and arrays have shadows too. The values read from the `FuzzInput` (and the typed parameters) are the variables: an integer read, a byte of a byte array read, or a character of a string read. Everything else (floats, spans, framework code) is concrete.

**Strings.** The characters of a string read from the input (`ReadString`, `ReadRemainingString`) are variables when the target reads them with the indexer (`s[i]`), and so are those of the strings derived from it by `Substring`, `Trim`, `TrimStart`, `TrimEnd` and `Split` (found in the strings read before, up to 64 per execution). A condition on characters (`key[0] + value[0] == 'k' + 'v'` after a `Split`) is solved like a condition on bytes. The explorer maps each character back to its byte in the input: a character written as one byte (ASCII) is a 7-bit variable, so the solution stays valid UTF-8; the others (escaped, multi-byte or invalid UTF-8) stay concrete.

**Parsed numbers.** The result of `int.Parse` and `int.TryParse` (the `out` local) is a variable when the text is a string of the input, or derived from it, of 1 to 9 ASCII digits: one integer for the number, not one per digit, so the solver sees `a + b == 5555 && a - b == 3087` as two equations on two unknowns. The solution is written as decimal text in place of the digits, longer or shorter in the remaining string (`5555,0` becomes `4321,1234`), with the same number of digits (zero-padded) in a length-prefixed string. Other formats (signs, spaces, separators) stay concrete.

**Trace.** The nodes and branches are written into a region of the shared memory of a second agent, started on first use. Each new corpus input is traced once.

**Exploration** (generational search, like SAGE): for each branch of the trace whose other outcome was never seen, a problem is built: the negated branch, plus the branches before it that share variables with it (the path prefix, at most 64). Each branch outcome is targeted at most three times, separately for its first 8 executions in the trace: a branch in a loop has another condition at each iteration (the comparison of the `i`-th character). The problems are solved on a background task (built-in solver, then Z3), and the solutions are written into the input: bytes in place, integer fields re-encoded with the read log. The new inputs are run (`CONCOLIC`), and those with new coverage are added to the corpus, then traced in turn.

**Automatic start.** Without `--concolic`, concolic execution starts by itself when the coverage stalls: no new edge for as many executions as it took to find the last one (at least 20,000, at most 200,000), or for as long (at least 10 seconds, at most 2 minutes). On a small target whose edges are found in a few thousand executions, it starts after 20,000. With `--max-time`, it also starts at a quarter of the run: on a large target, new hit counts keep coming and the coverage never stalls in a short run (`INFO: Concolic execution: started, ...`). Started this way, it gets at most 10 % of the time of the fuzzing loop (the symbolic runs and the solutions; the solver runs on another thread). Then every corpus entry is traced, and the new ones as they come. `--no-auto-concolic` disables it. With `-j`, only the first worker starts it.

Concolic execution is much slower per execution than fuzzing, but it runs once per corpus input. The other stages keep running while the solver works. On the [benchmark](../bench/README.md), `--concolic` costs about 7 % of the executions per second, doesn't change the coverage of the parsers (they read spans and compare strings, which are concrete), and finds the bug guarded by two equations on two integers in about 2,000 executions on every seed, where the fuzzer without it never does in 2,000,000. Started when the coverage stalls, it also finds the bug guarded by equations on the characters of a key and a value (`KeyValueEquations`). Use it for targets that compute on integers read from the input: binary formats, checksums, offsets and lengths.

## Crash detection

Several mechanisms, because no single one catches everything:

| Crash | Detection |
| --- | --- |
| Exception | Caught by the agent and reported with the stack trace. Exceptions of `IgnoredExceptions` are not crashes. `Trace.Assert` failures throw. |
| Timeout | No answer from the agent before `--timeout`: it is killed. |
| Stack overflow | The process dies with `0xC00000FD` (Windows) or `SIGABRT` (Unix), and the runtime writes `Stack overflow.` and the stack to stderr. The recursive frames are folded so that the same recursion with a different depth gives the same crash. The target runs on a thread with `--stack-size`, so the depth is the same on every machine. |
| Managed out of memory | The agent runs with `DOTNET_GCHeapHardLimit`: the allocation throws `OutOfMemoryException`. The agent is restarted after that. |
| Process out of memory | Windows: the agent is in a Job Object with a process memory limit (and is killed with the engine). Linux: a cgroup v2 with `memory.max` when one can be created. macOS: the agent limits the growth of its address space (`RLIMIT_AS`) once the target is loaded, to the memory limit minus its working set, so native and managed allocations above it fail with an `OutOfMemoryException`; the limit is lifted to report the crash, and the agent restarts. Otherwise, and in addition: the working set of the agent is polled. |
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
