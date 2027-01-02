# Race detector

The native library that finds data races in .NET programs. It is a CLR profiler written in Rust, without any dependency. What it must do is in [race-detector-spec.md](../../docs/race-detector-spec.md), and how it works is in [race-detector-prototype.md](../../docs/race-detector-prototype.md).

`dotnet fuzz race` uses it: see [the command-line reference](../../docs/cli.md#race).

## Build and test

Only this folder needs [Rust](https://rustup.rs). `cargo` downloads the version of `rust-toolchain.toml` if it is missing.

```shell
cd src/race-detector
cargo build --release
cargo test
cargo clippy --all-targets
cargo fmt --check
```

The tests in C# use the library of `target/release`, or the one of `MEZIANTOU_RACE_TEST_LIBRARY`. Without it, they are skipped, except on CI.

```shell
dotnet test --project tests/Meziantou.FuzzTesting.RaceDetector.Tests -c Release
```

For Linux, glibc and musl, with Docker, from any system:

```shell
dotnet build tests/Meziantou.FuzzTesting.RaceDetector.Tests -c Release
sh src/race-detector/test-linux.sh musl src/race-detector/target/musl
```

## Run a program with it

| Variable | |
|---|---|
| `CORECLR_ENABLE_PROFILING` | `1` |
| `CORECLR_PROFILER` | `{65CDE301-BC68-4514-BE29-81B5C6FCAED4}` |
| `CORECLR_PROFILER_PATH_ARM64` or `CORECLR_PROFILER_PATH_64` | The path of the library |
| `MEZIANTOU_RACE_LOG` | The file that receives the reports, one JSON object per line. With an existing folder, each process creates its own file in it |
| `MEZIANTOU_RACE_MODE` | `race` (default), or `probe`: only check that the detector works |
| `MEZIANTOU_RACE_INCLUDE`, `MEZIANTOU_RACE_EXCLUDE` | The assemblies to check in addition to the code of the user, and those not to check: patterns separated by semicolons |
| `MEZIANTOU_RACE_DEADLOCKS` | `0` only looks for races |
| `MEZIANTOU_RACE_MEMORY` | The memory that the detector can use, in megabytes (1024 by default) |
| `MEZIANTOU_RACE_DELAY` | `1` makes the threads wait for a short random time around their synchronization, to find more races |
| `MEZIANTOU_RACE_SEED` | The number that decides the delays. It is in each report |
| `MEZIANTOU_RACE_TRACE` | `1` also writes each order between threads, with the two methods that made it, and each delay |
| `MEZIANTOU_RACE_SYNC`, `MEZIANTOU_RACE_GC` | `all` and `forget` turn off parts of the detector, to measure what they bring |

The log starts with `ready` and finishes with `end`. Without `ready`, the detector was not active. Without `end`, the process was killed. `error` and `skipped` say what was not checked.

A race is written once, with a number (`report`). Then, `again` gives the other inputs that showed it, and `count` how many times it was seen: at each power of two, and at the end. The inputs are known when the program calls `RaceDetectorProbe.StartInput(long)`, as the fuzzing agent does.

## Packages

`Meziantou.FuzzTesting.Engine` and the tool contain the library of the eight platforms, in `race-detector/<platform>`. The workflow [race-detector.yml](../../.github/workflows/race-detector.yml) builds them for each pull request and for each release, and `dotnet pack` takes them from the folder given in `RaceDetectorLibraries`. It fails when one of them is missing. A project that references the engine only gets the library of its `RuntimeIdentifier`, or of the machine that builds it.

Without this property, the engine uses the library of `target/release`, if it was built before the solution. `MEZIANTOU_RACE_LIBRARY` gives the path of another one.

## Structure

| | |
|---|---|
| `src/core` | The order of the threads, the history of the memory and the stacks. Doesn't depend on .NET |
| `src/il` | Reads and writes the body of methods |
| `src/clr` | The interfaces of the runtime |
| `src/rewriter` | What is added to the methods, and the methods of .NET whose meaning is known (`runtime.rs`) |
| `src/detector.rs`, `src/hooks.rs`, `src/profiler.rs` | What happens when the program and the runtime call the detector |
