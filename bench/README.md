# Fuzzing benchmark

Measures whether a change of the fuzzing strategies (mutations, scheduling, solver…) finds more code and more bugs, and compares several versions or options of the fuzzer on the same targets.

## Targets

[`benchmark.json`](benchmark.json) lists the targets of [`FuzzBench.Targets`](FuzzBench.Targets) (the name doesn't start with `Meziantou.FuzzTesting`, whose assemblies are never instrumented):

- **Coverage targets** (`LibraryTargets`): parsers of the .NET shared framework, of text formats (JSON, regular expressions, the expressions of `DataTable`, HTTP headers, mail addresses, type names) and binary formats (ASN.1, ECMA-335 metadata, ZIP, TAR), instrumented with `--include`. They don't use NuGet packages: a vulnerability published for a package would break the build of the repository (NU1903). The version of the parsers is the one of the installed .NET 10 runtime, so compare configurations run on the same machine, not the coverage of two machines. The score is the number of features (edges and hit counts) reached in a fixed number of executions. Exceptions are caught: a parser that throws on invalid input is not a bug here.
- **Bug targets** (`PlantedBugs`): a bug behind a condition that each strategy of the fuzzer is meant to solve: a magic string compared in pieces (`Version`), a sequence of keywords found in a hash table (`KeywordSequence`), conditions in several sections of a file (`Ini`), a property of a nested JSON object with a seed (`JsonProperty`), a checksum (`Checksum`), affine conditions on bytes (`AffineBytes`), two equations on two integers (`CoupledEquations`), a state machine whose progress is in an enum, not in the code that runs (`TransactionStateMachine`), equations on the characters of a key and a value split from a string (`KeyValueEquations`), equations on two numbers parsed from text with `int.TryParse` (`ParsedEquations`). The score is the number of executions to find the bug, at most the budget of the target.

A fixed number of executions, rather than a duration, makes the results independent of the load of the machine. The executions per second are reported, but they depend on the load.

## Running

```shell
dotnet build bench/Meziantou.FuzzTesting.Bench -c Release
dotnet bench/Meziantou.FuzzTesting.Bench/bin/Release/net10.0/Meziantou.FuzzTesting.Bench.dll run --config "main=git:origin/main" --config "branch=worktree"
```

Each `--config` is a name, a source and options:

| Source | Fuzzer |
| --- | --- |
| `worktree` | The CLI of this checkout, built when the benchmark starts (later changes of the checkout don't affect the runs) |
| `git:<ref>` | A commit, built in a temporary git worktree, cached in `bench/.builds/<sha>` |
| a path | A `dotnet-fuzz.dll` |

The options are added to `dotnet fuzz run` (e.g. `--concolic`), except `env:NAME=VALUE`, an environment variable of the runs. The first configuration is the baseline of the report.

Other options: `--seeds <n>` (runs per target and configuration, 5 by default: the results of one run vary a lot), `--parallel <n>` (a third of the cores by default: more runs at a time reduce the executions per second of each), `--filter <text>` (only some targets), `--scale <factor>` (`0.1` for a quick check), `--output <dir>`. The runs of the configurations are interleaved, so a change of the load affects all of them.

The results are in `bench/results/<date>` (not committed): `results.json`, `report.md`, and the corpus, crashes and log of each run. `bench report <results.json>...` prints the report of several results files, e.g. the same configurations run on two days.

## Reading the report

- The coverage table shows the median of the seeds, the range, and the ratio with the baseline. The summary gives the geometric mean of the ratios and counts the targets better or worse by more than 2 %: differences smaller than that are usually noise with 5 seeds.
- The bug table shows how many seeds found the bug and the median of the executions to find it (∞ when fewer than half the seeds found it). A target is found faster or slower when the median differs by 1.5× or more.

## In pull requests

The [Benchmark workflow](../.github/workflows/benchmark.yml) runs on the pull requests that change the engine, the agent, the instrumentation, the runtime or the benchmark: it compares the pull request with its base branch, with a tenth of the executions and 3 seeds, and writes the report in the summary of the run (and as an artifact). It never fails: on a shared runner the results vary too much to decide, they show what to measure with the full benchmark. It can also be run by hand (`workflow_dispatch`), with another base and scale.

## Experiment switches

To compare strategies without rebuilding, the engine reads these environment variables (pass them with `env:`). They are meant for the benchmark, not for users. The options of `dotnet fuzz run` are compared the same way: `--config "default=worktree" --config "literals=worktree --literals"`.

| Variable | Values |
| --- | --- |
| `MEZIANTOU_FUZZ_RARITY` | `sqrt` (default), `log`, `off`: the weight of the corpus entries that reach rare edges |
| `MEZIANTOU_FUZZ_CORPUS_UNIFORM` | The share of the choices of the corpus entries that ignores their weights (default `0`: always use the weights) |
| `MEZIANTOU_FUZZ_MUTATORS` | `uniform`: choose the mutators uniformly, instead of by their rate of success |
| `MEZIANTOU_FUZZ_MUTANT_I2S` | `off`: input-to-state only on the new corpus entries (not on the sampled mutants, nor the chained replacements) |
| `MEZIANTOU_FUZZ_MUTANT_I2S_TIME` | The share of the duration of the run given to input-to-state on the mutants and the chained replacements (default `0.15`; `1` for no limit) |
| `MEZIANTOU_FUZZ_SPLICE_I2S` | `off`: don't join the corpus entries with others for input-to-state, nor insert the values compared to a default value (`""`, `0`) |
| `MEZIANTOU_FUZZ_TEXT` | `off`: don't use the mutators of text inputs (`SpliceLines`, `EditLines`, `Tokens`) |
| `MEZIANTOU_FUZZ_UNICODE` | `off`: don't use the `Unicode` mutator (characters that text handling often gets wrong, inserted in the strings) |
| `MEZIANTOU_FUZZ_COUNTERS` | `off`: don't use the values of the counters (`int` locals incremented by one) as coverage (read by the agent) |

## Results

macOS, Apple Silicon, 5 seeds, the runs of all configurations interleaved, December 2026. Each change is measured against the version before it, or with its experiment switch.

These results were measured with the former coverage targets, parsers of NuGet packages (YamlDotNet, Tomlyn, Markdig, HtmlAgilityPack, Newtonsoft.Json, Acornima, NuGet.Versioning, Google.Protobuf, System.Formats.Cbor, MessagePack) and Asn1: their coverage can't be compared with the current targets. Check out c1598f5 to run them again.

| Change | Coverage (geometric mean) | Planted bugs |
| --- | --- | --- |
| Rare-edge scheduling (`sqrt`) | +3.1 % (better on 5 targets, worse on none) | No difference |
| Rare-edge scheduling (`log`) | Similar to `sqrt`, with more variance | No difference |
| Literal dictionary (`--literals`, off by default) | +0.2 % (JavaScript +5 %, HTML −2 %) | `Version` found about 2× slower |
| `--concolic` | −0.3 % (noise), 7 % fewer executions per second | `CoupledEquations` found on 5/5 seeds in ~2,000 executions (never without it) |
| Adaptive mutator scheduling | +5 % (against the same build with uniform choices: −1.0 % against `main`, +3.9 % with it) | No difference |
| Input-to-state on mutants, second replacement | No difference; 6 % fewer executions per second | `Checksum` found on 3/5 seeds (0/5 without it); `JsonProperty` in ~360 executions instead of ~160 |
| Concolic execution started when the coverage stalls | No difference | `CoupledEquations` found on 5/5 seeds after ~207,000 executions (never without `--concolic` before) |
| State transitions, text mutators, symbolic strings, faster batch triage (together) | +4.6 % (better on 6 targets, worse on none: TOML +16 %, JavaScript +13 %, Markdown +5 %, JSON +5 %); 12 % fewer executions per second, mostly from the longer inputs the text mutators build | 34/45 bugs found (22 before): `TransactionStateMachine` 5/5 in ~120,000 executions, `KeyValueEquations` 4/5 in ~220,000 (both never before), `Version` ~1.8× faster |
| Text mutators (`MEZIANTOU_FUZZ_TEXT=off` against the row above) | +4.4 % (TOML +17 %, JavaScript +15 %, JSON +8 %) | `TransactionStateMachine` ~3× faster, `Version` ~2× faster |
| State transitions without the 16 slots per variable | −14 % on Markdown, −19 % on JavaScript (a third of the executions per second left) | Same |
| Counters, 16 slots per value profile site, `int.Parse` in concolic execution, input-to-state chained 3 times, background corpus writes (together, 3 seeds, two runs for the bugs) | +1.4 % (better on 3 targets, worse on 1: JSON +6 %, Cbor +6 %, Markdown +3 %, Asn1 −2 %); executions per second unchanged | 50/60 bugs found (38 before): `ParsedEquations` 3/3 in ~208,000 executions (never before), `Checksum` 5/6 (1/6), `KeywordSequence` 4/6 (1/6), `Ini` 2/6 (0/6) |
| Counters (`MEZIANTOU_FUZZ_COUNTERS=off` against the row above) | +0.5 % (JSON +8 %, HTML +3 %, JavaScript −2 %, Protobuf −2.5 %); 10 % fewer executions per second | `KeywordSequence` 2/3 (0/3 without them) |
| Value profile with 16 slots per site (`--value-profile`, off by default) | −3.8 % (−7.3 % before the slots) | `KeywordSequence` 1/3, like without it |
| Input-to-state on mutants and chained replacements limited to 15 % of the time (`MEZIANTOU_FUZZ_MUTANT_I2S_TIME`) | +0.6 % (JSON +5 %, MessagePack +4 %, Protobuf −3 %); on the `semver-parse` target of Meziantou.Framework, 37 % more executions in 45 s (input-to-state at 7 % of them instead of 25 %) and +2.5 % features | 25/30 for both. In time (90 s, 3 seeds), all found as fast or faster: `Checksum` in 10 s at most (38 s without the limit), `KeywordSequence` in 3 s at most. A limit of 5 % of the executions instead lost `Checksum` (0/3) and `KeywordSequence` (1/3) |
| Concolic execution started when no new edge was found for as long as it took to find the last one (20,000 to 200,000 executions), or at a quarter of `--max-time`, with 10 % of the time | +0.3 % (YAML +3 %, TOML +2 %, JSON −3 %); on 3 targets of Meziantou.Framework (45 s), it starts at 11 s, solves no branch, and costs 5 to 10 % of the executions (same edges) | 27/30 (26 before). `CoupledEquations`, `KeyValueEquations` and `ParsedEquations` in ~22,000 executions instead of ~210,000; `Checksum` 3/3 (2/3) |
| Text corpus entries joined for input-to-state, and the values compared to a default value inserted (`MEZIANTOU_FUZZ_SPLICE_I2S`); concolic execution through spans, decoded strings and `char` predicates, skipping the outcomes the fuzzer covered (together, 3 seeds) | +0.1 % (Cbor +9 %, JSON −4 %, TOML −3 %: JSON was +4 % and +5 % in two earlier runs, within the spread of the seeds); executions per second unchanged | 30/30 (28 before): `Ini` 3/3 (1/3), 11/12 on 12 seeds in ~6,800 to 330,000 executions (about 1/12 without the joins). On Meziantou.Framework (45 s), concolic execution targets ~260 branches of `semver-parse` and solves ~45 (none before), but their outcomes are already covered: no new input |
| The size and the duration of the corpus entries no longer change their weights (they were preferred small and fast, up to 16×), run with the build before on a loaded machine | +4.7 % (better on 7 targets, worse on 1: TOML +11 %, Cbor +13 %, JSON +9 %, HTML +9 %, JavaScript +7 %, Asn1 −4.6 %); executions per second −4 % | 47/50 for both; `Version` ~2.2× slower (3.3k to 32k), `Checksum` ~2.8× faster. On Meziantou.Framework (9 bugs, 4 seeds, 600 s): 21/36 instead of 19/36, with 33 % fewer executions per second |
| Half of the corpus entries chosen uniformly (`MEZIANTOU_FUZZ_CORPUS_UNIFORM=0.5`, against `0`; macOS under load) | −0.3 % (noise: every target within ±3 %) | 50/50 found (49/50 without it); `Checksum` in ~6,500 executions instead of ~375,000, `KeywordSequence` ~5× faster, `TransactionStateMachine` ~2× faster. With `0.2`: +0.9 %, but 46/50 found. Not the default: on the fuzz targets of Meziantou.Framework (9 bugs, 4 seeds, 10 minutes), 20/36 bugs found instead of 23/36 and 28 % fewer executions per second |
| String edge cases: input-to-state replaces a character with its UTF-8 bytes (`c == 'é'`), unpaired surrogates of the literals and string comparisons encoded like `LosslessUtf8Encoding`, the `Unicode` mutator, multi-byte characters as variables in concolic execution (macOS under load) | −0.3 % (noise: every target within ±3 %); `MEZIANTOU_FUZZ_UNICODE=off` −0.6 % | 48/50 (49/50 before); `KeyValueEquations` 20/20 on 20 seeds for both. Inside `TypedField`, the insertions slowed `TransactionStateMachine` ~4.5×: a mutator of their own, the scheduling stops choosing them. Before the concolic change, the characters written by input-to-state (`¨` for `key[0] + value[0] == 168`) left `KeyValueEquations` stuck on 2/5 seeds. On 15 small string targets (NUL, U+FEFF, `é` and `€` compared as `char`, unpaired surrogates, a literal with one), the 6 not found in 30M executions before are found in at most 9k |

`KeywordSequence` and `Ini` are not found on every seed in 2,000,000 executions. In `KeywordSequence`, the progress through the keywords is in an `int` counter: the counters make each step new coverage, but the search for the next keyword in a hash table still takes hundreds of thousands of executions. In `Ini`, the last condition combines values of three settings in two sections: the joins of corpus entries find it on most seeds, not all. `KeywordSequence` is left as a goal.

[SharpFuzz comparison](sharpfuzz/README.md): the planted bugs with SharpFuzz and libFuzzer, in a Linux container.
