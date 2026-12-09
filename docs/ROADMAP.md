# Roadmap

The backlog for the nightly loop. Tasks are in priority order: take the first unchecked task whose **Needs** have all merged and that is not waiting on an open question.

Each task lists acceptance criteria. A task is done when they hold, tests cover them, and `make check` passes. In the same PR, move it to **Done** as one line naming what landed and its decision numbers. The PR and `docs/DECISIONS.md` hold the detail, so this file stays short.

If a task is larger than one PR, land the smallest **complete** slice (one the maintainer meets as a finished change), tick nothing, and split the rest into new tasks here. Split only at a seam: a surface this PR does not touch, or a decision the maintainer should make first. An entry that exists only because the last change stopped short of the bar in `CLAUDE.md` is unfinished work, not a follow-up, and it belongs in the PR that raised it.

---

## Status

Update this at the end of every session.

- Current: M0 to M8, M14, and M17 to M21 are merged, and M9's `inu save`, "Save to collection", create, rename, and move in the collections sidebar, and reload on external change. CI tests, builds, packages, and measures Linux and Windows on every pull request, and both Macs on every push to `master`, by hand, and on pull requests labelled `macos`; it attaches unsigned builds to each run (decisions 72 to 75, 93). Only functional failures fail CI: timings, the performance tests (`make perf`), and the footprint are reported on each run's summary page and as warnings (decision 93). The first measured footprint (decision 73): the idle GUI is 80 MB on Windows, 70 MB on Intel macOS, and 126 MB on Apple silicon; every other budget holds on every platform.
- Next up: M22, settings in the history database with a proxy mode (decision 100). M9's Save (Ctrl+S on a collection tab) waits on Q4, and M10, M13, and M15 need M9 finished. Answering Q4 unblocks all of them; answering Q5 instead lets the loop start a part of M15 or M13 that doesn't need Save.
- Open PRs waiting on review: the docs-only PR that records the maintainer's answers (decisions 100 to 104), adds M22, and asks Q4 and Q5.
- For the maintainer, from `inu save` (merged): `fixtures/bruno/saved/` holds the files INU writes for eleven awkward requests; opening and saving them in Bruno should change nothing (decision 91).
- **For the maintainer, M7:** `inu open` brings a running INU to the front with `Activate()`, and on Windows `inu` first lets it (`AllowSetForegroundWindow`). Neither has been seen on a real desktop; Windows may flash the taskbar button instead. The go/no-go run is the place to try it (decision 81).
- Four questions are open; the maintainer's answers on settings, secrets, and performance are decisions 100 to 104. Q2: how to save a history entry whose body isn't text. Q3: whether the GUI's "Save to collection" should save a tab's edits that haven't been sent. Q4: how Save writes a collection tab back to its file, which blocks M9's Save and so every task in Open but M22. Q5: whether, while Q4 is open, the loop may start the parts of M15 or M13 that don't need Save.
- **For the maintainer: M6's go/no-go.** Run the artifacts on the oldest machines: the GUI against Bruno, the CLI against curl. The **Artifacts** section of a CI run has `inu-win-x64`, and of a macOS run on `master` `inu-osx-arm64` and `inu-osx-x64`; the README says how to open them unsigned.
- Reported, not chased (decision 102): the idle GUI is over the 120 MB budget on Apple silicon's runner (122.8 to 126.2 MB, against 70 MB on Intel macOS and 80 MB on Windows). Linux under Xvfb isn't held to it (decision 103).
- For the maintainer, not blocking: the UI-stall tests run on every platform and are reported, not gated (decision 93), at five times the 50 ms bar on CI's slow runners (decision 80). Their timelines say how much of each stall was a garbage-collection pause, and whether the probe's own thread stopped too (the runner, not INU). A stall over the bar is a warning on the run: worth reading, because work moved onto the UI thread shows there first.
- For the maintainer, not blocking: the nightly routine's environment needs no extra hosts, because the session-start hook installs the .NET SDK from Ubuntu's archive (decision 20). If a run's hook log says that failed, add `dot.net` and `builds.dotnet.microsoft.com` to the routine environment's allowed hosts so the `dotnet-install.sh` fallback can run.

## Open questions for the maintainer

Questions the loop could not answer without guessing at behaviour, architecture, or the plan. Each names the task it blocks. When the maintainer answers, record the answer in `docs/DECISIONS.md`, add a *Decided* note to the task, and delete the question here. Number them (Q1, Q2, …) so an answer can be as short as "Q2: C"; numbers are only labels for the current list.

**Q2. How should a history entry whose request body isn't text be saved into a collection?** *Blocks:* nothing yet; `inu save` refuses such an entry by name (decision 92), and the GUI's "Save to collection" will too.
A request file holds its body as text, so a body that isn't UTF-8 (an image sent with `--data-binary @photo.png`, say) can't go in it. Bruno's own answer is a `file` body, which names a file in the collection to send.
- **A.** Keep refusing. The user saves the file into the collection themselves and points a request at it in Bruno.
- **B.** Write the bytes beside the request, as `<name>.bin` (or with the extension its `Content-Type` suggests), and make the body a `file` body naming it, with the `Content-Type` sent. Two files written instead of one.
- **C.** Write the bytes under a `data/` folder at the collection's root, as `orders-api/forms/data/avatar.bin` does in the fixture, and name it from there.

*Recommendation:* B. It keeps the saved request whole and next to its body, and Bruno sends a `file` body as written; C scatters a request's parts across the collection.

**Q3. Should "Save to collection" in the GUI save a tab as edited, even if it hasn't been sent?** *Blocks:* nothing; it saves the last send today (decision 94).
PLAN §4.7 says a history entry can be saved into a collection, so the GUI saves the tab's last send (or the entry it was opened from), and when the tab has changed since, the panel says those changes aren't saved and to send first.
- **A.** Keep it: only what was sent is saved, as `inu save` does, so a saved request is always one that has been seen to work.
- **B.** Save the editor as it stands, sent or not, as Postman's and Bruno's Save do. History isn't involved, and a request can be saved before its server is up.
- **C.** Both: Save to collection saves the editor, and the history sidebar's menu saves an entry.

*Recommendation:* A for now. B or C needs a request that was never sent to become a collection file, and the editing half of M9 (Ctrl+S on a collection's own request) is where that belongs; C can follow it.

**Q4. How should Save (Ctrl+S) write a collection tab's edits back to its file?** *Blocks:* M9's "Save an edited request", and so M9's finishing, which M10, M13, and M15 need.
A collection tab shows the request as INU will send it (decision 83), not as the file has it: the collection's and folders' headers and curl's defaults (`Host`, `User-Agent`, `Accept`) are rows beside the request's own, path parameters are filled into the URL, and a form or GraphQL body is the bytes it sends. Bruno's file can't say everything such a tab can: a request can't remove a header its folder gives it, or curl's `User-Agent`.
- **A.** Map the tab back, and refuse what the file can't hold. Rows the folder, collection, or curl gave, unchanged, are left out; a row added or changed is the request's own header; a removed or unticked inherited row is refused by name. An unchanged URL keeps the file's `:params`; an edited one is written as typed. A JSON, text, XML, or SPARQL body is written as its text; an edited form or GraphQL body is refused.
- **B.** Make a collection tab edit the request as Bruno shows it: its own headers as rows, with what the folder and collection give shown read-only above them; the URL with its `:params` and a parameters table; the body by its type (form fields, or a GraphQL query and variables). Save writes exactly that, and sending prepares it as today. A larger change to the tab, and the shape M10's variables and M11's auth would edit in too.
- **C.** Save only what maps one to one (method, URL without path parameters, the request's own rows, a text body), and make the rest of a collection tab read-only until B.

*Recommendation:* B. It is what a Bruno user expects Save to mean, and M10 to M12 need the same tab. A is quicker, but its refusals would come as surprises at the moment of saving; C is A with the surprises moved earlier.

**Q5. While Q4 is open, may the loop start a part of M15 or M13 that doesn't need Save?** *Blocks:* every task in Open but M22, for as long as Q4 is open. Answering Q4 makes this question moot.
M15, M10, and M13 each list M9 as a Need, so none can start until Save lands. Two parts of them touch nothing Save does:
- **A.** Wait for Q4. Nothing starts; the loop opens no PR while nothing changes.
- **B.** M15's reading half: `.bru` collections parse with located errors, round-trip byte for byte with unknown blocks kept, and open, browse, and send in the GUI as YAML collections do (M8's acceptance, for `.bru`). Writing `.bru` (create, rename, move, `inu save`, and Save) stays behind M9, as one task after it.
- **C.** M13's paste-a-curl: move `SendArguments`, `RequestBuilder`, and `SendOptionTable` into `Inu.Core` as decision 41 says, and paste a curl command into a GUI tab. Postman and Insomnia import write collections, so they stay behind M9.

*Recommendation:* B. M15 is next in Open after M9, and reading is a whole change a Bruno user meets on its own: their `.bru` collection opens. Its fixtures would be pinned to a named Bruno version, as M15's acceptance asks, beside the one `.bru` file `fixtures/bruno/classic-bru/` has today. C is a good second.

---

## Open

### M22: Settings in the history database, and a proxy mode

- [ ] **Keep every setting in the SQLite database history uses, and let the GUI's proxy be the environment's, always one address, or none.**
  *Needs:* M17, M18. *Decided (decision 100):* all application data in one place, the proxy as a mode and a value, and no secret store in the MVP.
  - The settings `settings.json` holds today (keep-full-bodies, the open collections, the proxy) move into the database, in a table history's retention never touches. Settings the running version doesn't know survive its saves, as decision 58 required of the file.
  - A `settings.json` from an earlier INU is read in once, the first time the database has no settings, then deleted. A damaged one gives the defaults and one message, as today.
  - Settings shows the proxy as three choices: use the environment (the default, decision 63), always use this address, or never use a proxy. An old non-empty `proxy` becomes "always use" with its value. `inu send` keeps curl's rules (`-x`, `--noproxy`, the variables).
  - `inu send` reads keep-full-bodies from the database, still only for a send with a body over 8 MB, with `INU_HISTORY_FULL_BODIES` overriding it (decisions 64, 97).

  *Acceptance:*
  - Against a loopback proxy, with `http_proxy` set to it: "environment" goes through it, "always use" goes through the address given (and `no_proxy` still applies to it, as to `-x`), and "never use" goes direct. History records which, naming INU's proxy setting where it decided.
  - Proxy credentials typed into the address are kept as typed (decision 100) and never shown in messages, which name only `host:port`.
  - An old `settings.json`, a damaged one, and none at all each start with the right settings, and only the first two leave a message. The import happens once, even with two INUs starting at once.
  - The awkward history cases hold for settings too: the CLI writing history while the GUI changes a setting, and an unwritable or full database. A setting that can't be saved says so, and the change applies until INU quits.
  - `docs/ARCHITECTURE.md` and decision 58 say where settings live now.

### M9: Bruno collections (write), and saving from history

- [ ] **Edit and save requests, and promote history entries into collections from either front end.**
  *Needs:* M8, M3.
  *Landed (decisions 91, 92, 94, 95, 96):* Core writes a new request file exactly as Bruno's serializer would (`OpenCollectionWriter`, `YamlScalarWriter`), and saves a history entry into a collection through `CollectionSaver`, listing every way the saved request differs from the entry; `inu save <id> --to …` and the GUI's "Save to collection" are built on it. The collections sidebar creates, renames, and moves requests through `CollectionEditor`, each changing one file in its own text. A collection changed outside INU is read again, taking unchanged requests from the last read, and its tabs reload or, with edits, offer to. What's left is below.
  - Save an edited request back to its file (Ctrl+S on a collection's own tab). *Waiting on Q4:* how a tab that shows the request as INU sends it maps back to the file.
  - ~~Reload on external change, with a conflict prompt when there are unsaved edits.~~ Done (decision 96). Save's conflict check, a file changed on disk since the tab opened, is `CollectionEditor`'s (decision 95) and the tab's `OpenedFrom`.
  - ~~Create, rename, and move requests.~~ Done (decision 95).
  - ~~"Save to collection" in the GUI, through `CollectionSaver`. `inu save <id> --to …` in the CLI.~~ Done (decisions 92, 94).

  *Acceptance:*
  - Every fixture round-trips byte for byte, including files with blocks INU doesn't understand. Done for rename (every fixture request renamed and renamed back) and move; still to hold for Save.
  - Saving an edited request changes only that request's file. Done for create, rename, and move (decision 95).
  - ~~A promoted history entry produces the same request on the echo fixture as the original send.~~ Done for `inu save`, with every exception a collection file forces said on stderr (decision 92), and for the GUI's "Save to collection", in its panel (decision 94).
  - ~~Secret header values are written as variable references, never in plain text.~~ Done (decision 92).

### M15: Bruno `.bru` collections

- [ ] **Read and write classic `.bru` collections too.**
  *Needs:* M9. *Decided (decision 43):* YAML comes first; `.bru` follows behind the same collection-format interface.

  *Acceptance:*
  - Every `.bru` fixture collection (pinned to a named Bruno version) parses, and round-trips byte for byte, including blocks INU doesn't understand.
  - Everything M8 and M9 accept for YAML collections holds for `.bru` collections: located errors, saving one request changes one file, and promoted history entries, with secret headers written as `inu save` writes them for YAML (decisions 92, 104).

### M10: Variables, environments, and `inu run`

- [ ] **`{{variables}}` resolve across scopes. `inu run` sends saved requests with an environment.**
  *Needs:* M9.
  - The resolution chain, an environment switcher in the GUI, and highlighting of undefined variables.
  - `inu run <file> --env <name>`, which follows the same output rules and exit codes as `inu send`.

  *Acceptance:*
  - Tests cover scope precedence, undefined variables (with the warning), cycles (reported, never looped), and nested references.
  - `inu run` and the GUI send identical requests for the same file and environment.
  - History keeps the requests secret values resolve into as sent (decision 51). *Decided (decisions 100, 101):* there is no OS secret store in the MVP; secret values are kept in plain text in INU's database, and may appear in written collection files.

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

---

## Done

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
- Themes, a high-contrast mode, and shiba mascot states for loading, error, and empty (the artwork is in `assets/mascot/`, decision 65)
