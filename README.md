# Meziantou.FuzzTesting

Coverage-guided fuzzing for .NET.

- Write fuzz targets as `[FuzzTarget]` methods with a typed input API.
- The code under test runs out of process, so crashes, stack overflows, out-of-memory and hangs don't stop the fuzzer.
- Coverage comes from IL rewriting (Mono.Cecil).
- libFuzzer-style mutations, comparison dictionaries and input-to-state substitution.
- Z3 solves branch conditions that mutation can't reach.

Work in progress — see the [roadmap](https://github.com/meziantou/Meziantou.FuzzTesting/issues/16).

## Build

```shell
dotnet build
dotnet test
```
