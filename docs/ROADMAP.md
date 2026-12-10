# Roadmap

The backlog for the nightly loop. Tasks are in priority order: take the first unchecked task whose **Needs** have all merged and that is not waiting on an open question.

Each task lists acceptance criteria. A task is done when they hold, tests cover them, and `make check` passes. In the same PR, move it to **Done** as one line naming what landed and its decision numbers. The PR and `docs/DECISIONS.md` hold the detail, so this file stays short.

If a task is larger than one PR, land the smallest **complete** slice (one the maintainer meets as a finished change), tick nothing, and split the rest into new tasks here. Split only at a seam: a surface this PR does not touch, or a decision the maintainer should make first. An entry that exists only because the last change stopped short of the bar in `CLAUDE.md` is unfinished work, not a follow-up, and it belongs in the PR that raised it.

---

## Status

Update this at the end of every session.

- Current: M0 to M9, M14, M15, M17 to M25, and light and dark themes (decision 119) are merged. In review: M10 in Core and the CLI, `{{variables}}` filled in as Bruno's CLI fills them, environments, and `inu run` (decision 123). CI tests, builds, packages, and measures Linux on every pull request, and Windows too on every push to `master` and by hand (decision 116); macOS is checked on the maintainer's Mac (decisions 113, 116). It attaches unsigned builds to each run (decisions 72 to 75, 93). Only functional failures fail CI: timings, the performance tests (`make perf`), and the footprint are reported on each run's summary page and as warnings (decision 93). The first measured footprint (decision 73): the idle GUI is 80 MB on Windows, 70 MB on Intel macOS, and 126 MB on Apple silicon; every other budget holds on every platform.
- Next up: M26 (environments in the desktop app).
- Open PRs waiting on review: M10, variables and `inu run` (decision 123).
- For the maintainer, from M10: variable scopes are built in Bruno's order (request, folder, environment, collection), not PLAN §4.6's (Q2), and there are no global variables yet (Q3). Like decisions 118 and 121, Bruno's rules were read from its published source, not seen running; `bru-orders-api` and `orders-api` with `--env local` is the quickest look (`inu run fixtures/bruno/orders-api/users/get-user.yml --env local -v` against anything on port 8080).
- For the maintainer, from M25 (merged): `omitHeaders` is written as filestore 0.15.0 and `jsonToBru` write it, read from their source, not seen running. `fixtures/bruno/saved/No defaults.yml` and `No Accept.yml`, and their `.bru` twins in `bru-saved/`, are the check: open and save them in Bruno and `git diff` should be empty; sent to a server that echoes its headers, Bruno should send neither User-Agent nor Accept for `No defaults`.
- For the maintainer, from M23 (merged): INU's `.bru` writer follows `@usebruno/lang` 0.42.0's `jsonToBru` source; the session couldn't run Bruno. `fixtures/bruno/bru-saved/` is the check: open it in Bruno, save each request, and `git diff` should be empty (fixtures/bruno/README.md). Worth a look while there: a request created in INU's sidebar, and one edited and saved in an INU tab, opened in Bruno. The one choice made without Bruno's word is the settings a new `.bru` request gets (`encodeUrl`, `timeout`, `followRedirects`, `maxRedirects`, as `bru-orders-api` has them).
- For the maintainer, from M24 (merged): Bruno's `omitHeaders` was read from `@usebruno/common` 0.28.0's source, not seen running. A request in Bruno that leaves out User-Agent and Accept, sent to a server that echoes its headers, is the check; INU's tab for the same file should show both struck through.
- For the maintainer, from the themes: whether the title bar follows the chosen theme on Windows and macOS (Avalonia sets it from the window's theme; the headless tests can't see it), and how the palette and the shiba accent look on your screens. `ThemeTests` keeps frames of both themes under `INU_TEST_FRAMES`.
- For the maintainer, from M15: `fixtures/bruno/bru-orders-api` is `orders-api` as Bruno writes `.bru`, written by hand from Bruno's serializer source because the session couldn't run Bruno's packages. Opening it in Bruno and saving each request should change nothing on disk (as decision 86 did for YAML); any diff is Bruno's truth.
- For the maintainer, from M9's Save: a file INU saves is a Bruno file changed in its own text. Saving one of `fixtures/bruno/orders-api`'s requests in INU and opening it in Bruno is the check decision 91 asked for, for an edited file; Bruno's own parameters-and-URL behaviour was read from its source, not seen running (decision 117).
- For the maintainer, from M9's bodies under `data/` (merged): `fixtures/bruno/saved/` has two requests whose bodies are under `data/`. Opening `saved/` in Bruno is the check decision 107 asked for: whether they send their files, and how Bruno shows `data/`, which holds no requests (Bruno's CLI treats it as an empty folder).
- For the maintainer, from `inu save` (merged): `fixtures/bruno/saved/` holds the files INU writes for eleven awkward requests; opening and saving them in Bruno should change nothing (decision 91).
- **For the maintainer, M7:** `inu open` brings a running INU to the front with `Activate()`, and on Windows `inu` first lets it (`AllowSetForegroundWindow`). Neither has been seen on a real desktop; Windows may flash the taskbar button instead. The go/no-go run is the place to try it (decision 81).
- Three questions are open: Q1, whether closing a collection tab with unsaved edits asks first; Q2, the order of variable scopes (built as Bruno's); and Q3, where global variables come from, which blocks only M26's global scope.
- **For the maintainer: M6's go/no-go.** Run the artifacts on the oldest machines: the GUI against Bruno, the CLI against curl. The **Artifacts** section of a CI run on `master` has `inu-win-x64`; for macOS, `make package RID=osx-arm64` on a Mac (`RID=osx-x64` on an Intel one; decision 116). The README says how to open them unsigned.
- Reported, not chased (decision 102): the idle GUI was over the 120 MB budget on Apple silicon's runner (122.8 to 126.2 MB, 125.4 MB on its last run, on macOS 26, against 70 to 85 MB on Intel macOS and 80 MB on Windows). CI no longer measures Apple silicon (decision 113); `make footprint` on the maintainer's Mac does, against `bench/footprint/osx-arm64.json`. Linux under Xvfb isn't held to it (decision 103).
- For the maintainer, not blocking: the UI-stall tests run on every platform and are reported, not gated (decision 93), at five times the 50 ms bar on CI's slow runners (decision 80). Their timelines say how much of each stall was a garbage-collection pause, and whether the probe's own thread stopped too (the runner, not INU). A stall over the bar is a warning on the run: worth reading, because work moved onto the UI thread shows there first.
- For the maintainer, not blocking: the nightly routine's environment needs no extra hosts, because the session-start hook installs the .NET SDK from Ubuntu's archive (decision 20). If a run's hook log says that failed, add `dot.net` and `builds.dotnet.microsoft.com` to the routine environment's allowed hosts so the `dotnet-install.sh` fallback can run.

## Open questions for the maintainer

Questions the loop could not answer without guessing at behaviour, architecture, or the plan. Each names the task it blocks. When the maintainer answers, record the answer in `docs/DECISIONS.md`, add a *Decided* note to the task, and delete the question here. Number them (Q1, Q2, …) so an answer can be as short as "Q2: C"; numbers are only labels for the current list.

- **Q1. Closing a collection tab with unsaved edits** (from M9's Save, decision 117). A collection tab now marks unsaved edits with a dot, but closing it (or INU) drops them without asking, as every INU tab's edits are dropped today. Bruno asks.
  - A: ask, in a panel over the window like "Save to collection" (Save, Don't save, Cancel), for a tab and for quitting with such tabs open.
  - B: close without asking, as today; the dot is the only warning.
  - C: keep unsaved collection tabs across a restart, as their own state, and never ask.
  Recommendation: A, since a collection tab's edits are meant for a shared file and are easy to lose; history tabs stay as they are. It blocks no scheduled task; the answer becomes a small task of its own.
- **Q2. The order of variable scopes** (from M10, decision 123). PLAN §4.6 lists "request, then folder, then collection, then environment, then global". Bruno's CLI fills variables in as request, then folder, then environment, then collection, then global: an environment overrides the collection's value. With PLAN's order, a collection that sets `baseUrl: http://localhost:8080` as a default, which an environment overrides for staging, would send to localhost from every environment in INU and to staging in Bruno.
  - A: Bruno's order, as built, amending PLAN §4.6.
  - B: PLAN's order as written; INU then sends such collections differently from Bruno, and a note would say so.
  Recommendation: A, for priority 4 (the same collection means the same request in INU and in Bruno). Built as A; B is a two-line change. It blocks nothing.
- **Q3. Where global variables come from** (from M10, decision 123). PLAN §4.6's last scope is "global", below the collection. Bruno 4 keeps global environments in a workspace's `environments/` folder (`bru run --global-env <name> --workspace-path <dir>`); earlier Bruno kept them in its app's own storage. INU has neither a workspace nor globals today.
  - A: INU's own global variables, kept in INU's database (decision 100), edited in the desktop app (M26), and read by `inu run`.
  - B: Bruno's workspace global environments: `inu run --global-env <name> --workspace <dir>`, and a workspace folder chosen in the window.
  - C: none until someone asks; "global" leaves PLAN §4.6.
  Recommendation: A, since it serves both front ends without a workspace concept; B can follow if INU users share Bruno workspaces. It blocks only M26's global scope.

---

## Open

### M26: Environments in the desktop app

- [ ] **Choose an environment for a collection in the window, see what isn't set before sending, and keep secret values in INU.**
  *Needs:* M10 (Core and the CLI, decision 123).
  - An environment switcher per open collection (its `environments/`, and "No environment"), kept with the other settings, applied to every tab of that collection. A collection tab already sends its request's, folders', and collection's variables filled in (decision 123); this adds the environment, and `{{process.env.NAME}}` from the environment INU was started in, after the collection's `.env`, as `inu run` reads it.
  - Highlighting of undefined variables in the URL, header rows, and body before sending (PLAN §4.6), worked out off the UI thread as the tab is edited.
  - Secret variables' values typed in INU, kept in INU's database as typed (decision 100), used by the tab and by `inu run`, which today sends a secret without a value empty and says to give it with `--env-var`.
  - The global scope, once Q3 is answered.

  *Acceptance:*
  - `inu run` and the GUI send identical requests for the same file and environment, on the echo fixture, byte for byte, secrets included.
  - The highlighting marks exactly the references `VariableResolver` reports as undefined, for each of the request's fields, and a stall test holds it under the 50 ms bar on a large body.
  - History keeps the requests secret values resolve into as sent (decision 51). *Decided (decisions 100, 101):* there is no OS secret store in the MVP; secret values are kept in plain text in INU's database, and may appear in written collection files.

### M11: Auth

- [ ] **Basic, Bearer, API key, and OAuth2 client credentials, in both front ends.**
  *Needs:* M10, whose `VariableResolver` fills in the auth fields.
  - Auth is set per request and can be inherited from a folder or the collection.
  - OAuth2 client-credentials tokens are cached until they expire.
  - The CLI already has `-u`. This milestone adds `--bearer` and `--oauth2-profile <name>`.

  *Acceptance:*
  - The echo fixture verifies the auth header and API-key placement.
  - A fake token endpoint verifies token fetch, caching, and refresh on expiry.
  - Tokens are never written to collection files and are redacted from `--json-result` (decision 51, and M10's rules).

### M12: GraphQL (GUI)

- [ ] **Write GraphQL with schema-aware completion and validation.**
  *Needs:* M10 and M26 (the introspection cache is keyed by environment), plus the AOT check on `HotChocolate.Language`. If that check fails, record the alternative in DECISIONS before building. The query editor needs GraphQL highlighting, which AvaloniaEdit doesn't ship: choose between `AvaloniaEdit.TextMate` (about 7 MB and 10 MB of idle memory, decision 57) and a small hand-written definition, and record why.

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

- M10 Variables and `inu run`, in Core and the CLI: `{{variables}}` filled in as Bruno's CLI fills them (request, folders, environment, collection; nested, typed, object paths, `process.env` from `.env` and the environment), what can't be (undefined, loops, generated values, empty secrets) sent as written and said; environments in both formats with `extends`; `inu run <file> --env <name> --env-var <name=value>` with `inu send`'s output, exit codes, and history; collection tabs sending the same. The desktop app's environments are M26 (123).
- M25 Saving an entry sent without INU's defaults: `inu save` and "Save to collection" name User-Agent and Accept in Bruno's `omitHeaders` when the entry went without them, written as filestore writes it in YAML and `jsonToBru` in `.bru`, so the saved request sends what was sent with nothing to say; `fixtures/bruno/saved` and `bru-saved` gain the cases (122).
- M23 Bruno `.bru` collections (write): a new request file as `jsonToBru` writes it (`BruWriter`); create, rename, move, a tab's Save, `inu save`, and "Save to collection" into `.bru`, each changing one file in its own text, rows aligned, blocks added in Bruno's order (`BruEdits`); what a `.bru` file can't hold refused by name, or a text body Bruno can't keep saved under `data/` (`BruLimits`); every `.bru` fixture round-trips through each edit; `fixtures/bruno/bru-saved` (121).
- M24 Bruno's `omitHeaders`: read from both formats as Bruno reads them (YAML's string items, `.bru`'s lists and their merges); INU's User-Agent and Accept left out as unticked rows with a note naming the setting, a header the request sets kept, Host and the body's Content-Type kept as Bruno keeps them, Content-Length kept with a note; struck through among a collection tab's read-only rows; Save leaves the setting as written (120).
- Themes, at the maintainer's request: light and dark, following the system by default or always one, chosen under Settings → Appearance and kept with the other settings, applied at once and before the window first shows; a palette of INU's own (warm surfaces, the shiba's orange as the accent, methods and statuses in their colours, a status pill, JSON in each theme's colours, banners and selection that read in both), Fluent's compact density, and every text colour held to WCAG AA by a test (119).
- M15 Bruno `.bru` collections (read): a hand-written reader pinned to `@usebruno/lang` 0.42.0's grammars, quirks included, and `filestore` 0.15.0's reading (blocks merged in order, the body the method block names, Bruno's coercions); located errors for what Bruno can't read or would drop; `bruno.json` and `collection.bru` at the root, the walk shared with YAML (`DirectoryLayout`), changes outside INU seen; `fixtures/bruno/bru-*`, `orders-api` written as `.bru` and sending exactly as its YAML twin; read-only until M23, every write refused and the window's New, Rename, Move, Save, and "Save to collection" off for it (118).
- M9 Bruno collections (write), and saving from history: new request files written as Bruno writes them (91); `inu save` and the GUI's "Save to collection", a history entry as it was sent, with every difference said and secret headers as variables (92, 94, 108), and a body that isn't text under the collection's `data/` (107, 112); create, rename, and move, one file each (95); reload on change outside INU (96, 111); a collection tab that edits the request as its file holds it, the rest read-only above, parameters in step with the URL, the body by type, and Ctrl+S saving only what changed, in the file's own text (105, 117).
- M22 Settings in the history database, and a proxy mode: a `settings` table in `history.db`, one JSON row per setting, schema version unchanged, rows a newer INU added kept, retention never touching it; an earlier `settings.json` moved in once by the GUI (once across two INUs starting together) and deleted, read where it is by the CLI until then; the CLI never writes settings and warns only when keep-full-bodies can't be read; the GUI's proxy as "use the environment", "always use" an address (`no_proxy` still applying), or "never", which history records; the history list no longer reloads on a settings save (100, 109, 110).
- M18 Proxy support in the GUI: Core's `ProxyEnvironment` resolves both front ends' proxy from the same variables (the same cases run against `inu send` and the GUI); a proxy field in Settings overrides them as `-x` does, recorded in history as "INU's proxy setting"; a history entry is re-sent through the proxy resolved now; a proxy's 407 shows the CLI's words (`ProxyAnswers`); the timing table names the proxy beside the tunnel phase. Also: minimising the window overtakes a collection check in flight, the macOS failure on master (98, 99).
- M17 The CLI honours the GUI's keep-full-bodies setting: `inu send` reads `keepFullHistoryBodies` from `settings.json` only for a send with a body over 8 MB (`HistoryStore.HasBodyOverCut`), `INU_HISTORY_FULL_BODIES` set and not empty overriding it both ways; a damaged file is the cut and one warning line; no measurable cold-send cost (64, 97).
- M21 The 20 MB response's first display on Intel macOS: INU's append slices sized to the machine, and the test no longer timing the window's opening; the remaining high stalls there are the runner's, and by the maintainer's decision the stall tests report on every platform without gating, so the last acceptance line (8 green rounds in a row) no longer applies (90, 93).
- M20 The sidebar's stall on Intel macOS: measured on the runner as the JIT compiling the rows' layout in the measured step, not INU's work (10 to 27 ms with tiering off); the stall tests' warm-up fills the sidebar past a screen and reloads it, the swap is marked, and a CLI send's reload on a full sidebar is measured too; every test runs with the JIT's tiering off, by the maintainer's decision (88, 89).
- M8 Bruno collections (read): a hand-written YAML reader with located errors and the source kept; OpenCollection YAML read with Bruno 3's rules and walk (plain values as JavaScript makes them, `seq` order, ignore lists), files that can't be read as rows with file, line, and column, unknown blocks kept as written; `CollectionRequestPreparer` (inherited headers as rows, Bruno's Content-Types, form, GraphQL, and file bodies, path parameters, settings, a note for each thing INU doesn't apply); a Collections sidebar of the rows in view, reopened at start; `fixtures/bruno` (82–85).
- M7 `inu open`: `inu open [id]` hands an entry (the latest without an id) to the running INU over `Inu.Core.Handoff`'s pipe, `open <id>\n` answered `ok\n` and nothing else accepted, or starts INU with `--open <id>` (`..\INU.exe` through the shell on Windows, `open -a INU --args` on macOS); the GUI listens on `inu-<user>` on Windows and `inu.sock` in the history directory elsewhere, one listener per user with the second taking over when the first closes, and opens the entry in a selected tab, restored and in front; an architecture rule that only the handoff uses pipes (81).
- M6 Release builds and footprint harness: a CI `release` job per platform (linux-x64, win-x64, osx-arm64, osx-x64) that tests, publishes with zero AOT warnings, packages, measures, and attaches the archive; `INU` with `inu` in `bin/`, and `INU.app` with it in `Contents/MacOS/bin`, ad-hoc signed; `scripts/publish-aot.sh` and `package.sh`, `make package` and `make footprint`; `bench/Inu.Footprint` and `INU --footprint`, with baselines per platform and a 15% gate; decision 42's UTF-8 code page; the built `inu` tested on a real Windows console through ConPTY; the suite passing on Windows and macOS (LF checkouts, platform separators in `HistoryLocation`); the stall tests' probe warm-up and their bar on shared runners, and what CI allows on slow runners (72–79).
- M19 Response bodies over 8 MB in a temporary file: `MessageBody` (bytes or a file read by offset), the engine's 8 MB `BodyBuffer` in pooled segments, decoding a part at a time, `TempFileFailed`, files unlinked at once (delete-on-close on Windows) with leftovers swept at start, the CLI streaming to stdout and `-o` and pretty-printing in two passes, history hashing and copying in parts and reading bodies over 8 MB from their files, the GUI's response owning its body until nothing reads it, `JsonFormatter` over chunks, "Load full" capped at 8 MB (69–71).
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
- A setting for whether the GUI reopens last session's collections at start (it always does since M8, decisions 84 and 86)
- A high-contrast mode, and shiba mascot states for loading, error, and empty (the artwork is in `assets/mascot/`, decision 65). Light and dark themes were taken out of this line and built at the maintainer's request (decision 119).
