# Roadmap

The backlog for the nightly loop. Tasks are in priority order: take the first unchecked task whose **Needs** have all merged and that is not waiting on an open question.

Each task lists acceptance criteria. A task is done when they hold, tests cover them, and `make check` passes. In the same PR, move it to **Done** as one line naming what landed and its decision numbers. The PR and `docs/DECISIONS.md` hold the detail, so this file stays short.

If a task is larger than one PR, land the smallest **complete** slice (one the maintainer meets as a finished change), tick nothing, and split the rest into new tasks here. Split only at a seam: a surface this PR does not touch, or a decision the maintainer should make first. An entry that exists only because the last change stopped short of the bar in `CLAUDE.md` is unfinished work, not a follow-up, and it belongs in the PR that raised it.

---

## Status

Update this at the end of every session.

- Current: the setup PR is open. Nothing is built yet.
- Next up: M0.
- Open PRs waiting on review: the setup PR.
- For the maintainer, not blocking: the nightly routine's environment needs no extra hosts, because the session-start hook installs the .NET SDK from Ubuntu's archive (decision 20). If a run's hook log says that failed, add `dot.net` and `builds.dotnet.microsoft.com` to the routine environment's allowed hosts so the `dotnet-install.sh` fallback can run.

## Open questions for the maintainer

Questions the loop could not answer without guessing at behaviour, architecture, or the plan. Each names the task it blocks. When the maintainer answers, record the answer in `docs/DECISIONS.md`, add a *Decided* note to the task, and delete the question here.

- **Which Bruno collection format comes first?** Blocks M8. Bruno has two formats: classic `.bru`, and OpenCollection YAML, which Bruno v3.1 made the default for new and imported collections (`.bru` is still supported, and a collection is all one or the other). Options: A (YAML only), B (`.bru` only), C (both behind one collection-format interface, YAML first). Recommendation: C, building YAML in M8 and `.bru` as a follow-on task, because new collections are YAML now while existing team collections in git are mostly `.bru`. Whatever is chosen, byte-identical round-tripping means a lossless hand-written reader and writer, not a general YAML library (see PLAN's risks).
- **Is code signing available?** Blocks the *distributable* artifacts of M6, not local builds or the rest of M6. Is an Apple Developer ID and a Windows signing certificate available? Without them, Gatekeeper and SmartScreen will warn users, and on macOS an unsigned CLI binary will be quarantined. Options: A (sign in M6, with the secrets added to CI by the maintainer), B (ship unsigned with documented workarounds, per decision 18). Recommendation: B until certificates exist; signing is then its own task.

---

## Open

### M0: Bootstrap the toolchain

- [ ] **Make `make check` real, and turn CI on.**
  *Needs:* nothing.
  - `global.json` pinning the .NET 10 SDK (`rollForward: latestPatch`). Pin a version that both Ubuntu 24.04's `dotnet-sdk-10.0` package (what the cloud session installs; 10.0.115 at setup) and `actions/setup-dotnet` in CI can satisfy, so local and CI agree. Say in the PR which version was pinned and why.
  - `Directory.Build.props` setting `TreatWarningsAsErrors`, `Nullable=enable`, `AnalysisLevel=latest-recommended`, and `IsAotCompatible=true`, with the trim and AOT analyzers on. Central package management (`Directory.Packages.props`) so every version is pinned in one place.
  - A solution file `Inu.slnx` containing the `docs/PLAN.md` intended-architecture projects (`bench/` may wait for M3):
    - `Inu.Cli` prints its version (`inu --version`).
    - `Inu.App` opens a minimal Avalonia 12 window, with compiled bindings on by default.
  - `Inu.Architecture.Tests` asserts that Core references no Avalonia or console I/O (`System.Console` usage included), and that Cli references no Avalonia.
  - A Makefile with these targets:
    - `check`: `dotnet format --verify-no-changes`, `dotnet build -warnaserror`, `dotnet test`
    - `run`: runs the GUI
    - `run-cli`: runs the CLI from source, passing `ARGS`
    - `publish-aot`: both binaries, linux-x64
  - Smoke tests: the main window constructs headlessly, and `inu --version` exits 0.
  - CI (`.github/workflows/ci.yml`): remove the gate step; CI runs `make check` and `make publish-aot`.
  - The session-start hook (`.claude/hooks/session-start.sh`) restores packages in a cloud session. It already installs the SDK; fix it if the pinned version needs something different.

  *Acceptance:*
  - `make check` passes locally and in CI, and the CI gate step is removed, so CI fails on a red check.
  - `make publish-aot` produces both linux-x64 NativeAOT binaries with zero trim or AOT warnings, and the PR description lists their sizes.
  - The architecture tests fail on a deliberate violation (shown in the PR description, then reverted).
  - The smoke tests fail if the main window can't be constructed headlessly or `inu --version` doesn't exit 0.
  - The session-start hook installs the SDK and restores packages in a fresh cloud session.
  - The **Shape** section of `docs/ARCHITECTURE.md` describes the code as built.

### M1: Request engine

- [ ] **Send any HTTP request exactly as specified, and capture exactly what came back.**
  *Needs:* M0.
  Core request and response models, a `SocketsHttpHandler` configured per request, a timing breakdown, cancellation, redirect policy, and decompression. No front end yet. The in-process Kestrel fixture (echo endpoints returning the raw request as received) lands here and is shared by later test projects.

  *Acceptance:* tests against the Kestrel echo fixture prove that:
  - Header case, order, and duplicates are preserved.
  - A GET with a body is sent, and custom verbs work.
  - No header is added that the request model doesn't show (e.g. `User-Agent` is visible and removable).
  - Redirects are off by default. With redirects on, each hop is recorded and loops stop at the cap.
  - gzip and br are decoded, and both sizes are reported.
  - A server that never responds times out, and cancelling returns within 100 ms.
  - TLS errors are surfaced unless the opt-in is set (with a self-signed loopback certificate generated in the test).
  - Unicode in the path and query, IPv6 `[::1]`, and an explicit port all reach the server as specified.
  - Any timing phase `SocketsHttpHandler` can't expose is reported as unavailable, not guessed, and the PR says which.

### M2: `inu send`

- [ ] **Run a curl-style request from the terminal.**
  *Needs:* M1.
  - Subcommand routing. Verify System.CommandLine is AOT-clean (3.0.0 is the current stable; the plan named 2.x); otherwise hand-roll it. Record the decision either way.
  - The curl-subset parser and the `docs/PLAN.md` §4.3 output rules, including TTY detection, pretty-printing, `--raw`, `--json`, the exit codes, and Ctrl+C handling.
  - No history yet: `--no-save` is accepted, and saving is a no-op.

  *Acceptance:*
  - Every case in `fixtures/curl` parses to its expected request, including PowerShell vs. POSIX quoting differences at the argv level.
  - Each unsupported curl flag fails with exit code 1 and names the flag, suggesting the nearest supported one.
  - Piped stdout is byte-identical to the server's body for JSON, binary, non-UTF-8 (Latin-1, Shift_JIS), and 0-byte responses.
  - A binary body headed to a fake TTY is refused without `-o` or `--force`.
  - Each exit code is covered by a test, and Ctrl+C exits with 130 within 100 ms.
  - The maintainer can run `inu send` against a real API by hand.

### M3: Shared history store

- [ ] **Every `inu send` is saved, and `inu history` lists the saved entries.**
  *Needs:* M2.
  - A SQLite WAL store in Core. Verify Microsoft.Data.Sqlite works under NativeAOT (use the 10.0.x line that tracks .NET 10; 11.0.0 is current at setup) and record the decision.
  - Body files stored beside the database, keyed by content hash, with the 256 KB and 8 MB thresholds from PLAN §4.4.
  - Sensitive headers moved into the secret store, behind an interface, with an in-memory fake for tests.
  - Retention caps (10,000 entries, 1 GB by default).
  - `inu history`, with filters and `--json`.
  - `bench/Inu.Bench` with the first benchmark, and its Makefile target.

  *Acceptance:*
  - The multi-process concurrency test passes: two writers plus a reader, with no lost rows and no user-visible busy errors.
  - No secret header value appears in the database or in body files, asserted by scanning everything written.
  - An unwritable store (permissions, full disk simulated) still completes the request, prints the body, and warns on stderr.
  - `INU_NO_HISTORY=1` and `--no-save` each skip recording.
  - The history write adds ≤ 10 ms to `inu send` (benchmark).

### M4: GUI first slice

- [ ] **A desktop window for sending requests and browsing history, including requests sent from the CLI.**
  *Needs:* M3.
  - The request editor: method, URL, a headers grid, and a body editor (AvaloniaEdit with the JSON grammar).
  - The response pane: status, headers, timing, and body.
  - A history sidebar fed by the store, polling `data_version`.
  - Opening a history entry into a tab, ready to edit and re-send.
  - Ctrl/Cmd+Enter sends.

  *Acceptance:*
  - A headless test shows that a row written by a separate process appears in the history view-model within 1.5 s.
  - Re-sending a history entry produces a request identical to the original on the echo fixture.
  - The UI thread is never blocked for 50 ms or more during a slowly trickling response (checked with a dispatcher-stall probe).
  - `make run` launches the app.

### M5: Large and awkward responses (GUI)

- [ ] **20 MB responses don't freeze or bloat the app.**
  *Needs:* M4.
  Spill-to-disk buffering, background pretty-printing, the size-based highlighting cutoff, a truncated preview with a "load full" action, a hex preview with save-to-file for binary bodies, and charset handling. The same body pipeline is used for history entries that have bodies stored as files.

  *Acceptance:*
  - A generated 20 MB single-line JSON shows a preview with no UI-thread stall over 50 ms.
  - Non-UTF-8 bodies decode correctly.
  - A PNG served as `application/json` is detected as binary, as is gzip sent with the wrong `Content-Type`.
  - A 0-byte body, a `204`, and a `304` each render without error.
  - BenchmarkDotNet baselines are committed.

### M6: Release builds and footprint harness

- [ ] **AOT builds of both binaries for win-x64, osx-arm64, and osx-x64 from CI, with a footprint report.**
  *Needs:* M5.
  - A CI matrix on Windows and macOS runners, since NativeAOT can't cross-compile between operating systems.
  - Unsigned artifacts: `inu` plus the GUI, as an `.app` bundle on macOS.
  - A footprint harness covering both binaries: CLI cold overhead and size; GUI cold start, idle working set, and working set after loading the 20 MB response.

  *Acceptance:*
  - All six binaries build with zero AOT warnings.
  - The footprint report is attached to the CI run, and the measured baselines are recorded in DECISIONS.
  - CI fails on a regression of more than 15%.
  - **Maintainer go/no-go:** after this merges, run the artifacts on the oldest machines, the GUI against Bruno and the CLI against curl.

### M7: `inu open` handoff

- [ ] **`inu open` jumps from the terminal straight to that request in the GUI.**
  *Needs:* M4.
  - The GUI listens on a single-instance named pipe.
  - `inu open [id]` focuses the running GUI on the entry, or launches the GUI with `--open <id>`.
  - Bare `inu open` means "the latest entry".

  *Acceptance:*
  - In-process tests cover both paths: a GUI already listening (the id is delivered and the right tab is selected), and no listener (the launch command is built correctly for each OS).
  - The pipe rejects anything that isn't a well-formed open-id message.
  - An unknown id gives a clear error and exit code 1.

### M8: Bruno collections (read)

- [ ] **Open a Bruno collection in the GUI, then browse and send its requests.**
  *Needs:* M4, and the answer to the Bruno format question.

  *Acceptance:*
  - Every fixture collection parses. Fixtures are pinned to a named Bruno version.
  - Unknown blocks are kept in the model.
  - A malformed file gives a located error (file and line) instead of a crash.
  - A collection of 2,000 requests opens with no UI-thread stall over 50 ms.

### M9: Bruno collections (write), and saving from history

- [ ] **Edit and save requests, and promote history entries into collections from either front end.**
  *Needs:* M8, M3.
  - Save, create, rename, and move requests.
  - Reload on external change, with a conflict prompt when there are unsaved edits.
  - "Save to collection" in the GUI, and `inu save <id> --to …` in the CLI.

  *Acceptance:*
  - Every fixture round-trips byte for byte, including files with blocks INU doesn't understand.
  - Saving an edited request changes only that request's file.
  - A promoted history entry produces the same request on the echo fixture as the original send.
  - Secret header values are written as variable references, never in plain text.

### M10: Variables, environments, and `inu run`

- [ ] **`{{variables}}` resolve across scopes. `inu run` sends saved requests with an environment.**
  *Needs:* M9.
  - The resolution chain, an environment switcher in the GUI, and highlighting of undefined variables.
  - `inu run <file> --env <name>`, which follows the same output rules and exit codes as `inu send`.

  *Acceptance:*
  - Tests cover scope precedence, undefined variables (with the warning), cycles (reported, never looped), and nested references.
  - `inu run` and the GUI send identical requests for the same file and environment.
  - Secret values never appear in any written collection file or in the history database.

### M11: Auth

- [ ] **Basic, Bearer, API key, and OAuth2 client credentials, in both front ends.**
  *Needs:* M10.
  - Auth is set per request and can be inherited from a folder or the collection.
  - OAuth2 client-credentials tokens are cached until they expire.
  - The CLI already has `-u`. This milestone adds `--bearer` and `--oauth2-profile <name>`.

  *Acceptance:*
  - The echo fixture verifies the auth header and API-key placement.
  - A fake token endpoint verifies token fetch, caching, and refresh on expiry.
  - Tokens are treated as secrets under the M3 and M10 rules.

### M12: GraphQL (GUI)

- [ ] **Write GraphQL with schema-aware completion and validation.**
  *Needs:* M10, plus the AOT check on `HotChocolate.Language`. If that check fails, record the alternative in DECISIONS before building.

  *Acceptance:*
  - Against the in-process Hot Chocolate fixture, completion suggestions are asserted at fixed cursor positions: root fields, nested fields, arguments, enum values, and fragment spreads.
  - Invalid queries show inline errors with positions.
  - The introspection cache is keyed by endpoint and environment.

### M13: Import

- [ ] **Bring in Postman v2.1 and Insomnia exports, and paste a curl command into the GUI.**
  *Needs:* M9.
  The GUI's paste-a-curl action uses the M2 curl parser.

  *Acceptance:*
  - Fixture tests for each format cover headers, bodies, auth, and variables.
  - Anything that can't be converted is listed in an import report instead of being silently dropped.

---

## Done

(Nothing yet.)

---

## Ideas, not yet scheduled

The loop never starts these on its own. The maintainer moves one into **Open** to schedule it.

- CLI: multipart `-F`, cookies `-b`/`-c`, `--http2`/`--http3` forcing, `-T` upload, `--resolve`
- `inu replay <id>`: re-send a history entry from the terminal
- `inu diff <id> <id>`: compare two responses
- Shell completions for bash, zsh, fish, and PowerShell
- Homebrew tap and winget manifest
- gRPC with server reflection (dynamic messages; check AOT early)
- OAuth2 authorization code with PKCE (loopback redirect listener)
- WebSocket and SSE requests
- mTLS client certificates
- Upstream HTTP proxy settings
- Copy as cURL, and code generation
- Extracting response values into variables (`{{login.body.token}}`)
- A collection runner for CI (`inu run` over a folder, with assertions)
- A TUI front end over the same Core (Terminal.Gui v2)
- Themes, a high-contrast mode, and shiba mascot states for loading, error, and empty
