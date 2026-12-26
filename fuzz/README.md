# Self-fuzzing

`SelfFuzz` fuzzes the code of the fuzzer with the fuzzer. Most targets compare the result with a simple reference or check a property, as a wrong result matters more than an exception here.

| Target | Checks |
| --- | --- |
| `CollectionHookTargets.Lookups`, `Enums` | The hooks of the collections and of the enum methods do the same as the .NET methods |
| `ConcolicTargets.Explore` | The conditions recorded by the concolic execution are true, and the input made from a solution takes the other branch. The values come from integers, arrays, fields, strings and parsed numbers |
| `CoverageTriageTargets.IsInterestingOrClear` | The vectorized triage of the coverage agrees with a simple loop |
| `GlobTargets.IsMatch` | The matcher of `--include` and `--exclude` agrees with a simple one |
| `InputFieldsTargets.Apply` | Values written in an input are read back, and the other reads don't change |
| `InputToStateTargets.GetCandidates` | The candidates are new inputs and respect the limits |
| `InputToStateTargets.ReplaceInteger` | A candidate gives a compared integer its other operand |
| `JsonHookTargets.Documents`, `Readers` | The hooks of `System.Text.Json` do the same as the .NET methods, and don't move the reader |
| `MutatorTargets.Mutate` | A mutator doesn't throw, respects the maximum size, and depends only on its input and seed |
| `ParseHookTargets.Dates`, `Numbers`, `Values` | The hooks of the parse methods do the same as the .NET methods: same result, same exception |
| `RegexGeneratorTargets.Generate` | The generator of the regex hooks never throws on a pattern .NET accepts |
| `RegexHookTargets.Regexes` | The hooks of `Regex` do the same as the .NET methods |
| `RewriterTargets.Rewrite` | A generated program does the same after its IL is decoded, padded and encoded again |
| `RewriterTargets.Instrument` | A generated program does the same with the coverage, comparison and state hooks |
| `RewriterTargets.InstrumentSymbolic` | A generated program does the same with the hooks of the concolic execution, and the recorded conditions are true |
| `SolverTargets.Solve` | The models of the built-in solver satisfy the problem, and a problem it calls unsatisfiable has no solution (all the values are tried) |
| `StringHookTargets.Strings`, `Spans` | The hooks of the string and span methods do the same as the .NET methods |
| `StringReadLayoutTargets.Decode` | The text is the one `FuzzInput` reads, and each character is mapped to its bytes |
| `ValueHookTargets.Comparisons`, `FloatingPoints` | The hooks of the comparisons of dates, numbers, GUIDs... do the same as the operators and the .NET methods |
| `WordDictionaryTargets.RoundTrip` | An escaped dictionary word is read back |
| `WordDictionaryTargets.Parse` | An invalid dictionary is rejected with a `FormatException` |
| `XmlHookTargets.Documents`, `Readers` | The hooks of the XML documents and readers do the same as the .NET methods, and don't move the reader |

Fuzz a target with the fuzzer of the working tree, from the root of the repository:

```shell
dotnet run --project src/Meziantou.FuzzTesting.Cli -c Release -f net10.0 -- run --project fuzz/SelfFuzz -t SolverTargets.Solve --max-time 5m
```

Add `--no-cmplog` for the `*HookTargets` (the weekly run does it). Otherwise the fuzzer also replaces the .NET methods they call with its own hooks: a hook is compared with itself, and its bugs are hidden.

`dotnet test` runs the seeds and the inputs of `Regressions/`, without fuzzing. Add a crash to them with `promote` (instead of `run` above).

## Weekly run

[`fuzz.yml`](../.github/workflows/fuzz.yml) fuzzes all the targets every Sunday (4 hours, shared between them), and starts from the corpus of the previous run. It can also be started by hand, on any branch.

Each new crash opens an issue with the label `fuzzing`, its report and the commands to reproduce it (on `main` only). A crash is reported once:

- It is ignored while its issue is open, or when the issue was closed as not planned or duplicate.
- It opens a new issue if it comes back after its issue was closed as completed.

The issues are matched by a hidden comment in their body, made of the target and the hash of the crash: keep it when editing an issue. If the run itself fails (the build, or the fuzzer), an issue is opened too.

To run the same thing locally, for one minute: `pwsh eng/run-fuzz.ps1 -DurationMinutes 1`, then `pwsh eng/report-fuzz-findings.ps1 -DryRun` to print the issues instead of opening them.

## Adding a target

The assemblies named `Meziantou.FuzzTesting.*` are never instrumented: the hooks would call themselves. So `SelfFuzz.csproj` compiles the sources under test into its own assembly, with the internal types. To fuzz another file, add it to the `Compile` items, with the files it needs, and its class to `RegressionTests.cs`. The weekly run finds the new targets by itself.

The hooks under test record in their own table (`CmpLogTable`). A hook that isn't in the targets yet needs one line: `HookAssert.Same(name, method, hook)`. The name of a class that tests hooks must end with `HookTargets`, so the weekly run fuzzes it with `--no-cmplog`.

A bug of the fuzzer can hide itself here (an edge that is not instrumented, a crash that is not reported): this completes the tests, it doesn't replace them.
