# INU: working agreement

INU (*INU's Not Unwieldy*; 犬 is Japanese for dog, and the mascot is a shiba) is a fast, installable, local-first REST and GraphQL client for Windows and macOS. It has two front ends over one engine and one history: `inu`, a CLI you drive with curl's flags, and INU, a native desktop app where every request you sent from the terminal shows up to explore, edit, re-send, or save into a Bruno collection. It is for developers on laptops that are old or already running Teams, a browser, an IDE, and Docker, often debugging an internal service mid-incident. Good looks like this: people reach for `inu send` instead of curl because it is just as fast and the result has somewhere to go afterwards, and they open INU instead of an Electron client because it is interactive in under a second, idles at a fraction of the memory, and never sends a byte they didn't specify.

Most work here is done by Claude, one pull request per night, reviewed by the maintainer in the morning. That cadence shapes everything below: each change must stand on its own and be verifiable without the reviewer setting anything up.

`docs/PLAN.md` is the design. `docs/ROADMAP.md` is what's next. `docs/DECISIONS.md` is why things are the way they are. Read the relevant parts before changing anything.

## Priorities

In this order, when they conflict:

1. **Wire fidelity.** What is sent is exactly what the user specified, and what is shown is exactly what came back. Header names keep their case and order, duplicates survive, nothing is added silently, and a GET with a body is sent as written. Piped CLI stdout is byte-identical to the response body. A wrong request is worse than a slow one: if `HttpClient` or `SocketsHttpHandler` would normalise something, work around it or surface it, never accept it quietly.
2. **Responsiveness.** In the GUI, no UI-thread stall over 50 ms, ever; anything slower (formatting, parsing, I/O, history queries) runs in the background and can be cancelled. In the CLI, overhead stays within the `docs/PLAN.md` §4.9 budget (≤ 75 ms cold to a loopback server, including the history write), and saving to history never delays printing the response. Cancelling a request returns within 100 ms.
3. **Footprint.** Stay within the §4.9 budgets: CLI binary ≤ 25 MB; GUI cold start ≤ 1.0 s, idle working set ≤ 120 MB, ≤ 400 MB after a 20 MB response. A new dependency has to justify its size and startup cost in `docs/DECISIONS.md`, and twice over if the CLI references it.
4. **Interoperability.** Bruno collections round-trip byte for byte. The CLI behaves like curl wherever it supports a flag, and refuses by name wherever it doesn't. INU never corrupts a user's files.
5. **UX polish.** Keyboard-first, native-feeling on both platforms, and consistent between the CLI and the GUI: the same request means the same thing in both.

## Architecture

**`Inu.Core` is pure, and both front ends are thin shells over it.** Core holds the models, the request engine, variables, the history store, Bruno I/O, GraphQL schema logic, and the curl-subset parser. It references no UI or console assembly, holds no static mutable state, and reaches the filesystem, the OS secret store, and the clock only through injected abstractions. This is what makes the hard parts (wire fidelity, history concurrency, round-tripping) testable against an in-process Kestrel server with fakes, with no window, no terminal, and no network beyond loopback.

- `src/Inu.Core/`: everything with behaviour worth testing. Depends on the BCL and AOT-clean libraries only.
- `src/Inu.Cli/`: the `inu` console app. Argument parsing, output formatting, exit codes. References Core only, never Avalonia. The curl-subset parser is Core's (`Inu.Core.Curl`, decision 41), so a curl command pasted into the GUI means what it means to `inu send`.
- `src/Inu.App/`: the Avalonia desktop app. Views and thin CommunityToolkit.Mvvm view-models over Core.
- The CLI and the GUI never talk to each other directly. They share state through the history store; the only exception is the `inu open` named-pipe handoff, which accepts exactly one message type.

`tests/Inu.Architecture.Tests` fails the build if any of these rules is broken. `docs/ARCHITECTURE.md` has the module map.

## Commands

- `make`: list the targets, with a line on each
- `dotnet restore`: install dependencies
- `make run`: run the desktop app locally
- `make check`: what gates CI (`dotnet format --verify-no-changes`, `dotnet build -warnaserror`, and every test but the performance tests). **Must pass before anything is pushed.**
- `make perf`: the performance tests (`[Trait("Category", "Performance")]`: the UI-stall tests and the stall probe's own), on their own with their bars gated. Run it after any GUI change and quote what it says; CI runs it and reports, never fails, on it
- `make format`: apply the formatting `make check` verifies
- `make run-cli ARGS="send …"`: run the CLI from source
- `make publish-aot`: NativeAOT builds of both binaries for this machine's runtime identifier (linux-x64 in a cloud session; `RID=` to choose another) into `artifacts/publish/`; must produce zero trim or AOT warnings, and fails if the log has any
- `make bench`: BenchmarkDotNet in Release over Core's hot paths (`bench/Inu.Bench`); `BENCH='*Save*'` runs fewer. Takes minutes, so it isn't part of `make check`
- `make package`: `publish-aot`, then the install layout (`INU` with `inu` in `bin/`, or `INU.app` on macOS) and its archive in `artifacts/package/`
- `make footprint`: `package`, then the footprint harness (`bench/Inu.Footprint`) measures the install against PLAN §4.9 and reports a regression of more than 15% over `bench/footprint/<rid>.json`. On Linux the GUI needs a display: `xvfb-run -a make footprint`
- CI (decisions 93, 116): every pull request runs `make check`, `make perf`, and the release build on Linux (`.github/workflows/ci.yml`). Windows runs the suite and its release build on every push to `master`, and on any branch when the CI workflow is started by hand; start it for a change to code that differs on Windows. CI has no Mac: macOS is checked on the maintainer's Mac (decisions 113, 116). Only functional failures fail CI; a failure that only shows on one platform is real. Timings, the performance tests, and the footprint are on each job's summary page and are warnings on the run: read them, and quote them where they matter

## Testing standards

- Every bug fix starts with a failing test.
- Test behaviour, not implementation. Test names are sentences describing the guarantee: `Duplicate_headers_reach_the_server_in_order`, not `TestHeaders2`.
- Always include the awkward cases:
  - **Response bodies:** a 20 MB single-line minified JSON body; a 0-byte body, a `204`, and a `304`; non-UTF-8 text (Latin-1, Shift_JIS); binary bodies, including PNG and gzip sent with the wrong `Content-Type`.
  - **Request shape:** a GET with a body, duplicate headers, mixed-case header names.
  - **Network behaviour:** chunked transfer that trickles in slowly; a server that never responds (timeout and cancel); redirect loops, with redirects enabled and capped.
  - **URLs:** Unicode in the path and query, IPv6 `[::1]`, an explicit port.
  - **Variables:** undefined, cyclic, nested, and secret.
  - **Collection files** containing blocks INU doesn't understand.
  - **CLI:** stdout is a pipe vs. a TTY; a binary body headed to a TTY; Ctrl+C mid-response; an unsupported curl flag; quoting differences between PowerShell and POSIX shells (tested at the argv level).
  - **History:** the CLI writing while the GUI reads; two CLIs writing at once; an unwritable or full history directory.
- No test needs live credentials, the internet, or the maintainer's hardware. Servers are in-process Kestrel on loopback; external responses are fixtures; the secret store is an in-memory fake.
- Assert on bytes where bytes are the contract: the echo fixture returns the raw request as received, so header case, order, and bodies are compared exactly.
- Tests assert behaviour, never speed (decision 93). A functional test that times something asserts what happened (cancelled, exit 130, the row appeared) and passes the time to `Timings.Check(CiBudgets.X, elapsed)` from `tests/Inu.Testing`, which records it for CI's timing report against five times PLAN's figure (decision 80) and fails only when the time says it didn't happen at all, or under `INU_GATE_TIMINGS=1`. Every time comes from `CiBudgets`, never a bare millisecond literal. A test whose subject is time itself (a new UI slow path's stall test) carries `[Trait("Category", "Performance")]`. A generous wait that checks something gives up rather than hangs is behaviour, and stays an assertion. The footprint harness holds the AOT app to PLAN's actual figures, and reports.
- Never weaken, skip, or delete a test to get to green. If a test is genuinely wrong, change it deliberately and say so in the PR.

## Conventions

- C# on .NET 10 (LTS), with the SDK pinned in `global.json` (`rollForward: latestFeature`) so CI and local checks agree. `Directory.Build.props` sets `Nullable=enable`, `TreatWarningsAsErrors`, `AnalysisLevel=latest-recommended`, and `IsAotCompatible=true` for every project.
- NativeAOT for release builds of both binaries. Trim and AOT analyzer warnings are errors and are never suppressed (`#pragma`, `UnconditionalSuppressMessage`, `NoWarn`). Reflection-based libraries are not allowed; System.Text.Json uses source-generated contexts for app models.
- Avalonia uses compiled bindings only (`x:DataType` everywhere, `AvaloniaUseCompiledBindingsByDefault=true`).
- Add a dependency only when it earns its place, and record anything notable in `docs/DECISIONS.md` with its size and startup cost.
- Comments explain *why*. The code already says what.
- Error messages are written for a user having a bad day: say what failed and what to do next. An unsupported curl flag names the flag and the nearest supported one.
- Units go in names where they aren't obvious: `TimeoutMs`, `BodySizeBytes`, `SpillThresholdBytes`.
- Expected failures (DNS, connect, TLS, timeout, cancellation, an unwritable store) are values, not exceptions thrown across Core's public surface. Exceptions are for bugs.
- Async all the way: no `.Result`, `.Wait()`, or `Thread.Sleep` in product code. Every long operation takes a `CancellationToken`.
- In committed text, commit messages, PRs, and PR comments, refer to people by role ("the maintainer", "the reviewer"), never by name. This repository is public.

## Guardrails

- Never push to `master`. Never merge your own PR. Never force-push a branch with an open PR.
- Never leave `master` broken.
- Never add a webview, an embedded browser, Monaco, Electron, or a JS runtime. The footprint priority depends on it.
- Never add a reflection-based or AOT-incompatible dependency, or suppress a trim or AOT warning. Retrofitting AOT is the expensive path this project exists to avoid.
- Never add telemetry, update checks, or any network call the user didn't initiate. INU's only traffic is the user's requests.
- Never write secrets in plain text to logs or CLI output. The one exception is `-v`, which explicitly asks to print the outgoing request headers. Stored data is different, by the maintainer's decision: the history store keeps requests exactly as sent, secret headers included, so any entry can be re-sent (decision 51); settings keep proxy credentials as typed (decision 100); and collection files may hold secrets, `Authorization` and `Cookie` headers and secret variables included (decisions 101, 104). Functionality first, hardening later.
- Never silently accept a curl flag INU doesn't implement. A silently ignored flag sends a request the user didn't specify.
- Never write a test that reaches the internet, uses real credentials, or depends on the maintainer's hardware.
- Never start anything under **Ideas, not yet scheduled** in the roadmap before the maintainer moves it into Open.
- Never change the Bruno file format or write INU-specific extensions into collection files. Teams share these files with Bruno users.
- Never raise a §4.9 budget, or the 50 ms stall bar, to make a check pass. Missing one is a finding for the PR description; changing one is the maintainer's decision.

## The nightly loop

Each night a fresh session picks up the next task. The full procedure is in `.claude/commands/nightly.md`: run `/nightly`. In short:

1. Read the **Status** and **Open questions** in `docs/ROADMAP.md`, and check open PRs. Review feedback comes first.
2. Take the first unchecked task whose **Needs** have merged and that is not waiting on an open question.
3. Branch from `master` as `nightly/<yyyy-mm-dd>-<slug>`.
4. Build it with tests, run `make check`, and check the thing itself, not just the checks.
5. Open one PR that explains what changed, how each acceptance criterion was verified, and what deserves the closest look. Update the roadmap, decisions, and architecture docs in the same PR.

### What one pull request means

One complete change, not one line count. There is no line target, and size is not the test. The reviewer should be able to read it over coffee and see a whole thought. So the first question is "is this finished?", and only then "is this small?".

A PR carries whatever it takes to be complete: the change, its tests, fixtures, and docs. Tests often run several times the length of the code they cover, and a change is never worth splitting because its tests are long.

Splitting is a claim, and a follow-up has to earn it. One of these must be true:

- it lands on a surface this PR does not touch, such as another command, another view, or a module that does not exist yet;
- it turns on a decision that is the maintainer's to make, so building it now would be guessing at the answer;
- it is a night's work on its own.

Finishing what you just built is none of those. If a follow-up exists only because the change stops short of the priorities above, it is not a follow-up. It is the rest of the task, and it ships now. Two thirds of a change tonight and the last third tomorrow costs the reviewer two readings of the same paragraph.

The tell is in your own writing: when the review notes say "the cost is that…", what follows is usually the half you should have finished.

### When blocked

If a decision belongs to the maintainer (product behaviour, feel, an ambiguous spec, anything that changes the architecture or the plan), don't guess:

1. Add it to **Open questions for the maintainer** in `docs/ROADMAP.md`. Give the question, the options you see, your recommendation, and the task it blocks.
2. Move on to the next task that doesn't depend on it.
3. If nothing else can proceed, open a PR titled `[BLOCKED] <question>` containing only the roadmap change, so the question reaches the maintainer in the morning.

When the maintainer answers, in the roadmap or a PR comment, the next session records the answer in `docs/DECISIONS.md`, adds a *Decided* note to the task it unblocks, and deletes the question.
