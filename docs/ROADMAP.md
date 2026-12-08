# Roadmap

The backlog for the nightly loop. Tasks are in priority order: take the first unchecked task whose **Needs** have all merged and that is not waiting on an open question.

Each task lists acceptance criteria. A task is done when they hold, tests cover them, and `make check` passes. In the same PR, move it to **Done** as one line naming what landed and its decision numbers. The PR and `docs/DECISIONS.md` hold the detail, so this file stays short.

If a task is larger than one PR, land the smallest **complete** slice (one the maintainer meets as a finished change), tick nothing, and split the rest into new tasks here. Split only at a seam: a surface this PR does not touch, or a decision the maintainer should make first. An entry that exists only because the last change stopped short of the bar in `CLAUDE.md` is unfinished work, not a follow-up, and it belongs in the PR that raised it.

---

## Status

Update this at the end of every session.

- Current: M0 to M4 and M14 are merged; M5 is in review. The response pane now pretty-prints JSON (with Raw), previews 2 MB of large bodies with Load full, decodes every common charset, shows binary bodies as hex with Save to file, and stays under the 50 ms bar for a 20 MB body (decisions 66 to 68).
- Next up: M19, spilling large response bodies to disk (the part of PLAN §4.5 M5 split off, decision 66), so that M6's footprint baselines measure the finished pipeline; then M6.
- Open PRs waiting on review: M5.
- No questions are open.
- For the maintainer, not blocking: the AOT window idles above the 120 MB budget on linux-x64 under Xvfb: 129 to 138 MB when M4 measured it, and 152 MB on `master` and 153 MB with M5 on the container M5 ran on; about 46 MB is Mesa's software OpenGL, which a real GPU driver replaces. Linux isn't a target, so M6's Windows and macOS numbers are the real test; decision 23 names the Fluent theme as the first thing to try if they miss.
- For the maintainer, not blocking: M4's sidebar stall test fails now and then on this container, on `master` as well (2 of 5 runs alone, at 56 and 67 ms): garbage collection pauses (decision 68). If CI starts failing on it, that is the cause, not a regression.
- For the maintainer, not blocking: the nightly routine's environment needs no extra hosts, because the session-start hook installs the .NET SDK from Ubuntu's archive (decision 20). If a run's hook log says that failed, add `dot.net` and `builds.dotnet.microsoft.com` to the routine environment's allowed hosts so the `dotnet-install.sh` fallback can run.

## Open questions for the maintainer

Questions the loop could not answer without guessing at behaviour, architecture, or the plan. Each names the task it blocks. When the maintainer answers, record the answer in `docs/DECISIONS.md`, add a *Decided* note to the task, and delete the question here. Number them (Q1, Q2, …) so an answer can be as short as "Q2: C"; numbers are only labels for the current list.

None right now.

---

## Open

### M19: Response bodies spill to disk

- [ ] **A response body over 8 MB is buffered in a temporary file, not in memory (PLAN §4.5's buffering).**
  *Needs:* M5.
  Split from M5 (decision 66): it changes the engine's response reading (`ResponseReader`, `ContentDecoder`), the CLI's output path, and the history save, which M5 doesn't touch, and M5's measured footprint (227 MB after opening a 21 MB response) is inside the budget without it. The body becomes a type that is either bytes or a file; the CLI streams it to stdout or `-o`, history hashes and copies it, and the GUI's `BodyPresenter` reads what it shows from it. Temporary files go through `IFileSystem`, are deleted when the tab or send that owns them goes, and any left by a crash are removed at the next start.

  *Acceptance:*
  - A 200 MB response sent from the CLI and from the GUI never holds more than 8 MB of it in memory at once (measured peak working set), and piped stdout stays byte-identical.
  - History saves and re-opens such a body exactly as before; the 8 MB cut and `KeepFullBodies` behave as in decision 49.
  - Cancelling mid-download, a full disk, and an unwritable temp directory each give a message, never a crash, and leave no file behind.
  - No measurable change to `inu send`'s cold time for a small body.

### M6: Release builds and footprint harness

- [ ] **AOT builds of both binaries for win-x64, osx-arm64, and osx-x64 from CI, with a footprint report.**
  *Needs:* M5.
  - A CI matrix on Windows and macOS runners, since NativeAOT can't cross-compile between operating systems.
  - Unsigned artifacts: `inu` plus the GUI, as an `.app` bundle on macOS.
  - *Decided (decision 44):* artifacts are unsigned; code signing is under Ideas as later polish.
  - *Decided (decision 26):* the GUI is `INU` at the install root and `inu` is in a `bin/` subfolder on the PATH (`INU.exe` and `bin\inu.exe` on Windows).
  - The Windows console paths M2 couldn't exercise on Linux: `inu` turns on virtual-terminal processing for colour (`WindowsConsole`), Ctrl+C reaches it through `PosixSignal.SIGINT`, and non-ASCII JSON pretty-printed to a console on a legacy code page (437, 1252) shows as mojibake, as curl's output does. Check the first two, and build decision 42: while `inu` runs on a Windows console, set its output code page to UTF-8 and restore the original on exit.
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
  *Needs:* M4.
  *Decided (decision 43):* Bruno's OpenCollection YAML, read through a collection-format interface that `.bru` (M15) implements later.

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

### M15: Bruno `.bru` collections

- [ ] **Read and write classic `.bru` collections too.**
  *Needs:* M9. *Decided (decision 43):* YAML comes first; `.bru` follows behind the same collection-format interface.

  *Acceptance:*
  - Every `.bru` fixture collection (pinned to a named Bruno version) parses, and round-trips byte for byte, including blocks INU doesn't understand.
  - Everything M8 and M9 accept for YAML collections holds for `.bru` collections: located errors, saving one request changes one file, promoted history entries, and secrets written as variable references.

### M10: Variables, environments, and `inu run`

- [ ] **`{{variables}}` resolve across scopes. `inu run` sends saved requests with an environment.**
  *Needs:* M9.
  - The resolution chain, an environment switcher in the GUI, and highlighting of undefined variables.
  - `inu run <file> --env <name>`, which follows the same output rules and exit codes as `inu send`.

  *Acceptance:*
  - Tests cover scope precedence, undefined variables (with the warning), cycles (reported, never looped), and nested references.
  - `inu run` and the GUI send identical requests for the same file and environment.
  - Secret values never appear in any written collection file. History keeps the requests they resolve into as sent (decision 51).

### M11: Auth

- [ ] **Basic, Bearer, API key, and OAuth2 client credentials, in both front ends.**
  *Needs:* M10.
  - Auth is set per request and can be inherited from a folder or the collection.
  - OAuth2 client-credentials tokens are cached until they expire.
  - The CLI already has `-u`. This milestone adds `--bearer` and `--oauth2-profile <name>`.

  *Acceptance:*
  - The echo fixture verifies the auth header and API-key placement.
  - A fake token endpoint verifies token fetch, caching, and refresh on expiry.
  - Tokens are never written to collection files and are redacted from `--json-result` (decision 51, and M10's rules).

### M12: GraphQL (GUI)

- [ ] **Write GraphQL with schema-aware completion and validation.**
  *Needs:* M10, plus the AOT check on `HotChocolate.Language`. If that check fails, record the alternative in DECISIONS before building. The query editor needs GraphQL highlighting, which AvaloniaEdit doesn't ship: choose between `AvaloniaEdit.TextMate` (about 7 MB and 10 MB of idle memory, decision 57) and a small hand-written definition, and record why.

  *Acceptance:*
  - Against the in-process Hot Chocolate fixture, completion suggestions are asserted at fixed cursor positions: root fields, nested fields, arguments, enum values, and fragment spreads.
  - Invalid queries show inline errors with positions.
  - The introspection cache is keyed by endpoint and environment.

### M13: Import

- [ ] **Bring in Postman v2.1 and Insomnia exports, and paste a curl command into the GUI.**
  *Needs:* M9.
  The GUI's paste-a-curl action uses the M2 curl parser. *Decided (decision 41):* this task moves `SendArguments`, `RequestBuilder`, and `SendOptionTable` into `Inu.Core`, with `@file` and `@-` reads behind an injected abstraction, and updates `CLAUDE.md` and the architecture tests.

  *Acceptance:*
  - Fixture tests for each format cover headers, bodies, auth, and variables.
  - Anything that can't be converted is listed in an import report instead of being silently dropped.

### M17: The CLI honours the GUI's keep-full-bodies setting

- [ ] **`inu send` keeps bodies over 8 MB whole when the GUI's setting says so.**
  *Needs:* M4. *Decided (decision 64):* the CLI reads `settings.json`, and `INU_HISTORY_FULL_BODIES`, when set and not empty, overrides it for a run.
  `SettingsStore` (decision 58) is already in Core; the CLI reads it where it reads `INU_HISTORY_FULL_BODIES` today.

  *Acceptance:*
  - With the setting on, a send saves a body over the cut-off whole; with it off, cut.
  - `INU_HISTORY_FULL_BODIES=0` keeps the cut with the setting on, and `INU_HISTORY_FULL_BODIES=1` keeps bodies whole with it off; empty or unset defers to the file.
  - A missing or damaged settings file never fails a send or changes its output; a damaged one gives at most one warning line.
  - The cold-send cost of reading the file is measured against PLAN §4.9 and recorded.

### M18: Proxy support in the GUI

- [ ] **The GUI sends through the same proxy the CLI would, or the one set in its settings.**
  *Needs:* M4, M14. *Decided (decision 63):* the CLI's proxy variables with the CLI's precedence and `no_proxy` matching, overridden by a proxy field in settings, as `-x` overrides them.
  - Moves the CLI's proxy resolution (`ProxyEnvironment`, decision 56) into Core, so both front ends share one implementation; updates `docs/ARCHITECTURE.md`.
  - A proxy field in the settings flyout, saved in `settings.json`; empty means "use the environment".

  *Acceptance:*
  - With `https_proxy` or `http_proxy` in the GUI's environment, a send goes through `LoopbackProxy`, and an address in `no_proxy` goes direct, exactly as `inu send` does with the same environment (the same cases run against both front ends).
  - The settings field overrides the environment, and a request sent through it records the proxy in history as the CLI's do.
  - A history entry sent through a proxy from the CLI is re-sent through the proxy the GUI resolves now, not the one recorded.
  - A 407 or a refused `CONNECT` shows the same message the CLI prints, naming the proxy and never its password.
  - The response pane's timing table shows the tunnel phase when there is one.

---

## Done

- M5 Large and awkward responses: Core's body pipeline (`BodyPresenter`, the CLI's formatter shared as `JsonFormatter`), pretty by default with Raw, 2 MB previews and Load full up to 200,000 lines, charsets by BOM then label then UTF-8, a `hexdump -C` view and Save to file, per-line JSON colouring, documents loaded in slices, AvaloniaEdit's text area without its `Document.Text` watermark binding, large pastes kept out of the request editor, `BodyPresenterBenchmarks` (66–68).
- M4 GUI first slice: request editor with every header a row (Host and Content-Length following the request), response pane, live history sidebar over `PRAGMA data_version`, history entries reopened and re-sent byte for byte, Ctrl/Cmd+Enter, the keep-full-bodies setting in `settings.json`, the dispatcher-stall probe (57–62).
- M14 Proxy support: absolute form for http://, `CONNECT` tunnels for https://, `-x`/`--noproxy`/`-U` and curl's proxy variables with curl's precedence and `no_proxy` matching, 407s reported naming the proxy, `TunnelFailed`, proxies and tunnels in `-v`/`-i`/`--json-result`/history, `LoopbackProxy` (56).
- M3 History store: SQLite WAL shared by both front ends (Microsoft.Data.Sqlite 10.0.15, AOT-clean), content-addressed bodies with the 256 KB and 8 MB rules, retention caps, requests kept exactly as sent (secret headers included, by the maintainer's decision), `INU_HISTORY_FULL_BODIES`, `IFileSystem` and its IL-checked rule, every `inu send` saved after printing, `inu history` with filters and `--json`, `bench/Inu.Bench` (48–55).
- M0 Bootstrap: SDK 10.0.115 pinned, `make check`/`format`/`run`/`run-cli`/`publish-aot`, architecture tests over IL metadata, `inu --version`, an empty Avalonia 12 window, CI on (21–25).
- M2 `inu send`: hand-routed commands, the curl-subset parser and curl's default headers, PLAN §4.3's output rules (pretty JSON on a TTY, the binary guard, quiet stderr with `-i`/`-v` on request, `--json-result`), `-H` lines sent as typed, `-X` and the user's headers kept across redirects as in curl, exit codes 0/1/2/3/130, curl options outside the subset refused by name, `fixtures/curl` (31–40, 45–46).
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
- Copy as cURL, and code generation
- curl's `--json <data>` in `inu send` (a JSON body with `Content-Type` and `Accept: application/json`; refused by name until then, decision 37)
- Code signing for release artifacts: an Apple Developer ID and a Windows signing certificate, added to CI (decision 44)
- Following the operating system's proxy settings and PAC files in the GUI (the option decision 63 passed over)
- Proxies beyond plain HTTP: SOCKS (`socks5://`, `--socks5`), HTTPS proxies (`https://`, with `--proxy-insecure` and `--proxy-cacert`), `-p/--proxytunnel`, `--proxy-header`, and proxy auth other than Basic. Each is refused by name until then (decision 56).
- Extracting response values into variables (`{{login.body.token}}`)
- A collection runner for CI (`inu run` over a folder, with assertions)
- A TUI front end over the same Core (Terminal.Gui v2)
- Themes, a high-contrast mode, and shiba mascot states for loading, error, and empty (the artwork is in `assets/mascot/`, decision 65)
