## What and why

<!-- A few sentences: what this changes, and which roadmap task (M-number) it completes. If it is stacked on another PR, say so first. -->

## Flagged for the reviewer

<!-- Anything you were unsure about, first. Then what deserves the closest look. A flagged uncertainty is far more useful than a confident-sounding guess. -->

## How each acceptance criterion was verified

<!-- One line per criterion: the test name, or the command you ran and what you saw. -->

## Checked beyond the tests

<!-- What you ran by hand and what you saw: the AOT binary against a loopback server, `cmp` of piped stdout, exit codes, a headless screenshot, a scan of output and logs for secrets, a fixture round-trip diff. Measured numbers against the PLAN §4.9 budgets, where relevant. -->

## Checklist

- [ ] `make check` passes.
- [ ] `make publish-aot` produces zero trim or AOT warnings (if anything shipped in a binary changed).
- [ ] Wire fidelity: nothing added, reordered, re-cased, or dropped from what the user specified; piped stdout is byte-exact.
- [ ] No UI-thread work that can stall over 50 ms; slow work is backgrounded and cancellable.
- [ ] No new reflection-based or AOT-incompatible dependency, and no suppressed trim or AOT warning. Any new dependency is justified in `docs/DECISIONS.md` with its size and startup cost.
- [ ] No secret written in plain text to logs or output, except outgoing headers under `-v` (history, settings, and collection files may hold them: decisions 51, 100, 101, 104).
- [ ] Unsupported curl flags are refused by name.
- [ ] `Inu.Core` stays free of UI, console, and static mutable state; `Inu.Cli` stays free of Avalonia.
- [ ] Tests cover the awkward cases this change touches, and none needs the internet, credentials, or the maintainer's hardware.
- [ ] `docs/ROADMAP.md` (Done line and Status), `docs/DECISIONS.md`, and `docs/ARCHITECTURE.md` are updated as needed.

## Follow-ups

<!-- Each must pass the test: would the reviewer expect this to be in the PR already? If yes, it isn't a follow-up; finish it. Otherwise list it here and as a roadmap task with Needs and Acceptance. Or write "None." -->
