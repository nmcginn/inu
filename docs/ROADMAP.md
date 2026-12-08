# Roadmap

The backlog for the nightly loop. Tasks are in priority order: take the first unchecked task whose **Needs** have all merged and that is not waiting on an open question.

Each task lists acceptance criteria. A task is done when they hold, tests cover them, and `make check` passes. In the same PR, move it to **Done** as one line naming what landed and its decision numbers. The PR and `docs/DECISIONS.md` hold the detail, so this file stays short.

If a task is larger than one PR, land the smallest **complete** slice (one the maintainer meets as a finished change), tick nothing, and split the rest into new tasks here. Split only at a seam: a surface this PR does not touch, or a decision the maintainer should make first. An entry that exists only because the last change stopped short of the bar in `CLAUDE.md` is unfinished work, not a follow-up, and it belongs in the PR that raised it.

---

## Status

Update this at the end of every session.

- Current: M0 to M3 are built; M3 (the history store and `inu history`) is in review. Every `inu send` is saved to a SQLite store shared by both front ends, and `inu history` lists it.
- Next up: M14, proxy support, then M16, the OS secret stores.
- Open PRs waiting on review: M3 history store.
- For the maintainer: two new questions, Q1 (which headers are secret by default) and Q2 (how the user opts into keeping bodies over 8 MB). Neither blocks the next task.
- Until M16 lands, history keeps a sensitive header's name but never its value (decision 51): nothing secret is written, and an entry sent with `Authorization` can't be re-sent as it was.
- Proxy support (M14) is scheduled right after M3, per the maintainer; move it earlier if it is needed sooner.
- For the maintainer, not blocking: the empty AOT window idles at about 115 MB RSS on linux-x64 under Xvfb, against a 120 MB budget (decision 23). Linux isn't a target, so M6's Windows and macOS numbers are the real test, but it is worth knowing now.
- For the maintainer, not blocking: the nightly routine's environment needs no extra hosts, because the session-start hook installs the .NET SDK from Ubuntu's archive (decision 20). If a run's hook log says that failed, add `dot.net` and `builds.dotnet.microsoft.com` to the routine environment's allowed hosts so the `dotnet-install.sh` fallback can run.

## Open questions for the maintainer

Questions the loop could not answer without guessing at behaviour, architecture, or the plan. Each names the task it blocks. When the maintainer answers, record the answer in `docs/DECISIONS.md`, add a *Decided* note to the task, and delete the question here. Number them (Q1, Q2, …) so an answer can be as short as "Q2: C"; numbers are only labels for the current list.

**Q1. Which headers are secret by default, and how does a CLI user mark one?** PLAN §4.3 names `Authorization`, `Cookie`, `Proxy-Authorization`, "and any header the user marks sensitive". M3 treats exactly those three as secret (decision 51), but mid-incident traffic often carries keys in `X-Api-Key`, `X-Auth-Token`, `Api-Key`, or `X-Amz-Security-Token`, which are saved in plain text today, and responses carry session tokens in `Set-Cookie`, saved as received. Options: (A) keep the three; marking more waits for the GUI's settings. (B) Add a fixed list of common key headers to the default, and `Set-Cookie` on responses. (C) B, plus a CLI way to mark more, such as `INU_SENSITIVE_HEADERS=X-Foo,X-Bar`. *Recommendation:* B now (it is a list in `SensitiveHeaders`, and a false positive costs only a re-typed value), with the GUI setting as the way to add more. Blocks nothing; the next session after an answer does it.

**Q2. How does the user opt into keeping bodies over 8 MB?** PLAN §4.4 truncates bodies over 8 MB "unless the user opts into keeping them in full". Core has the switch (`HistoryStoreOptions.KeepFullBodies`, decision 49); nothing sets it yet. Options: (A) a GUI setting, read by the CLI from the same place, once M4 has settings; (B) an environment variable such as `INU_HISTORY_FULL_BODIES=1`; (C) a per-send flag (`inu send --save-full-body`). *Recommendation:* A, since this is a standing preference rather than a per-request one, and the GUI is where large bodies get looked at; B as a stopgap only if it is wanted before M4. Blocks nothing.

---

## Open

### M14: Proxy support

- [ ] **Send through an HTTP proxy, the way curl does.**
  *Needs:* M2. *Scheduled by the maintainer (decision 35):* proxies are needed early, so this sits right after M3.
  - The engine: for an `http://` URL, send the request to the proxy with an absolute-form request target (`GET http://host/path HTTP/1.1`); for `https://`, open a `CONNECT host:port` tunnel, then do TLS to the origin through it. Each is recorded and timed like any other phase, and `-v` shows the `CONNECT` exchange.
  - The CLI, as curl does it: `-x/--proxy <[scheme://][user:password@]host[:port]>`, `--noproxy <hosts>`, `-U/--proxy-user <user:password>`, and the environment variables curl reads: `http_proxy` (lowercase only, as curl, because `HTTP_PROXY` can be set by a CGI request), `https_proxy`/`HTTPS_PROXY`, `ALL_PROXY`/`all_proxy`, and `no_proxy`/`NO_PROXY`. Precedence as in curl: `-x` over the environment, and `--noproxy` over `no_proxy`.
  - Proxy credentials go in `Proxy-Authorization`, treated as a secret everywhere (redacted in `--json-result`, never in history, shown only by `-v`).
  - SOCKS proxies (`socks4://`, `socks5://`, `--socks5`) are refused by name until scheduled.
  - Out of scope here: the GUI's proxy settings, and whether the GUI should follow the operating system's proxy configuration (as browsers do, and curl doesn't). Raise that as a question when the GUI work reaches it.

  *Acceptance:*
  - Against an in-process proxy fixture on loopback: an `http://` request arrives at the proxy in absolute form with its headers byte-identical to a direct send; an `https://` request tunnels with `CONNECT` and reaches the HTTPS fixture; a `407` from the proxy is reported as the response, with a message that names the proxy, and is never retried silently.
  - `no_proxy` and `--noproxy` matching follows curl: exact host, domain suffix, `*`, IP literals, and ports.
  - The precedence between `-x`, each environment variable, and `--noproxy` is covered case by case.
  - No proxy password appears in `--json-result`, stderr (without `-v`), or error messages.
  - `make publish-aot` stays warning-free, and a direct send costs no more than before (no proxy lookup work when none is configured).

### M16: OS secret stores

- [ ] **Keep secret header values in Keychain on macOS and DPAPI on Windows, so history entries sent with them can be re-sent.**
  *Needs:* M3. Split from M3 (decision 51) because neither store can be run or tested on the Linux machine the nightly loop builds on.
  - An `ISecretStore` over Keychain (Security.framework's `SecItemAdd`, `SecItemCopyMatching`, `SecItemDelete`, through `LibraryImport`, no reflection) and one over DPAPI (`CryptProtectData`, current-user scope, with the ciphertext in a table beside the history it belongs to). Both front ends pick the platform's store; Linux keeps `UnavailableSecretStore`.
  - A CI job on a macOS and a Windows runner that runs the secret store tests against the real store (this task can't wait for M6's matrix).

  *Acceptance:*
  - On each platform, a value stored by `inu` reads back in a second process, and is gone after its entry is pruned.
  - A locked or denied store (Keychain access refused, DPAPI failing) withholds the value with the same warning as today and never writes it anywhere else.
  - The secrets scan over the history directory still finds nothing, and no secret appears in an error message.
  - `inu send`'s cold overhead stays within PLAN §4.9 with the store in use; the PR reports the measured cost of one store write.

### M4: GUI first slice

- [ ] **A desktop window for sending requests and browsing history, including requests sent from the CLI.**
  *Needs:* M3.
  - The request editor: method, URL, a headers grid, and a body editor (AvaloniaEdit with the JSON grammar).
  - The response pane: status, headers, timing, and body.
  - A history sidebar fed by the store, polling `data_version`.
  - Opening a history entry into a tab, ready to edit and re-send.
  - Ctrl/Cmd+Enter sends.
  - An entry whose secret header values were withheld (decision 51, until M16) opens with those headers present and empty, for the user to fill in before re-sending.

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
  The GUI's paste-a-curl action uses the M2 curl parser. *Decided (decision 41):* this task moves `SendArguments`, `RequestBuilder`, and `SendOptionTable` into `Inu.Core`, with `@file` and `@-` reads behind an injected abstraction, and updates `CLAUDE.md` and the architecture tests.

  *Acceptance:*
  - Fixture tests for each format cover headers, bodies, auth, and variables.
  - Anything that can't be converted is listed in an import report instead of being silently dropped.

---

## Done

- M3 History store: SQLite WAL shared by both front ends (Microsoft.Data.Sqlite 10.0.15, AOT-clean), content-addressed bodies with the 256 KB and 8 MB rules, retention caps, sensitive values withheld behind `ISecretStore`, `IFileSystem` and its IL-checked rule, every `inu send` saved after printing, `inu history` with filters and `--json`, `bench/Inu.Bench` (48–54).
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
- Extracting response values into variables (`{{login.body.token}}`)
- A collection runner for CI (`inu run` over a folder, with assertions)
- A TUI front end over the same Core (Terminal.Gui v2)
- Themes, a high-contrast mode, and shiba mascot states for loading, error, and empty
