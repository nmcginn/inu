# Roadmap

The backlog for the nightly loop. Tasks are in priority order: take the first unchecked task whose **Needs** have all merged and that is not waiting on an open question.

Each task lists acceptance criteria. A task is done when they hold, tests cover them, and `make check` passes. In the same PR, move it to **Done** as one line naming what landed and its decision numbers. The PR and `docs/DECISIONS.md` hold the detail, so this file stays short.

If a task is larger than one PR, land the smallest **complete** slice (one the maintainer meets as a finished change), tick nothing, and split the rest into new tasks here. Split only at a seam: a surface this PR does not touch, or a decision the maintainer should make first. An entry that exists only because the last change stopped short of the bar in `CLAUDE.md` is unfinished work, not a follow-up, and it belongs in the PR that raised it.

---

## Status

Update this at the end of every session.

- Current: M0 to M11's first slice (Basic, Bearer, and API key auth, decisions 130, 131), M14, M15, M17 to M28, and light and dark themes (decision 119) are merged. M11b, OAuth 2.0 client credentials for collection requests (decision 133), is in review. CI tests, builds, packages, and measures Linux on every pull request, and Windows too on every push to `master` and by hand (decision 116); macOS is checked on the maintainer's Mac (decisions 113, 116). It attaches unsigned builds to each run (decisions 72 to 75, 93). Only functional failures fail CI: timings, the performance tests (`make perf`), and the footprint are reported on each run's summary page and as warnings (decision 93). The first measured footprint (decision 73): the idle GUI is 80 MB on Windows, 70 MB on Intel macOS, and 126 MB on Apple silicon; every other budget holds on every platform.
- Next up: M11c, `inu send --oauth2-profile`, with profiles in INU's database (decision 132), once M11b merges; then M11d, editing a collection request's auth in its tab.
- Open PRs waiting on review: M11b, OAuth 2.0 client credentials.
- For the maintainer, from M11b (in review): the token request follows `@usebruno/requests` 0.23.0's source for Bruno's CLI 4.4.0, and the refresh follows Bruno's app on `main` (its CLI never refreshes); neither was seen running (decision 133). Three choices were made without Bruno's word, each worth a yes or no: a token request that fails stops the request with exit 2 (Bruno's CLI logs it and sends without the token, but the roadmap asked for this); tokens are kept by token URL, client id, and scope, as the roadmap said, not Bruno's `credentialsId`; and the token request carries INU's User-Agent, not axios's, and no `Accept-Encoding`. The quickest look: `fixtures/bruno/bru-hand-edited`'s Purge cache (`custom-method.bru`) in INU's window shows `Authorization: Bearer <token from http://localhost:8080/token>`; against a real authorization server (Keycloak's client credentials, say), `inu run <request> -v` twice should ask once.
- For the maintainer, from M11's first slice (merged): Bruno's auth was read from `@usebruno/cli` 4.4.0's `prepare-request.js` and `interpolate-vars.js`, filestore 0.15.0, and `@usebruno/lang` 0.42.0, not seen running (decision 130). The one place INU parts from Bruno's CLI on purpose: an API key in the query is set after the URL's `{{variables}}` are filled in, where Bruno's CLI 4.4 sets it before, so a `{{reference}}` in its value is never filled in and a URL starting `{{baseUrl}}` loses the key. The quickest look: `fixtures/bruno/orders-api`'s Get user in INU's window shows the Users folder's `Authorization: Bearer {{token}}` above its own headers, and `inu run fixtures/bruno/orders-api/users/get-user.yml --env local --env-var token=abc -v` sends it.
- For the maintainer, from M27 (merged): Cmd+Q and the red close button on macOS, and closing the window on Windows, go through Avalonia's lifetime in ways the headless tests can only follow from its source (decision 129): the window's close waits for the answer and closes again; Cmd+Q asks before the cleanup that decision 115 holds INU open for. Edit `fixtures/bruno/orders-api`'s Get user, then quit each way, and log out with it edited once: Windows may give up waiting on the panel at sign-out.
- For the maintainer, from M28 (merged): the marks in a text box are drawn by a layer INU puts behind the text, inside Fluent's TextBox template (decision 128); the headless tests draw them under exactly their characters, light and dark, but they haven't been seen on a real Windows or Mac screen, with its own fonts and scaling. `fixtures/bruno/orders-api` with no environment chosen is the quickest look.
- For the maintainer, from M26 (merged): secrets' values and global variables are kept in INU's database as typed (decisions 100, 126), keyed by the collection's folder as INU opened it; `inu run` finds them from a folder spelled in another case only when exactly one entry matches it (decision 127). Worth a look: the Environment list and Variables… on a collection tab, and the Variables button beside Settings.
- For the maintainer, from M10 (merged): like decisions 118 and 121, Bruno's rules were read from its published source, not seen running; `bru-orders-api` and `orders-api` with `--env local` is the quickest look (`inu run fixtures/bruno/orders-api/users/get-user.yml --env local -v` against anything on port 8080).
- For the maintainer, from M25 (merged): `omitHeaders` is written as filestore 0.15.0 and `jsonToBru` write it, read from their source, not seen running. `fixtures/bruno/saved/No defaults.yml` and `No Accept.yml`, and their `.bru` twins in `bru-saved/`, are the check: open and save them in Bruno and `git diff` should be empty; sent to a server that echoes its headers, Bruno should send neither User-Agent nor Accept for `No defaults`.
- For the maintainer, from M23 (merged): INU's `.bru` writer follows `@usebruno/lang` 0.42.0's `jsonToBru` source; the session couldn't run Bruno. `fixtures/bruno/bru-saved/` is the check: open it in Bruno, save each request, and `git diff` should be empty (fixtures/bruno/README.md). Worth a look while there: a request created in INU's sidebar, and one edited and saved in an INU tab, opened in Bruno. The one choice made without Bruno's word is the settings a new `.bru` request gets (`encodeUrl`, `timeout`, `followRedirects`, `maxRedirects`, as `bru-orders-api` has them).
- For the maintainer, from M24 (merged): Bruno's `omitHeaders` was read from `@usebruno/common` 0.28.0's source, not seen running. A request in Bruno that leaves out User-Agent and Accept, sent to a server that echoes its headers, is the check; INU's tab for the same file should show both struck through.
- For the maintainer, from the themes: whether the title bar follows the chosen theme on Windows and macOS (Avalonia sets it from the window's theme; the headless tests can't see it), and how the palette and the shiba accent look on your screens. `ThemeTests` keeps frames of both themes under `INU_TEST_FRAMES`.
- For the maintainer, from M15: `fixtures/bruno/bru-orders-api` is `orders-api` as Bruno writes `.bru`, written by hand from Bruno's serializer source because the session couldn't run Bruno's packages. Opening it in Bruno and saving each request should change nothing on disk (as decision 86 did for YAML); any diff is Bruno's truth.
- For the maintainer, from M9's Save: a file INU saves is a Bruno file changed in its own text. Saving one of `fixtures/bruno/orders-api`'s requests in INU and opening it in Bruno is the check decision 91 asked for, for an edited file; Bruno's own parameters-and-URL behaviour was read from its source, not seen running (decision 117).
- For the maintainer, from M9's bodies under `data/` (merged): `fixtures/bruno/saved/` has two requests whose bodies are under `data/`. Opening `saved/` in Bruno is the check decision 107 asked for: whether they send their files, and how Bruno shows `data/`, which holds no requests (Bruno's CLI treats it as an empty folder).
- For the maintainer, from `inu save` (merged): `fixtures/bruno/saved/` holds the files INU writes for eleven awkward requests; opening and saving them in Bruno should change nothing (decision 91).
- **For the maintainer, M7:** `inu open` brings a running INU to the front with `Activate()`, and on Windows `inu` first lets it (`AllowSetForegroundWindow`). Neither has been seen on a real desktop; Windows may flash the taskbar button instead. The go/no-go run is the place to try it (decision 81).
- Answered by the maintainer: closing a collection tab with unsaved edits asks first (decision 124, task M27); variable scopes stay in Bruno's order, PLAN §4.6 amended (decision 125); global variables are INU's own, in its database (decision 126, built in M26, decision 127). `--oauth2-profile`'s profiles live in INU's database (decision 132). No questions are open.
- **For the maintainer: M6's go/no-go.** Run the artifacts on the oldest machines: the GUI against Bruno, the CLI against curl. The **Artifacts** section of a CI run on `master` has `inu-win-x64`; for macOS, `make package RID=osx-arm64` on a Mac (`RID=osx-x64` on an Intel one; decision 116). The README says how to open them unsigned.
- Reported, not chased (decision 102): the idle GUI was over the 120 MB budget on Apple silicon's runner (122.8 to 126.2 MB, 125.4 MB on its last run, on macOS 26, against 70 to 85 MB on Intel macOS and 80 MB on Windows). CI no longer measures Apple silicon (decision 113); `make footprint` on the maintainer's Mac does, against `bench/footprint/osx-arm64.json`. Linux under Xvfb isn't held to it (decision 103).
- For the maintainer, not blocking: the UI-stall tests run on every platform and are reported, not gated (decision 93), at five times the 50 ms bar on CI's slow runners (decision 80). Their timelines say how much of each stall was a garbage-collection pause, and whether the probe's own thread stopped too (the runner, not INU). A stall over the bar is a warning on the run: worth reading, because work moved onto the UI thread shows there first.
- For the maintainer, not blocking: the nightly routine's environment needs no extra hosts, because the session-start hook installs the .NET SDK from Ubuntu's archive (decision 20). If a run's hook log says that failed, add `dot.net` and `builds.dotnet.microsoft.com` to the routine environment's allowed hosts so the `dotnet-install.sh` fallback can run.

## Open questions for the maintainer

Questions the loop could not answer without guessing at behaviour, architecture, or the plan. Each names the task it blocks. When the maintainer answers, record the answer in `docs/DECISIONS.md`, add a *Decided* note to the task, and delete the question here. Number them (Q1, Q2, …) so an answer can be as short as "Q2: C"; numbers are only labels for the current list.

None right now.

---

## Open

### M11c: `inu send --oauth2-profile <name>`

- [ ] **An OAuth2 client-credentials token for `inu send`, from a named profile.**
  *Needs:* M11b (OAuth 2.0 client credentials and the token cache, decision 133; in review).
  *Decided (decision 132):* profiles live in INU's database, as settings do (decision 100): listed and edited under Settings in the window, read by `inu send`, secrets kept as typed. The token cache M11b builds is shared, so a profile and a collection with the same client reuse one token.

  *Acceptance:*
  - The fake token endpoint verifies the token request and that a cached token is reused across runs.
  - An unknown profile names the ones there are; the token never appears on stderr or in `--json-result`.

### M11d: Editing a collection request's auth in its tab

- [ ] **Choose a collection tab's auth mode (none, inherit, Basic, Bearer, API key) and edit its fields; Save writes them as Bruno writes them.**
  *Needs:* M11's first slice. Until then a tab shows the auth's header read-only, and auth is changed in Bruno or the file.
  - Other modes are shown read-only, kept as written, and Save leaves them alone.
  - Fields mark undefined variables, as the rest of the tab does (decision 128).

  *Acceptance:*
  - Each mode saved into YAML and `.bru` reads back as the same auth, writes Bruno's text (filestore 0.15.0's `stringifyRequest`, `@usebruno/lang` 0.42.0's `jsonToBru`), and changes nothing else in the file; every fixture round-trips.
  - What the tab then sends is what `inu run` sends for the saved file.

### M11e: Getting and forgetting an OAuth 2.0 token in the window

- [ ] **A collection tab's OAuth 2.0 auth shows the token INU keeps for it (when it expires, not its value) and can get a new one or forget it.**
  *Needs:* M11b (the token cache, decision 133) and M11d (the tab's auth editor, where this sits).
  - Until then, a request whose auth has `autoFetchToken` off can only be sent with a token INU already keeps, and INU never gets one for it (decision 133); Bruno's app has a button for this.
  - Getting a token goes through the same request as a send (`OAuth2Tokens`), off the UI thread and cancellable; forgetting removes the row from `oauth2_tokens`.

  *Acceptance:*
  - Against the fake token endpoint, getting a token keeps it and a send then uses it with `autoFetchToken` off; forgetting it makes the next send ask again.
  - The token's value is never shown, only that one is kept and when it expires.

### M12: GraphQL (GUI)

- [ ] **Write GraphQL with schema-aware completion and validation.**
  *Needs:* M10 and M26 (the introspection cache is keyed by environment; M26 in review), plus the AOT check on `HotChocolate.Language`. If that check fails, record the alternative in DECISIONS before building. The query editor needs GraphQL highlighting, which AvaloniaEdit doesn't ship: choose between `AvaloniaEdit.TextMate` (about 7 MB and 10 MB of idle memory, decision 57) and a small hand-written definition, and record why.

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

- M11b OAuth 2.0 client credentials: a collection request's OAuth 2.0 auth read from both formats as Bruno's CLI reads it, its client-credentials grant's token got as `@usebruno/requests` 0.23.0 asks for it (credentials as Basic auth or in the body, scope, extra parameters in headers, query, and body), through the request's engine, proxy, `-k`, and timeout, in `inu run` and the window; kept in an `oauth2_tokens` table in INU's database by token URL, client id, and scope until it expires, shared by both front ends; refreshed as Bruno's app refreshes when the auth says to; `autoFetchToken` off as Bruno sends it; a failed token request stopping the request with what the endpoint answered (`inu run` exits 2); the token in Authorization with its prefix or in the query, left out of `--json-result`, and shown on stderr only by `-v`; other grants a note (133).
- M11, first slice, Basic, Bearer, and API key auth: a collection request's own or inherited auth (Bruno's `mergeAuth`: the deepest folder that sets one, a folder's `none` passing its parent's down) read from both formats as Bruno reads it and sent as `@usebruno/cli` 4.4.0 sends it, its variables filled in, in `inu run` and the window; the header shown read-only in a collection tab, replacing any of its name; an API key in the query set as `URLSearchParams.set` sets it; every other mode a note; `inu send --bearer` and curl's `--oauth2-bearer`; `--json-result` leaving an API key's header or query value out. OAuth2 and auth editing are M11b to M11d (130, 131).
- M27 Asking before unsaved collection edits are lost: closing an edited collection tab (its button, a middle click, now closing any tab, or Ctrl+W) or quitting with any (the window, Cmd+Q, the system) asks in a panel over the window, Save (Save all) / Don't save / Cancel; the check, and what Save writes, built off the UI thread; a refused save keeps the tab and INU open with decision 96's notice (124, 129).
- M28 Undefined variables marked where they're written: each `{{reference}}` whose filling in leaves a name nothing sets, in a collection tab's URL, header rows (the read-only ones too), parameters, form values, and body editors, while the row is sent; worked out from the variables the tab prepared with, off the UI thread, and asked per field as it's typed and per line on screen (128).
- M26 Environments in the desktop app: a collection's environment chosen in its tabs (or none), the same for each tab of it and kept in INU's settings by folder; a collection tab prepared as `inu run` prepares the file with `--env`, byte for byte, `process.env` from `.env` then the environment INU runs in; the Variables panel for INU's global variables (below the collection) and the chosen environment's secrets' values, kept in INU's database as typed and read by `inu run` too (`--env-var` over them); the notes following the choice. Highlighting the undefined references in the editors is M28 (126, 127).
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
