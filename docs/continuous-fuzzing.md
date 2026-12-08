# Continuous fuzzing with GitHub Actions

Fuzzing finds more bugs the longer it runs, but a CI job is short. Run the fuzzer for a fixed time on a schedule (for example 1 hour every night) and keep the corpus between the runs: each run starts from the inputs found by the previous ones instead of starting from scratch.

## How a run resumes

The progress of the fuzzer is its corpus: the inputs that reached new code. `dotnet fuzz run` loads the inputs of the corpus directory at startup, runs them to rebuild the coverage, and adds the new interesting inputs to the same directory. So resuming a session is only a matter of restoring the corpus directory before the run and saving it after:

1. Download the corpus saved by the previous run (a workflow artifact).
2. Fuzz for a fixed time with `--max-time`, using this directory as `--corpus`.
3. Minimize the corpus with `cmin`, so it doesn't grow forever, and upload it as an artifact for the next run, even when a crash was found.

The seed inputs of the project (`Corpus/<Type.Method>/`, `Regressions/<Type.Method>/` and the `[FuzzSeed]` values) are always loaded too: they come from the repository, not from the artifact.

What is not kept between runs: the dictionaries learned from the comparisons, the current maximum length (`lim` restarts at the size of the largest input of the corpus), the statistics and the random seed. They are rebuilt quickly from the corpus.

## Workflow

`.github/workflows/fuzz.yml`:

```yaml
name: Fuzz

on:
  schedule:
    - cron: '0 2 * * *'   # every night at 02:00 UTC
  workflow_dispatch:

permissions:
  contents: read
  actions: read           # to find and download the artifacts of the previous runs

# Don't run two sessions at the same time: they would start from the same corpus and one would lose its progress
concurrency:
  group: ${{ github.workflow }}
  cancel-in-progress: false

env:
  DOTNET_NOLOGO: true
  DOTNET_CLI_TELEMETRY_OPTOUT: true
  FUZZ_PROJECT: tests/MyLib.Fuzzing   # the project containing the fuzz targets

jobs:
  fuzz:
    name: Fuzz ${{ matrix.target }}
    runs-on: ubuntu-latest
    timeout-minutes: 80
    strategy:
      fail-fast: false
      matrix:
        target:                        # Type.Method of each fuzz target
          - ParserFuzzTargets.ParseHeader
          - ParserFuzzTargets.ParseDocument
    env:
      ARTIFACT_NAME: fuzz-corpus-${{ matrix.target }}
      FUZZ_OUTPUT: fuzz-output/${{ matrix.target }}
    steps:
      - uses: actions/checkout@v4

      - uses: actions/setup-dotnet@v4
        with:
          dotnet-version: 10.0.x

      - name: Restore the dotnet fuzz tool
        run: dotnet tool restore

      # The most recent corpus of this target uploaded by a run of the default branch.
      # The first run finds nothing and starts from the seeds of the project.
      - name: Download the corpus of the previous run
        env:
          GH_TOKEN: ${{ github.token }}
        run: |
          mkdir -p "$FUZZ_OUTPUT/corpus"
          id=$(gh api "repos/$GITHUB_REPOSITORY/actions/artifacts?name=$ARTIFACT_NAME&per_page=100" \
            --jq '[.artifacts[] | select(.expired == false and .workflow_run.head_branch == "${{ github.event.repository.default_branch }}")] | sort_by(.created_at) | last | .id // empty')
          if [ -z "$id" ]; then
            echo "No previous corpus: starting from the seeds"
            exit 0
          fi
          gh api "repos/$GITHUB_REPOSITORY/actions/artifacts/$id/zip" > corpus.zip
          unzip -q corpus.zip -d "$FUZZ_OUTPUT/corpus"
          rm corpus.zip
          echo "Restored $(ls "$FUZZ_OUTPUT/corpus" | wc -l) input(s) from artifact $id"

      - name: Fuzz
        run: >
          dotnet fuzz run
          --project "$FUZZ_PROJECT"
          --target "${{ matrix.target }}"
          --output "$FUZZ_OUTPUT"
          --max-time 60m
          --jobs 0
          --keep-going
          --ignore-known-crashes

      # Keep only the inputs needed for the coverage, so the corpus (and the startup of the next run) stays small.
      # If cmin fails, save the corpus as is.
      - name: Minimize the corpus
        if: ${{ !cancelled() }}
        run: |
          dotnet fuzz cmin --project "$FUZZ_PROJECT" --target "${{ matrix.target }}" --no-build \
            "$FUZZ_OUTPUT/corpus" -o "$FUZZ_OUTPUT/corpus-min" \
            || { rm -rf "$FUZZ_OUTPUT/corpus-min"; cp -r "$FUZZ_OUTPUT/corpus" "$FUZZ_OUTPUT/corpus-min"; }

      # Saved even when the fuzzer found a crash (the job fails), so the next run doesn't lose the progress
      - name: Upload the corpus
        if: ${{ !cancelled() }}
        uses: actions/upload-artifact@v4
        with:
          name: ${{ env.ARTIFACT_NAME }}
          path: ${{ env.FUZZ_OUTPUT }}/corpus-min/
          retention-days: 30
          include-hidden-files: false

      - name: Upload the crashes
        if: failure()
        uses: actions/upload-artifact@v4
        with:
          name: fuzz-crashes-${{ matrix.target }}
          path: ${{ env.FUZZ_OUTPUT }}/crashes/
          if-no-files-found: ignore
```

This assumes the repository has a tool manifest with `Meziantou.FuzzTesting.Tool` (`dotnet new tool-manifest` and `dotnet tool install Meziantou.FuzzTesting.Tool`). Replace `FUZZ_PROJECT` and the targets of the matrix with yours.

### Notes

- **Exit code**: `dotnet fuzz run` exits with 1 when it finds a crash, so the job fails and GitHub notifies you. With `--keep-going`, the run continues for the whole hour and saves every unique crash, instead of stopping at the first one. Without it, a known crash that is not fixed yet would end every nightly run after a few seconds (except a crash promoted to `Regressions/`: it never stops the run). With `--ignore-known-crashes`, a crash promoted to `Regressions/` but not fixed yet (or fixed on another branch) doesn't fail the job every night: the run exits with 0 when its only crashes are these known ones, and with 1 on a new crash. Their inputs are not copied to the crash directory, so the `fuzz-crashes-<Type.Method>` artifact only has the new crashes. The `Regressions/` inputs are still checked by your tests (`dotnet fuzz repro --dir`, or the [xUnit integration](writing-fuzz-targets.md#running-the-inputs-as-unit-tests)).
- **Crashes**: download the `fuzz-crashes-<Type.Method>` artifact, then reproduce and fix the crash locally with `dotnet fuzz repro`, `dotnet fuzz minimize` and `dotnet fuzz promote` (see [Command-line reference](cli.md)). Promoted crashes are committed in `Regressions/<Type.Method>/` and become seeds of the next runs.
- **Branches**: the corpus is only taken from runs of the default branch. Scheduled workflows always run on the default branch; a manual run on another branch uploads a corpus but doesn't overwrite the one used by the nightly runs.
- **Retention**: each run uploads a new artifact, so `retention-days` only needs to cover the time between two runs (plus some margin for the nights the workflow doesn't run). If every artifact expired, the next run starts again from the seeds of the project.
- **Parallel workers**: `--jobs 0` starts one worker per core of the runner (4 on `ubuntu-latest`, more on larger runners). The workers share the corpus directory.
- **Time budget**: `--max-time` is the fuzzing time only. The build, the instrumentation, the loading of the corpus and `cmin` come on top of it: keep `timeout-minutes` above `--max-time`.
- **Corpus as seeds of the repository**: from time to time, you can copy the inputs of the artifact into `Corpus/<Type.Method>/` and commit them, so they are also run as xUnit test cases by `Meziantou.FuzzTesting.Xunit` and survive the expiration of the artifacts. Run `dotnet fuzz cmin` first to keep only the useful inputs.
