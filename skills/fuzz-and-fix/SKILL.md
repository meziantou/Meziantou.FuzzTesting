---
name: fuzz-and-fix
description: Run the Meziantou.FuzzTesting fuzzer (`dotnet fuzz`) on a .NET project in rounds, triage every new crash, and hand each distinct bug to its own fix session (separate worktree and branch) while fuzzing continues. Use when the user says "fuzz this project and fix what you find", "run the fuzzer and fix the crashes", "babysit the fuzzer", "fuzz <target> for an hour and open fixes", or invokes /fuzz-and-fix. Do NOT use it to write the first fuzz targets of a project (no `[FuzzTarget]` yet), to fix a single crash file the user already has (just fix it), or to set up nightly CI fuzzing (see docs/continuous-fuzzing.md of Meziantou.FuzzTesting).
argument-hint: "[project] [--target T]... [--time 1h] [--round 10m] [--sessions 3] [--integrate] [--pr]"
---

# Fuzz and fix

You are the **orchestrator**. You run `dotnet fuzz` in rounds, read the crashes it saves, and start one **fix session** per distinct bug. You never edit the code under test yourself: the fuzzer builds from this checkout, and every fix happens in a session with its own worktree, so fuzzing never stops while bugs are being fixed.

```
round N: dotnet fuzz run --keep-going --max-time <round>   (background)
   └─ on exit: new crashes? ─ triage ─ group ─┬─ new bug ──────► start a fix session (worktree, branch)
                                              ├─ same bug ─────► send it to the session already on it
                                              └─ not a bug ────► record why (harness, limits, setup...)
   └─ session reports ─► verify the fix branch ─► ledger
round N+1 ...  until the time budget, a plateau, or the user stops it
```

## 1. Settings

Read them from the arguments; ask only for what is missing and matters (one question, with defaults):

| Setting | Default |
| --- | --- |
| Project | The project in the current folder with `[FuzzTarget]` methods (`dotnet fuzz list -p <path>` finds them). |
| Targets | All the valid targets of `dotnet fuzz list`. |
| Total time | 1h of fuzzing. |
| Round | 10m (`--max-time` of each run). Shorter rounds react faster to crashes; each round costs a build, instrumentation and corpus reload. |
| Max fix sessions in flight | 3. More crashes wait in a queue. |
| `--integrate` | Off: fix branches stay separate, the orchestrator never merges them. On: the orchestrator merges each **verified** fix branch into its own branch between rounds, so the fuzzer gets past the bug. The user's choice to integrate is the permission to merge those branches here, and nothing more (no push). |
| `--pr` | Off: fix sessions commit to their branch. On: each fix session pushes its branch and opens a PR. |

If the checkout is on the default branch and `--integrate` is on, create a branch first (`fuzz/<date>`).

## 2. Preflight (stop and report on any failure)

1. `dotnet tool restore` (or check `dotnet fuzz --help` works). If the tool is missing, tell the user how to add it (`dotnet new tool-manifest` + `dotnet tool install Meziantou.FuzzTesting.Tool`) and stop: don't install it unasked.
2. `dotnet fuzz list -p <project>`: exit code 2 means invalid targets or a build error. Fix nothing; report and stop. Note the warnings about misnamed `Corpus/`/`Regressions/` folders.
3. `git status`: the checkout should be clean, since fix sessions start from its committed state. Ask before going on with local changes.
4. Run `dotnet fuzz selftest` once per machine if the user hasn't (it checks that stack overflows, OOM and hangs are detected). A failing selftest means crash reports can't be trusted: report and stop.
5. Create the ledger `<project>/.fuzz/fuzz-and-fix.md` (`.fuzz/` is git-ignored) or reuse the one a previous run left: crashes already handled there are not new.

## 3. Rounds

Start each round in the **background** (it runs for minutes; never in the foreground, never poll its output). You are notified when it exits.

```bash
dotnet fuzz run -p <project> -t <Type.Method> --max-time <round> --keep-going --ignore-known-crashes -j <jobs> > <project>/.fuzz/<Type.Method>/round-<n>.log 2>&1
```

- Several targets: run them one after another (round-robin), or in parallel with fewer `-j` each. Each target has its own output directory, `.fuzz/<Type.Method>/`, which keeps its corpus between rounds: a round resumes where the previous one stopped.
- `-j`: about half the cores while fix sessions are building and testing, all of them (`-j 0`) otherwise.
- `--ignore-known-crashes`: crashes promoted to `Regressions/` whose fix isn't merged here are not news.
- Exit code: 0 no crash, 1 crash(es) — possibly only ones the ledger already has (a crash whose fix isn't merged here is found and reported again every round; its files are kept), so compare with the ledger —, 2 setup error (build failure, target not found, invalid arguments): read the log, report and stop the loop. A run that ends before `--max-time` without a crash is also a problem to report (agent startup failure, `WARNING:` lines).

After each round, also read `fuzzer-stats.json` (`Edges`, `Features`, `CorpusCount`, `ExecutionsPerSecond`, `SecondsSinceLastNewCoverage`) and keep one line per round in the ledger.

## 4. Triage

New crashes are the files `.fuzz/<Type.Method>/crashes/<kind>-<hash>` (with a `<kind>-<hash>.txt` report) that the ledger doesn't list. The fuzzer already deduplicates by kind and top frames, so the hash is the crash identity. Read each `.txt`: `Kind`, `Exception`, `Message`, `Frames`, `Stack trace`, `Input (base64)`.

**Group** crashes that are the same bug before starting anything: the same exception type thrown from the same method of the code under test, reached by different paths, has different hashes but one fix. A crash that matches a group with a session in flight goes to that session (`SendMessage` / send a message to the session) instead of a new one.

**Classify** each group:

| Class | Signs | Action |
| --- | --- | --- |
| Bug in the code under test | Exception, overflow, hang, OOM in the library's frames | Fix session |
| Bug in the fuzz target (harness) | The target itself throws: wrong decoding of the input, an assertion of the harness, a contract exception the target should catch | Fix session, scoped to the target code |
| Setup problem | The same crash on every input, `FileNotFoundException` loading an assembly, `exit` at startup, a crash in `Meziantou.FuzzTesting.*` frames | No session: stop the loop and report (a fuzzer bug goes to the user, not to a fix in the project) |
| Limits | `timeout`, `oom`, `large-alloc` on an input that is legitimately big or slow | Fix session anyway: it decides between an algorithmic fix (quadratic loop, unbounded recursion or allocation) and a documented input limit. Never raise `--timeout`/`--memory-limit` to make it go away. |

`unhandled-exception`, `failfast`, `access-violation` and `stackoverflow` are always real bugs and come first in the queue.

## 5. Fix sessions

Start one session per group, up to the cap, each in **its own worktree** with a fresh context:

- Claude desktop app: `start_session` with `use_worktree: true`, `context: "fresh"` (the user asked for these sessions by invoking this skill).
- Claude Code CLI / other hosts: a background subagent with worktree isolation (`Agent` with `isolation: "worktree"`, `run_in_background: true`).

Write each brief from [fix-session-brief.md](fix-session-brief.md), filled in. The brief must carry the crash input itself: `.fuzz/` is not in git, so the new worktree doesn't have it. Give the absolute path of the crash file in this checkout **and** the `Input (base64)` line of its report (a remote session can only use the latter).

Record the session (name/id) on the group's ledger entry. Don't start a second session for a group, and don't do a session's work yourself while it runs.

## 6. When a session reports

A report is not proof. Before marking a group fixed:

1. Check the branch exists and has the commit (`git log <branch> -1`), and the regression input is in `Regressions/<Type.Method>/` on it.
2. Reproduce the original crash input against the fix branch: `dotnet fuzz repro -p <session worktree>/<project> -t <target> <crash file>` must print OK (exit 0). Without access to the worktree (remote session), use the PR's CI or say it is unverified.
3. Read the diff. Reject (send back to the session with the reason) a "fix" that only hides the crash: a catch-all in the target, a new entry in `IgnoredExceptions` for an exception the API doesn't document for invalid input, raised limits, a `MaxLength` cut to below the inputs that crash, a deleted target.

Then update the ledger: `fixed (branch, commit)`, `needs-decision (question)`, or `won't fix (reason)`. With `--integrate`, merge the verified branch into this checkout (`git merge --no-ff refs/heads/<branch>`) before the next round; on a conflict, abort the merge and ask the session to rebase. Without it, the crash stays in this checkout and the fuzzer keeps hitting it: that is expected, the ledger already has it.

A session that is blocked on a question for the user: relay the question; keep fuzzing and fixing the rest.

## 7. Stopping

Stop starting rounds when the total time is spent, when the user says so, or at a **plateau**: two rounds in a row with no new crash and `SecondsSinceLastNewCoverage` close to the round length. Let fix sessions in flight finish (don't stop them), then report:

- Per target: rounds, executions, final edges/features/corpus, exec/s.
- A table of every crash group: kind, exception, where, status (fixed / in progress / needs decision / won't fix / setup), session, branch or PR.
- What is unverified, and what needs the user (questions from sessions, branches to merge or review).
- At a plateau, suggest `dotnet fuzz coverage -p <project> -t <target> .fuzz/<Type.Method>/corpus -o <dir>` to find the code the fuzzer doesn't reach, and better seeds in `Corpus/<Type.Method>/` or a narrower target. Don't write them unasked.

Keep `.fuzz/` (the corpus is the progress of the next run). Don't commit anything in this checkout except merges made with `--integrate`.

## Ledger format

```markdown
# fuzz-and-fix ledger: <project>

## Rounds
| # | target | duration | execs | exec/s | edges | features | corpus | new crashes |

## Crashes
### G1: System.IndexOutOfRangeException in MyParser.ReadHeader
- crashes: exception-1ad427114a7b521f, exception-73c0... (target ParserFuzzTargets.ParseHeader)
- class: library bug
- session: <name/id>
- status: fixed, branch fuzz-fix/readheader-bounds, verified with repro
```
