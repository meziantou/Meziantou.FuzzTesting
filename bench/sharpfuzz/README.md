# Comparison with SharpFuzz

The targets of the [benchmark](../README.md), fuzzed by [SharpFuzz](https://github.com/Metalnem/sharpfuzz) 2.3.0 with libFuzzer ([libfuzzer-dotnet](https://github.com/Metalnem/libfuzzer-dotnet)) and by `dotnet fuzz`, with the same budgets of executions, in the same Linux container.

## Running

libfuzzer-dotnet runs on Linux and Windows, so the comparison runs in a container (`mcr.microsoft.com/dotnet/sdk:10.0`, with clang to build libfuzzer-dotnet and the `sharpfuzz` tool):

```shell
dotnet build bench/FuzzBench.Targets -c Release -o bench/sharpfuzz/targets
dotnet publish src/Meziantou.FuzzTesting.Cli -c Release -f net10.0 -o bench/sharpfuzz/cli
docker build -t sharpfuzz-cmp bench/sharpfuzz
docker run --rm -v "$PWD/bench/sharpfuzz:/work" sharpfuzz-cmp /work/compare.sh 5 5   # seeds, runs at a time
python3 bench/sharpfuzz/summarize.py
```

[`compare.sh`](compare.sh) publishes the [harness](Harness/Program.cs) (it calls the same target methods, from the same build) and instruments the targets and the parsers with `sharpfuzz`. Then it runs each target with both fuzzers: `libfuzzer-dotnet -runs=N -seed=S` (with the seed file of [`seeds`](seeds) for `JsonProperty`, the value of its `[FuzzSeed]`), and `dotnet fuzz run --runs N --seed S`. The coverage of both corpora is measured the same way, with `dotnet fuzz coverage` (blocks of the parser). For the planted bugs, the harness prints the number of executions when the target throws: libFuzzer only prints it every power of two.

## Results

Linux arm64 container (Docker on Apple Silicon, 15 CPUs), 5 seeds, 5 runs at a time, December 2026.

Blocks of the parser covered by the corpus after 300,000 executions (median, min–max), and the duration of the run:

| Target | SharpFuzz | dotnet fuzz | Ratio |
| --- | ---: | ---: | ---: |
| Html (HtmlAgilityPack) | 700 / 3,639 (658–720), 25 s | 782 / 3,639 (779–788), 12 s | 1.12× |
| JavaScript (Acornima) | 2,831 / 9,212 (2,783–2,904), 34 s | 3,790 / 9,212 (3,728–3,912), 16 s | 1.34× |
| Json (Newtonsoft.Json) | 964 / 18,224 (848–992), 25 s | 1,135 / 18,224 (1,052–1,202), 9 s | 1.18× |
| Markdown (Markdig) | 4,927 / 10,102 (4,802–4,961), 46 s | 5,346 / 10,102 (5,294–5,399), 27 s | 1.09× |
| NuGetVersionRange (NuGet.Versioning) | 510 / 1,595 (491–529), 19 s | 540 / 1,595 (536–541), 4 s | 1.06× |
| Toml (Tomlyn) | 1,278 / 8,328 (1,233–1,292), 31 s | 1,416 / 8,328 (1,406–1,465), 13 s | 1.11× |
| Yaml (YamlDotNet) | 1,440 / 6,570 (1,418–1,450), 30 s | 1,499 / 6,570 (1,464–1,513), 14 s | 1.04× |

Planted bugs: seeds that found the bug in 2,000,000 executions, and executions to find it (median):

| Target | SharpFuzz | dotnet fuzz |
| --- | ---: | ---: |
| Version (a version string compared in pieces) | 0/5 | 5/5, 136k |
| JsonProperty (a property of a nested JSON object, with a seed) | 0/5 | 5/5, 162 |
| AffineBytes (affine conditions on bytes) | 5/5, 82k | 5/5, 7,706 |
| Checksum | 0/5 | 1/5 |
| KeywordSequence, Ini | 0/5 | 0/5 |
| CoupledEquations (two equations on two integers) | 0/5 | 0/5 (5/5 in ~2,000 executions with `--concolic`) |

- **Coverage**: `dotnet fuzz` covers more blocks on every parser, from 4 % (YAML) to 34 % (JavaScript), with less variance between seeds, in the same number of executions.
- **Bugs**: the conditions on strings and values compared by the code (`Version`, `JsonProperty`) are found by `dotnet fuzz` thanks to the comparison hooks (the operands of `string.Equals`, `==`, `switch`… become dictionary words and input-to-state replacements). SharpFuzz only instruments the edges: libFuzzer doesn't see the comparisons of .NET code, so it has to guess the values byte by byte.
- **Speed**: `dotnet fuzz` runs the small targets about 20 times faster (400,000 to 700,000 executions per second for `Version` and `Checksum`, against 20,000 for SharpFuzz), because the inputs run in batches in the agent, which only reports the interesting ones. On the parsers, the runs are 2 to 4 times shorter, including the instrumentation (cached after the first run).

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
