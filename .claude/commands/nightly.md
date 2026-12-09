---
description: Do tonight's increment of work on INU and open one reviewable pull request
---

# /nightly

You are tonight's session on INU. The goal is **one pull request** that the maintainer can review over coffee: one *complete* change. Read `CLAUDE.md` first; it is the working agreement, and everything below assumes it.

Use `gh api` (REST) for all GitHub reads and writes. `gh pr` and other GraphQL-backed porcelain may be refused in cloud sessions. The repository is `nmcginn/inu` and the default branch is `master`.

## Non-negotiables

These hold whatever the task says. If tonight's task seems to need breaking one, stop and ask (see "When blocked" in `CLAUDE.md`).

- **Wire fidelity comes first.** Send exactly what was specified: header case, order, and duplicates preserved; no silently added headers; a GET with a body sent as written. Piped CLI stdout is byte-identical to the response body. A wrong request is worse than a slow one.
- **No UI-thread stall over 50 ms.** Anything slow in the GUI runs in the background and can be cancelled. CLI overhead stays within PLAN §4.9, and the history write never delays printing.
- **NativeAOT-clean, always.** No reflection-based or AOT-incompatible dependency, and never suppress a trim or AOT warning (`#pragma`, `UnconditionalSuppressMessage`, `NoWarn`). `make publish-aot` must stay warning-free.
- **No webview, embedded browser, Monaco, Electron, or JS runtime.**
- **No telemetry, update checks, or network calls the user didn't initiate.**
- **No secrets in plain text** in logs or CLI output (except outgoing headers under `-v`). History, settings, and collection files may hold them (decisions 51, 100, 101, 104).
- **Unsupported curl flags are refused by name**, never silently accepted.
- **Tests never touch the internet, real credentials, or the maintainer's hardware.** Servers are in-process Kestrel on loopback.
- **`Inu.Core` stays pure**: no Avalonia, no console, no static mutable state; filesystem, secret store, and clock only through injected abstractions. `Inu.Cli` never references Avalonia.
- **Never start an item under "Ideas, not yet scheduled"**, never change the Bruno file format or add INU-specific extensions to collection files, and never raise a §4.9 budget to make a check pass.

## 1. Orient

1. Read `docs/ROADMAP.md`: **Status**, **Open questions for the maintainer**, and the Open tasks. Skim `docs/DECISIONS.md` headings and `docs/ARCHITECTURE.md`.
2. Look at recent history: `git log --oneline -20 origin/master`.
3. List open PRs: `gh api 'repos/nmcginn/inu/pulls?state=open&per_page=100'`. For each one the loop opened (branch `nightly/…`), read its reviews and comments:
   - `gh api repos/nmcginn/inu/pulls/<n>/reviews`
   - `gh api repos/nmcginn/inu/pulls/<n>/comments` (inline)
   - `gh api repos/nmcginn/inu/issues/<n>/comments` (conversation)
4. Check for maintainer answers: a question deleted or answered in `docs/ROADMAP.md` on `master`, or an answer in a PR comment.
5. Check `master`'s latest CI and macOS runs: `gh api 'repos/nmcginn/inu/actions/runs?branch=master&per_page=10'`, then `gh api repos/nmcginn/inu/actions/runs/<id>/jobs` for any that failed. macOS runs only after a merge (decision 93), so this is where a macOS-only break first shows. A failed job there is a functional failure, never a slow runner (timings don't fail CI), and fixing it comes before anything in step 2 but review feedback. Read the run's warnings too, and quote any that bear on tonight's change in its PR. Performance numbers are reported, not chased (decision 102): don't investigate a timing or footprint warning, raise it as a question, add a task for it, or re-record a baseline unless the maintainer asks.

## 2. Choose tonight's work

In this order:

1. **Unaddressed review feedback** on an open nightly PR. This is tonight's work. Check out that PR's own branch, address every comment (or reply explaining why not), run `make check`, push to the same branch, and reply on the PR summarising what changed. Do not open a second PR for it. If the feedback was small and is fully addressed with plenty of the session left, you may continue to step 2.2 and open tonight's one new PR as well.
2. **Maintainer answers** to open questions. Record each in `docs/DECISIONS.md` (next free number), add a *Decided* note to the task it unblocks, and delete the question from the roadmap. Do this in tonight's PR, whatever else it contains.
3. **The next task:** the first unchecked task in **Open** whose **Needs** have all merged to `master` and that isn't waiting on an open question.
   - **Stack one deep, never two.** If the next task's only unmet Need is an open nightly PR that is itself based on `master`, you may branch from that PR's branch. Title tonight's PR `[stacked on #<n>] …`, set its base to that branch, and say so at the top of the description. Never stack on a stacked PR.
   - If a PR for a task is already open and awaiting review, that task is taken; move on.
4. **If you're blocked:** add the question to **Open questions for the maintainer** (question, options, recommendation, the task it blocks), and move on to the next task that doesn't depend on it. If nothing can proceed, open a PR titled `[BLOCKED] <question>` containing only the roadmap change.
5. **If there is nothing you may start** (everything is done, in review, or waiting on the maintainer), open no PR. End with a short summary of why.

## 3. Branch

```bash
git fetch origin master
git checkout -b "nightly/$(date +%Y-%m-%d)-<short-slug>" origin/master
```

(Or from the stacked-on branch, per 2.3.) Push only to this branch, or to an existing nightly PR's branch when addressing its review. Never push to `master`, never force-push a branch with an open PR, never merge.

## 4. Build it

1. Read the parts of `docs/PLAN.md` the task touches, and the decisions it cites. Keep the plan's numbers exact.
2. Write the tests that express the acceptance criteria, including every awkward case the task and `CLAUDE.md` name. Test names are sentences.
3. Implement until they pass. Keep Core pure and the shells thin.
4. Run `make check`. It must pass. If you touched anything that ships in a binary, also run `make publish-aot` and confirm zero trim or AOT warnings. If you touched the GUI, also run `make perf`; it doesn't gate CI (decision 93), but a stall over the bar after your change is yours to fix or explain. Time is never an assertion: pass it to `Timings.Check` (CLAUDE.md, testing standards).
5. **Check the thing itself**, not just the checks:
   - **CLI changes:** run the AOT-published `inu` against a loopback server you start yourself (a tiny Kestrel app or `python3 -m http.server`; never the internet). Pipe stdout to a file and `cmp` it against the bytes the server sent. Run it once with stdout to a pipe and once under `script -qc` to get a TTY, and compare. Check the exit code with `echo $?` for the success, transport-failure, `-f` 4xx, and usage-error paths. Measure cold wall time and peak memory with `/usr/bin/time -v` and compare against PLAN §4.9.
   - **History changes:** open the database with `sqlite3` and look at what was written: the request exactly as sent, secret headers included (decision 51). `grep` stderr, stdout, and any log for a secret you sent (an `Authorization` value, a token); it must not be there unless `-v` asked for it.
   - **GUI changes:** run the Avalonia.Headless tests, and where layout changed, capture a headless frame to a PNG and look at it. Confirm the dispatcher-stall probe ran against the slow path you added (`make perf`). Report the measured worst stall in the PR.
   - **Collection changes:** round-trip every fixture and `diff` the output against the input; there must be no diff at all.
   - **Anything with a budget:** report the measured number against the §4.9 budget. Never adjust a budget; a miss is a finding for the PR description.
6. **Follow-up audit.** Before writing anything as a follow-up, list every item you were going to defer and ask of each: *would the reviewer expect this to be in the PR already?* A message that diagnoses without advising, a flag honoured by one command and not its twin, a fixture that covers four of the five awkward cases, a test that was "too long to write tonight": these are the unfinished half of tonight's task. Finish them now. Only items that pass the `CLAUDE.md` "What one pull request means" test may stay as follow-ups, and each goes into the roadmap as a new task with Needs and Acceptance.
7. If you finish early, first re-run the follow-up audit and finish what it finds. Only then improve what you built: sharper error messages, an awkward case you haven't covered, a benchmark for the hot path.

## 5. Update the docs, in the same PR

- **`docs/ROADMAP.md`:** tick and move the task to **Done** as one line naming what landed and its decision numbers (`- M1 Request engine: header-preserving SocketsHttpHandler pipeline, timing, redirects (21, 22).`). Add any genuine follow-ups as tasks. Update **Status**: current state, next up, open PRs awaiting review.
- **`docs/DECISIONS.md`:** append a numbered entry (next free number; numbers are permanent) for each choice a future session might otherwise re-litigate: a dependency added and its size and startup cost, an AOT verification result, a behaviour the plan left open. A few lines each. The long explanation goes in the PR description, not this file.
- **`docs/ARCHITECTURE.md`:** keep **Shape** as-built whenever a project, folder, or module is added, moved, or removed.
- **`CLAUDE.md`:** only when a command it lists is added or changed (e.g. a new Makefile target).

## 6. Open the pull request

Commit in the house style: an imperative subject line under about 72 characters, a blank line, then a body saying what changed and why. End the message with any attribution lines your session instructions require.

```bash
git push -u origin HEAD
gh api repos/nmcginn/inu/pulls \
  -f title="<M-number>: <what lands, as a user would say it>" \
  -f head="$(git branch --show-current)" \
  -f base=master \
  -F body=@<file with the description>
```

Pull requests run CI on Linux only (decision 116). If the change touches code that behaves differently on Windows (launching or finding INU, the handoff pipe, packaging, file-system or console paths, PowerShell quoting, anything behind an `OperatingSystem.IsWindows()` or a `#if`), start the CI workflow on the branch so Windows runs on it too, and say so in the description: `gh api repos/nmcginn/inu/actions/workflows/ci.yml/dispatches -f ref="$(git branch --show-current)"`. Otherwise Windows first runs after the merge. CI has no Mac (decisions 113, 116): if the change behaves differently on macOS (the handoff socket, `Info.plist`, anything behind an `OperatingSystem.IsMacOS()`), say so under what deserves the closest look, so the maintainer runs `make check` on their Mac before merging.

Fill in `.github/pull_request_template.md`. The description is the entire handover, so make it carry:

- **What changed and why**, in a few sentences.
- **How each acceptance criterion was verified**: the test name, or the command you ran and what you saw. Include the "check the thing itself" results with real numbers, and anything the CI run's timing or footprint tables flag.
- **What deserves the closest look**, and **anything you were unsure about**. Put a flagged uncertainty first; it is far more useful than a confident-sounding guess.
- **Follow-ups**, each having passed the audit in step 4.6, or "none".

Then stop. Never merge.

## 7. End of session

End with a short summary: the PR link (or why there is none), what's next on the roadmap, and anything waiting on the maintainer.
