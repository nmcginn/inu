# Roadmap

The backlog for the nightly loop. Tasks are in priority order: take the first unchecked task whose **Needs** have all merged and that is not waiting on an open question.

Each task lists acceptance criteria. A task is done when they hold, tests cover them, and `make check` passes. In the same PR, move it to **Done** as one line naming what landed and its decision numbers. The PR and `docs/DECISIONS.md` hold the detail, so this file stays short.

If a task is larger than one PR, land the smallest **complete** slice (one the maintainer meets as a finished change), tick nothing, and split the rest into new tasks here. Split only at a seam: a surface this PR does not touch, or a decision the maintainer should make first. An entry that exists only because the last change stopped short of the bar in `CLAUDE.md` is unfinished work, not a follow-up, and it belongs in the PR that raised it.

---

## Status

Update this at the end of every session.

- Current: M0, M1, and M2 are built; M2 (`inu send`) is in review. `inu send` works end to end against any server; nothing is saved to history yet.
- Next up: M3, the shared history store.
- Open PRs waiting on review: M2 `inu send`.
- For the maintainer: every pending decision is now one numbered list in **Open questions** (Q1–Q11). Q1–Q6 are about `inu send` as M2 built it, and each states what's built, so silence keeps it; Q4 (`-H` lines verbatim) is best answered before M3 stores headers. None blocks M3.
- For the maintainer, not blocking: the empty AOT window idles at about 115 MB RSS on linux-x64 under Xvfb, against a 120 MB budget (decision 23). Linux isn't a target, so M6's Windows and macOS numbers are the real test, but it is worth knowing now.
- For the maintainer, not blocking: the nightly routine's environment needs no extra hosts, because the session-start hook installs the .NET SDK from Ubuntu's archive (decision 20). If a run's hook log says that failed, add `dot.net` and `builds.dotnet.microsoft.com` to the routine environment's allowed hosts so the `dotnet-install.sh` fallback can run.

## Open questions for the maintainer

Questions the loop could not answer without guessing at behaviour, architecture, or the plan. Each names the task it blocks. When the maintainer answers, record the answer in `docs/DECISIONS.md`, add a *Decided* note to the task, and delete the question here. They are numbered so an answer can be as short as "Q4: C"; numbers are only labels for the current list.

**About `inu send` as M2 built it.** None blocks M3. Each says what is built today, so leaving a question unanswered keeps that behaviour.

- **Q1. Should `inu send` warn when a proxy environment variable is set?** The engine connects directly (decision 27), and proxy support is under Ideas, but curl honours `http_proxy`, `https_proxy`, and `ALL_PROXY`, so someone with one set gets a different route from curl's without being told. Options: A (warn on stderr, naming the variable, whenever one is set and INU ignores it), B (say nothing until proxy support is scheduled), C (refuse to send while one is set, unless `--noproxy '*'` is given). *Built:* B. Recommendation: A. It costs one line on stderr in `SendCommand`, keeps stdout byte-exact, and never blocks a request.
- **Q2. Should curl's output-only flags be accepted as no-ops?** M2 refuses every flag outside PLAN §4.3's subset, by name with a hint (decision 33). Some of the commonest in pasted curl commands change nothing inu would do: `-s`/`--silent` and `-S`/`--show-error` (inu has no progress meter), `-g`/`--globoff` (inu never expands `[]` or `{}`), and `--http1.1` (inu only speaks HTTP/1.1). Refusing them means `curl -fsSL …` doesn't paste straight into `inu send`. Options: A (keep refusing all of them; the hint says to remove the flag), B (accept `-s`, `-S`, `-g`, and `--http1.1` as documented no-ops, listed in `inu send --help`), C (B, plus making `-s` also silence inu's status line on stderr, which is closer to what `-s` means to a curl user). *Built:* A. Recommendation: C. `-s` is muscle memory in scripts, it doesn't change the request, and making it quiet the status line gives it a real meaning in inu.
- **Q3. What should `--json` mean?** PLAN §4.3 made `--json` inu's output switch (one JSON object describing the exchange). curl 7.82 added `--json <data>`, which sends a JSON body with `Content-Type` and `Accept: application/json`, and it is increasingly common in pasted commands. `CLAUDE.md` says the CLI behaves like curl wherever it supports a flag, and today inu supports a flag with that name that behaves differently. M2 refuses `--json` followed by `{`, `[`, or `@` with a message explaining the difference, so curl's form is never misread as a URL. Options: A (keep PLAN's meaning, as built), B (rename inu's switch, for example `--json-result`, and refuse curl's `--json <data>` by name until it's implemented), C (B, and implement curl's `--json <data>` in the same change). *Built:* A. Recommendation: B. It removes the one flag where inu and curl disagree, and the rename is cheap now and expensive after people script against it.
- **Q4. Should `-H` lines reach the wire exactly as typed?** curl sends a `-H` line verbatim, so `-H 'X:1'` goes out as `X:1` and `-H 'X:  1'` keeps both spaces. Core's `HttpHeader` holds a name and a value, and the engine writes `Name: value`, so inu sends `X: 1` (decision 33). The usual `-H 'Name: value'` spelling is byte-identical either way, and servers treat both the same. Options: A (keep the normalised form, as built), B (let a header carry its original separator through Core, so the wire matches what was typed; a small change to `HttpHeader` and `RequestWriter`, and to history in M3). *Built:* A. Recommendation: B, as its own small task before M3 stores headers: wire fidelity is priority 1, and the change is cheapest before history persists the model.
- **Q5. With `-L`, should an explicit `-X` survive a redirect?** inu rewrites methods on redirects by decision 29 even after `-X POST`, so a 302 continues as a GET without the body. curl keeps sending the `-X` verb to every hop, still without the body, which its own docs warn about. Options: A (decision 29's rewrite, as built, with every hop shown by `-v` and `--json`), B (match curl: keep the `-X` verb on every hop). *Built:* A. Recommendation: A. curl's behaviour here is a known trap, and inu records each hop's actual request.
- **Q6. Confirm M2's choices where PLAN §4.3 was silent** (decision 32). (a) stderr always gets the final status line (`HTTP/1.1 200 OK`), even with no flags; M3 adds the history id line there too. (b) A binary body refused on a terminal exits 1 (curl exits 23). (c) A body that can't be written to `-o` or stdout (a full disk) exits 1. (d) A redirect chain stopped at 50 hops exits 2 (curl exits 47). (e) A reader that closes the pipe early (`| head`) ends quietly with 0. Options: confirm all, or name the ones to change (for (a), the alternatives are "nothing by default, like curl" or "only when stderr is a terminal"). *Built:* as listed. Recommendation: confirm all.

**About later milestones.**

- **Q7. Where does the curl parser live once the GUI needs it?** Blocks M13's paste-a-curl only. `CLAUDE.md` puts the curl-subset parser in `Inu.Cli`, and M2 put it there (`Inu.Cli/Send`), but M13 says the GUI's paste action uses it, and the GUI can't reference the CLI. Options: A (move `SendArguments`, `RequestBuilder`, and `SendOptionTable` into `Inu.Core` when M13 starts, with `@file` and `@-` reads behind an injected abstraction, and update `CLAUDE.md`), B (move them now), C (the GUI parses pasted curl separately). Recommendation: A. The parser is already free of console I/O, reads stdin through `CliHost`, and reads files in one method (`RequestBuilder.TryReadInput`), so the move is mechanical, and doing it in M13 lets that task shape the abstraction it needs.
- **Q8. Should `inu` switch a Windows console to UTF-8 output while it runs?** Affects M6, where it can first be verified. On a Windows console using a legacy code page (437, 1252), non-ASCII text that inu writes as UTF-8 (a pretty-printed JSON string such as `"柴"`) shows as mojibake, exactly as curl's output does; inu's own messages are ASCII-only, so they are unaffected. Options: A (leave the console alone, like curl), B (set the console's output code page to UTF-8 while inu runs and restore it on exit, only when stdout is a console). Recommendation: B, built and verified in M6 on the Windows runner. JSON is UTF-8 by definition, and restoring the code page keeps the user's shell as it was.
- **Q9. Which Bruno collection format comes first?** Blocks M8. Bruno has two formats: classic `.bru`, and OpenCollection YAML, which Bruno v3.1 made the default for new and imported collections (`.bru` is still supported, and a collection is all one or the other). Options: A (YAML only), B (`.bru` only), C (both behind one collection-format interface, YAML first). Recommendation: C, building YAML in M8 and `.bru` as a follow-on task, because new collections are YAML now while existing team collections in git are mostly `.bru`. Whatever is chosen, byte-identical round-tripping means a lossless hand-written reader and writer, not a general YAML library (see PLAN's risks).
- **Q10. Is code signing available?** Blocks the *distributable* artifacts of M6, not local builds or the rest of M6. Is an Apple Developer ID and a Windows signing certificate available? Without them, Gatekeeper and SmartScreen will warn users, and on macOS an unsigned CLI binary will be quarantined. Options: A (sign in M6, with the secrets added to CI by the maintainer), B (ship unsigned with documented workarounds, per decision 18). Recommendation: B until certificates exist; signing is then its own task.

**About the build.**

- **Q11. Should builds opt out of Avalonia's build-time telemetry?** Blocks nothing. During `make publish-aot`, `Avalonia.BuildServices` (pulled in by the Avalonia packages since M0) tried to reach `av-build-tel-api-v1.avaloniaui.net`; the nightly sandbox's proxy refused it. It runs when the GUI is built, on CI and on developers' machines, never in the shipped app, so the "no network calls the user didn't initiate" guardrail doesn't strictly cover it, but it sits badly with the project's stance. Options: A (opt out everywhere the repo builds: export Avalonia's documented opt-out variable, `AVALONIA_TELEMETRY_OPTOUT=1`, in the `Makefile`, CI, and the session-start hook, confirming the name when applying), B (leave it). Recommendation: A. It is three one-line changes.

---

## Open

### M3: Shared history store

- [ ] **Every `inu send` is saved, and `inu history` lists the saved entries.**
  *Needs:* M2.
  - A SQLite WAL store in Core. Verify Microsoft.Data.Sqlite works under NativeAOT (use the 10.0.x line that tracks .NET 10; 11.0.0 is current at setup) and record the decision. Add it (and its native dependencies) to `CoreAllowedPackages` (decision 24).
  - The filesystem abstraction Core uses for body files, and the architecture rule that goes with it: Core touches `System.IO.File`, `Directory`, `FileInfo`, `DirectoryInfo`, and `FileStream` only inside that abstraction's implementation. M0 left this rule for M3 because the abstraction's shape is M3's to design.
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
  - *Decided (decision 26):* the GUI is `INU` at the install root and `inu` is in a `bin/` subfolder on the PATH (`INU.exe` and `bin\inu.exe` on Windows).
  - The Windows console paths M2 couldn't exercise on Linux: `inu` turns on virtual-terminal processing for colour (`WindowsConsole`), Ctrl+C reaches it through `PosixSignal.SIGINT`, and non-ASCII JSON pretty-printed to a console on a legacy code page (437, 1252) shows as mojibake, as curl's output does. Check the first two, and apply the answer to open question Q8 (switching the console to UTF-8 output while `inu` runs).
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
  - *Decided (decision 26):* `inu` lives in `bin/` beside the GUI, so on Windows the launch command finds `INU.exe` in the parent of `inu`'s own directory; on macOS it uses `open -a INU --args …` as PLAN says.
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
  The GUI's paste-a-curl action uses the M2 curl parser, which lives in `Inu.Cli` today (see open question Q7).

  *Acceptance:*
  - Fixture tests for each format cover headers, bodies, auth, and variables.
  - Anything that can't be converted is listed in an import report instead of being silently dropped.

---

## Done

- M0 Bootstrap: SDK 10.0.115 pinned, `make check`/`format`/`run`/`run-cli`/`publish-aot`, architecture tests over IL metadata, `inu --version`, an empty Avalonia 12 window, CI on (21–25).
- M2 `inu send`: hand-routed commands, the curl-subset parser and curl's default headers, PLAN §4.3's output rules (pretty JSON on a TTY, the binary guard, `-i`/`-v` on stderr, `--json`), exit codes 0/1/2/3/130, 158 curl options refused by name, `fixtures/curl` (31–34).
- M1 Request engine: Core's own HTTP/1.1 engine over sockets and `SslStream` (header case, order, and duplicates exact; nothing added), hand-parsed URLs, curl-style redirects, gzip/deflate/br, full timing, timeouts and cancellation as values; shared `Inu.Testing` Kestrel and raw-socket fixtures; architecture tests fixed for `inu`/`INU` (27–30).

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
