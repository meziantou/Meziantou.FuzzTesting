# Comparison with SharpFuzz

The planted bugs of the [benchmark](../README.md), fuzzed by [SharpFuzz](https://github.com/Metalnem/sharpfuzz) 2.3.0 with libFuzzer ([libfuzzer-dotnet](https://github.com/Metalnem/libfuzzer-dotnet)) and by `dotnet fuzz`, with the same budgets of executions, in the same Linux container.

## Running

libfuzzer-dotnet runs on Linux and Windows, so the comparison runs in a container (`mcr.microsoft.com/dotnet/sdk:10.0`, with clang to build libfuzzer-dotnet and the `sharpfuzz` tool):

```shell
dotnet build bench/FuzzBench.Targets -c Release -o bench/sharpfuzz/targets
dotnet publish src/Meziantou.FuzzTesting.Cli -c Release -f net10.0 -o bench/sharpfuzz/cli
docker build -t sharpfuzz-cmp bench/sharpfuzz
docker run --rm -v "$PWD/bench/sharpfuzz:/work" sharpfuzz-cmp /work/compare.sh 5 5   # seeds, runs at a time
python3 bench/sharpfuzz/summarize.py
```

[`compare.sh`](compare.sh) publishes the [harness](Harness/Program.cs) (it calls the same target methods, from the same build) and instruments the targets with `sharpfuzz`. Then it runs each target with both fuzzers: `libfuzzer-dotnet -runs=N -seed=S` (with the seed file of [`seeds`](seeds) for `JsonProperty`, the value of its `[FuzzSeed]`), and `dotnet fuzz run --runs N --seed S`. The harness prints the number of executions when the target throws: libFuzzer only prints it every power of two.

The coverage targets of the benchmark are not compared anymore: their parsers are now those of the shared framework, and SharpFuzz instruments the assemblies of the output folder, where the framework isn't. The coverage below was measured when they were NuGet packages: check out c1598f5 to run it again.

## Results

Linux arm64 container (Docker on Apple Silicon, 15 CPUs), 5 seeds, 5 runs at a time, December 2026.

Blocks of the parser covered by the corpus after 300,000 executions (median, min–max), measured with `dotnet fuzz coverage` for both fuzzers, and the duration of the run (`dotnet fuzz` 9cdd9ae, with the former coverage targets):

| Target | SharpFuzz | dotnet fuzz | Ratio |
| --- | ---: | ---: | ---: |
| Html (HtmlAgilityPack) | 700 / 3,639 (696–711), 30 s | 790 / 3,639 (788–790), 9 s | 1.13× |
| JavaScript (Acornima) | 2,896 / 9,212 (2,795–2,966), 32 s | 3,577 / 9,212 (3,516–3,679), 11 s | 1.24× |
| Json (Newtonsoft.Json) | 896 / 18,224 (866–987), 27 s | 1,212 / 18,224 (1,140–1,217), 7 s | 1.35× |
| Markdown (Markdig) | 4,902 / 10,102 (4,677–5,035), 102 s | 5,392 / 10,102 (5,295–5,432), 41 s | 1.10× |
| NuGetVersionRange (NuGet.Versioning) | 512 / 1,595 (503–529), 19 s | 541 / 1,595 (539–541), 4 s | 1.06× |
| Toml (Tomlyn) | 1,266 / 8,328 (1,220–1,317), 62 s | 1,411 / 8,328 (1,388–1,464), 20 s | 1.11× |
| Yaml (YamlDotNet) | 1,448 / 6,570 (1,420–1,453), 84 s | 1,488 / 6,570 (1,480–1,511), 27 s | 1.03× |

Planted bugs: seeds that found the bug in 2,000,000 executions, and executions to find it (median):

| Target | SharpFuzz | dotnet fuzz |
| --- | ---: | ---: |
| Version (a version string compared in pieces) | 0/5 | 5/5, 26k |
| KeywordSequence (keywords found in a hash table, progress in an `int`) | 0/5 | 5/5, 418k |
| TransactionStateMachine (progress in an enum) | 0/5 | 5/5, 178k |
| JsonProperty (a property of a nested JSON object, with a seed) | 0/5 | 5/5, 330 |
| Checksum | 0/5 | 5/5, 5,634 |
| AffineBytes (affine conditions on bytes) | 5/5, 82k | 5/5, 5,588 |
| CoupledEquations (two equations on two integers) | 0/5 | 5/5, 207k |
| KeyValueEquations (equations on characters of a split string) | 0/5 | 5/5, 214k |
| ParsedEquations (equations on numbers parsed with `int.TryParse`) | 0/5 | 5/5, 208k |
| Ini (values of two sections) | 0/5 | 0/5 |

- **Coverage**: `dotnet fuzz` covers more blocks on every parser, from 3 % (YAML) to 35 % (JSON), with less variance between seeds, in the same number of executions.
- **Bugs**: the conditions on strings and values compared by the code (`Version`, `JsonProperty`, `Checksum`) are found by `dotnet fuzz` thanks to the comparison hooks (the operands of `string.Equals`, `==`, `switch`… become dictionary words and input-to-state replacements); the progress kept in an enum or a counter (`TransactionStateMachine`, `KeywordSequence`) is coverage too; the equations (`CoupledEquations`, `KeyValueEquations`, `ParsedEquations`) are solved by concolic execution, which starts by itself when the coverage stalls (after ~200,000 executions here). SharpFuzz only instruments the edges: libFuzzer doesn't see the comparisons of .NET code, so it has to guess the values byte by byte.
- **A real bug**: on one seed of the YAML target, `dotnet fuzz` found a stack overflow in YamlDotNet 18.1.0: a 14-byte document whose mapping contains itself through an alias (`&\` … `*\ :`) makes `YamlMappingNode.GetHashCode` recurse. SharpFuzz didn't find it.
- **Speed**: over a full run of a small target, `dotnet fuzz` runs 15 to 40 times more executions per second (`Ini`: 400,000 against 11,000; `KeywordSequence`: 270,000 against 19,000), because the inputs run in batches in the agent, which only reports the interesting ones. On the parsers, the runs are 2.5 to 5 times shorter, including the instrumentation (cached after the first run).

## Usability

| | SharpFuzz | `dotnet fuzz` |
| --- | --- | --- |
| Harness | A console application per target (or a switch on the arguments), calling `Fuzzer.LibFuzzer.Run` | A static method with `[FuzzTarget]` in a project; several targets per project |
| Instrumentation | `sharpfuzz <dll>` on each assembly of the output folder, again after each build; the assembly is rewritten in place | Automatic, of the project and of the assemblies of `--include`, cached |
| Fuzzing engine | libFuzzer (libfuzzer-dotnet, built with clang) or AFL; Linux and Windows | Included; Windows, Linux and macOS |
| Input | Bytes | Bytes, `FuzzInput`, or typed parameters (`string`, `int`, `byte[]`…) with a structure-aware mutation |
| Exceptions | Every unhandled exception is a crash: the harness catches the expected ones | `IgnoredExceptions` on the attribute |
| Crashes | libFuzzer writes the input that crashed, but in this container libfuzzer-dotnet itself stopped with a trap (exit code 133) when the .NET process threw, and no crash input was written | The input, the exception and the stack in `crashes/`, deduplicated by stack; `repro`, `minimize`, `promote` |
| Regression tests | To write | `[FuzzRegressionTheory]` runs the seeds, the corpus and the promoted crashes as xUnit tests |
| Coverage report | No | `dotnet fuzz coverage` |
| Hangs, stack overflow, out of memory | libFuzzer options (`-timeout`, `-rss_limit_mb`) | Timeout, memory limits and the crash of the agent are detected and reported; `dotnet fuzz selftest` checks them on the machine |

SharpFuzz has advantages: it is mature, works with AFL and libFuzzer (and their ecosystem: OSS-Fuzz, ClusterFuzz), and its instrumentation is simple and fast at run time.
