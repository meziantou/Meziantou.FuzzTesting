# Fix session brief (template)

Fill in the `<...>` parts and send the result as the prompt of the fix session. Remove the lines that don't apply.

---

**Fix a crash found by the fuzzer in `<repository>`**

The fuzzer (`dotnet fuzz`, Meziantou.FuzzTesting) found this crash while fuzzing `<Type.Method>` of the project `<project path, relative to the repository>`:

- Kind: `<kind>`, hash `<hash>` (`<n>` related crash(es) with the same root cause: `<other hashes>`)
- Exception: `<type>`: `<message>`
- Frames:
  ```
  <Frames section of the .txt report>
  ```
- Input: the file `<absolute path of the crash file in the orchestrator's checkout>`. If you can't read it, write it from base64: `<Input (base64)>` (for example `echo '<base64>' | base64 -d > crash.bin`).
- Classification: `<library bug | harness bug | limit>` — `<one line on why>`.

You work in your own worktree and branch: `.fuzz/` (corpus, crashes) is not in git, so use the input above. Run `dotnet tool restore` first.

Steps:

1. Reproduce: `dotnet fuzz repro -p <project> -t <Type.Method> <input>`. It must print the same kind and hash. If it doesn't reproduce, say so and stop: report what `repro` printed.
2. Shrink it for reading: `dotnet fuzz minimize -p <project> -t <Type.Method> <input> -o <scratch>/min.bin`, and look at the bytes.
3. Find the root cause in the code under test (or in the fuzz target, for a harness bug). Fix it there. Not acceptable as a fix:
   - catching the exception in the fuzz target, or adding it to `IgnoredExceptions`, unless the public API documents this exception for invalid input (then catch it in the target narrowly, and say why in your report);
   - raising `--timeout`, `--memory-limit`, lowering `MaxLength`, or deleting the target.
   For a timeout/oom/large-alloc/stack overflow: fix the complexity, the unbounded recursion or allocation; if the input really is too big to handle, add an explicit, documented limit that fails with the API's normal error.
4. Check: `dotnet fuzz repro` on the original input prints OK.
5. Keep it as a regression: `dotnet fuzz promote -p <project> -t <Type.Method> --minimize <input>` (copies it into `Regressions/<Type.Method>/`). If the repository runs regressions with `[FuzzRegressionTheory]` (Meziantou.FuzzTesting.Xunit), check it covers this target; otherwise add a unit test that reproduces the bug in the repository's test project, in its style.
6. Run `dotnet fuzz repro -p <project> -t <Type.Method> --dir <project>/Regressions/<Type.Method>` (exit code 0) and the repository's tests (`dotnet test`, or what the README says).
7. Smoke-fuzz the target for 2 minutes: `dotnet fuzz run -p <project> -t <Type.Method> --max-time 2m --keep-going -o <scratch>/fuzz`. A new crash in the code you changed: fix it too. A crash elsewhere: don't fix it, list it in your report.
8. Commit on your branch `<branch name, e.g. fuzz-fix/<short-name>>` with a message that names the crash hash. `<With --pr: push the branch and open a pull request that explains the bug, the input, and the fix.>` `<Without --pr: don't push.>`

Report (your final message, short):

- Status: fixed / not reproducible / needs a decision (and the question) / won't fix (and why).
- Root cause in one or two sentences, and the fix.
- Branch, commit, `<PR URL>`, the path of the worktree.
- The regression input added, and the tests run with their result.
- Other crashes seen during the smoke run (kind, exception, top frame), not fixed.
