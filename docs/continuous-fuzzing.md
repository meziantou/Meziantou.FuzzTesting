# Continuous fuzzing with GitHub Actions

Fuzzing finds more bugs the longer it runs, but a CI job is short. Run the fuzzer for a fixed time on a schedule (for example 1 hour every night) and keep the corpus between the runs: each run starts from the inputs found by the previous ones instead of starting from scratch.

## How a run resumes

The progress of the fuzzer is its corpus: the inputs that reached new code. `dotnet fuzz run` loads the inputs of the corpus directory at startup, runs them to rebuild the coverage, and adds the new interesting inputs to the same directory. It also saves what it learned besides the corpus in `fuzzer-state.json`, in its output directory, and the next run starts from it: the current maximum length of the inputs (`lim`), the operands of the recent comparisons and the dictionary words that found new coverage. So resuming a session is only a matter of restoring the corpus directory and the state before the run and saving them after:

1. Download the corpus and the state saved by the previous run (a workflow artifact).
2. Fuzz for a fixed time with `--max-time`, with this corpus and state in the output directory.
3. Minimize the corpus with `cmin`, so it doesn't grow forever, and upload it with the state as an artifact for the next run, even when a crash was found.

The seed inputs of the project (`Corpus/<Type.Method>/`, `Regressions/<Type.Method>/` and the seeds defined in code) are always loaded too: they come from the repository, not from the artifact.

The state matters most for the length: without it, `lim` restarts at the size of the largest corpus input, often much shorter than the limit reached before (`cmin` and the smaller inputs with the same coverage remove the large ones), and it takes minutes to grow back on a slow target. What is not kept between runs: the statistics, the number of times each corpus entry was chosen and the inputs it found (for its weight), the success rates of the mutators and the random seed. They are rebuilt quickly from the corpus.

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
      - uses: actions/checkout@v7

      - uses: actions/setup-dotnet@v6
        with:
          dotnet-version: 10.0.x

      - name: Restore the dotnet fuzz tool
        run: dotnet tool restore

      # The most recent corpus and state of this target uploaded by a run of the default branch.
      # The first run finds nothing and starts from the seeds of the project.
      - name: Download the corpus of the previous run
        env:
          GH_TOKEN: ${{ github.token }}
        run: |
          mkdir -p "$FUZZ_OUTPUT"
          id=$(gh api "repos/$GITHUB_REPOSITORY/actions/artifacts?name=$ARTIFACT_NAME&per_page=100" \
            --jq '[.artifacts[] | select(.expired == false and .workflow_run.head_branch == "${{ github.event.repository.default_branch }}")] | sort_by(.created_at) | last | .id // empty')
          if [ -z "$id" ]; then
            echo "No previous corpus: starting from the seeds"
            exit 0
          fi
          gh api "repos/$GITHUB_REPOSITORY/actions/artifacts/$id/zip" > previous.zip
          unzip -q previous.zip -d previous
          rm previous.zip
          if [ -d previous/corpus ]; then
            # corpus/ and fuzzer-state.json (the maximum length and the dictionaries of the fuzzer)
            mv previous/* "$FUZZ_OUTPUT/"
          else
            # An artifact of an older version of this workflow: the inputs only
            mv previous "$FUZZ_OUTPUT/corpus"
          fi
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
      # If cmin fails, save the corpus as is. The state of the fuzzer goes with it.
      - name: Minimize the corpus
        if: ${{ !cancelled() }}
        run: |
          mkdir -p "$FUZZ_OUTPUT/next"
          dotnet fuzz cmin --project "$FUZZ_PROJECT" --target "${{ matrix.target }}" --no-build \
            "$FUZZ_OUTPUT/corpus" -o "$FUZZ_OUTPUT/next/corpus" \
            || { rm -rf "$FUZZ_OUTPUT/next/corpus"; cp -r "$FUZZ_OUTPUT/corpus" "$FUZZ_OUTPUT/next/corpus"; }
          if [ -f "$FUZZ_OUTPUT/fuzzer-state.json" ]; then cp "$FUZZ_OUTPUT/fuzzer-state.json" "$FUZZ_OUTPUT/next/"; fi

      # Saved even when the fuzzer found a crash (the job fails), so the next run doesn't lose the progress
      - name: Upload the corpus
        if: ${{ !cancelled() }}
        uses: actions/upload-artifact@v7
        with:
          name: ${{ env.ARTIFACT_NAME }}
          path: ${{ env.FUZZ_OUTPUT }}/next/
          retention-days: 30
          include-hidden-files: false

      - name: Upload the crashes
        if: failure()
        uses: actions/upload-artifact@v7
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
- **Parallel workers**: `--jobs 0` starts one worker per core of the runner (4 on `ubuntu-latest`, more on larger runners). The workers share the corpus directory. `cmin` uses one agent per core by default.
- **Time budget**: `--max-time` is the fuzzing time only. The build, the instrumentation, the loading of the corpus and `cmin` come on top of it: keep `timeout-minutes` above `--max-time`.
- **Corpus as seeds of the repository**: from time to time, you can copy the inputs of the artifact into `Corpus/<Type.Method>/` and commit them, so they are also run as xUnit test cases by `Meziantou.FuzzTesting.Xunit` and survive the expiration of the artifacts. Run `dotnet fuzz cmin` first to keep only the useful inputs.
