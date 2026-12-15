# Plan

Derived from the maintainer's implementation plan (sections 1–6 and 10 of it, kept close to verbatim). Notes added at setup are marked *Setup note*; where this file and a later decision disagree, `docs/DECISIONS.md` wins, and where anything is unclear, ask.

## Goal

INU is a fast, installable, local-first REST and GraphQL client for Windows and macOS. It comes in two front ends that share one engine and one history:

- **`inu`, a CLI.** You fire a request from your terminal with curl-like flags, the way you would with curl.
- **INU, the desktop app.** Every request sent from the CLI shows up in its history, where you can explore it, edit it, re-send it, or save it into a collection.

It's built for developers on machines that are old or already overloaded, so it has to stay responsive and light where Electron clients don't. It reads and writes Bruno collections, so teams keep their existing collections in git and can use either tool.

**Why it's worth building:**
- curl's speed, with somewhere to look at the result afterwards.
- Bruno's workflow at a fraction of the memory.
- Written in a stack a C# team can maintain.

## Non-goals

- **No hosted or web version.** INU is installed and runs locally only.
- **No accounts, cloud sync, or telemetry.** It makes no network calls except the requests the user sends.
- **No webview anywhere.** That means no embedded browser, no Monaco, and no Electron.
- **The CLI is not a full curl replacement.** It supports a documented subset of curl's flags. Any flag outside that subset is an error that names the flag. It is never silently ignored.
- **No scripting engine in v1.** That rules out pre-request and test scripts.
- **No gRPC in v1.**
- **Not a Postman feature-parity project.** Features are judged against the priorities in `CLAUDE.md`, not against a competitor's feature list.

## Who it's for

INU is for developers and other technical staff on mixed Windows and Mac fleets. They reach for an API client many times a day, often to debug an internal service, sometimes in the middle of an incident. Their laptops are usually already running Teams, a browser, an IDE, and Docker. Many of them already type curl commands from memory. INU lets them keep doing that, and gives them a GUI to fall back on when a response needs a closer look.

## Design

### 4.1 Stack

| Concern | Choice |
|---|---|
| Runtime | .NET 10 (LTS), NativeAOT for release builds of both binaries |
| GUI | Avalonia 12, compiled bindings only |
| MVVM | CommunityToolkit.Mvvm (source generators, AOT-friendly) |
| Editor | AvaloniaEdit + AvaloniaEdit.TextMate (JSON, GraphQL, XML grammars). *Amended by decision 57:* AvaloniaEdit's built-in JSON highlighting for now; M12 decides on TextMate for GraphQL. *Amended by decision 137:* GraphQL is coloured by a hand-written colorizer over Core's GraphQL lexer; no TextMate |
| CLI routing | System.CommandLine 2.x for subcommands (verify AOT-clean in M2), with a hand-written parser for the curl-style flags of `inu send` |
| HTTP engine | `HttpClient` over a `SocketsHttpHandler` configured per request |
| JSON | System.Text.Json: source-generated for app models; `Utf8JsonReader` / `JsonDocument` for arbitrary response bodies |
| History store | SQLite in WAL mode via Microsoft.Data.Sqlite (verify AOT-clean in M3); large bodies stored as sibling files |
| GraphQL parsing | `HotChocolate.Language` (pending an AOT/trim check; see Risks). *Amended by decision 137:* it passed the check, but INU's own lexer, parser, validation, and completion in `Inu.Core/GraphQL` are used instead; Hot Chocolate serves the tests only |
| Collections | Bruno file format, read and write |
| Tests | xUnit; Avalonia.Headless for the GUI; in-process Kestrel fixture for the engine and CLI tests |
| Benchmarks | BenchmarkDotNet, plus a footprint harness (startup time, working set) |

*Setup note (package lines on NuGet at setup, December 2026):* Avalonia 12.2.1. The AvaloniaEdit editor now ships as `Avalonia.AvaloniaEdit` 12.0.0 (the old `AvaloniaEdit` ID stopped at 0.10.12), with `AvaloniaEdit.TextMate` 12.0.0. System.CommandLine's current stable is 3.0.0, not 2.x; M2 checks whichever it adopts. Microsoft.Data.Sqlite's current stable is 11.0.0 (the .NET 11 line); the 10.0.x line tracks .NET 10. M0 and later milestones pin exact versions and record them.

### 4.2 Request engine behaviour

The engine has one job: send **exactly** what the user specified, and show **exactly** what came back. The CLI and the GUI both call the same engine, so they cannot behave differently.

- **Headers:** names keep the case and order the user gave them. Duplicate headers are allowed. Nothing is added silently: any default header (such as `User-Agent`) is visible and can be removed.
- **Methods:** any method is allowed, including custom verbs. A GET with a body is sent as written.
- **Redirects:** off by default. When they're turned on, each hop is recorded.
- **Compression:** gzip, deflate, and br are decoded. The raw size and the decoded size are both reported.
- **Timing:** a breakdown of DNS, connect, TLS, time to first byte, and download, wherever the handler exposes them.
- **Cancellation:** every request can be cancelled. In the GUI, cancelling never blocks the UI. In the CLI, Ctrl+C cancels the request and the cancellation is recorded.
- **TLS:** invalid certificates are rejected by default. Accepting them is an explicit opt-in (`-k` in the CLI, a per-request or per-environment setting in the GUI), and the GUI shows a visible warning while it's on.

### 4.3 The CLI

#### `inu send`: curl-shaped requests

```
inu send [curl-style flags] <url>

inu send https://api.example.com/health
inu send -X POST https://api.example.com/items \
  -H 'Content-Type: application/json' -d '{"name":"shiba"}'
inu send -u admin:hunter2 -L -i https://internal.example/report
```

**Supported curl subset:**

| Flag | Purpose |
|---|---|
| `-X/--request` | Method |
| `-H/--header` | Header |
| `-d/--data`, `--data-raw` | Request body |
| `--data-binary @file` | Request body from a file |
| `-u/--user` | Basic auth |
| `--oauth2-bearer` | Bearer auth; INU's `--bearer` is the same option (M11, decision 131) |
| `--oauth2-profile <name>` | INU's own, not curl's: an OAuth 2.0 client-credentials token from a profile kept under Settings in the GUI, as `Authorization: Bearer` (M11c, decisions 132, 134) |
| `-L/--location` | Follow redirects |
| `-k/--insecure` | Accept invalid TLS certificates |
| `-i/--include` | Print response headers |
| `-v/--verbose` | Verbose output |
| `-o/--output` | Write the body to a file |
| `-m/--max-time` | Timeout |
| `--compressed` | Request a compressed response |
| `-f/--fail` | Exit non-zero on 4xx/5xx |
| `-x/--proxy`, `--noproxy`, `-U/--proxy-user` | HTTP proxy, hosts that bypass it, and its credentials; `http_proxy`, `https_proxy`, `ALL_PROXY`, and `no_proxy` are read as curl reads them (M14, decision 56) |

Multipart (`-F`) and cookies (`-b`/`-c`) come later; see Ideas in the roadmap. Any other curl flag is a usage error that names the flag and suggests the nearest supported one.

**Output rules:**
- **stdout** gets the response body, byte-exact and undecorated, so `inu send … | jq` always works.
- **stderr** gets status, headers (`-i`), and timing (`-v`).
- **Pretty-printing:** JSON is pretty-printed and colourised only when stdout is a TTY. `--raw` forces byte-exact output even on a TTY.
- **Binary on a TTY:** a binary body is not printed to a terminal unless `-o` or `--force` is given. This matches curl's behaviour.
- **`--json`:** prints one machine-readable JSON object covering request, response metadata, timing, and the history id, instead of the body.

**Exit codes:**

| Code | Meaning |
|---|---|
| 0 | Success |
| 1 | Usage error |
| 2 | Transport failure (DNS, connect, TLS, timeout) |
| 3 | HTTP 4xx/5xx with `-f` |
| 130 | Cancelled with Ctrl+C |

**History:** every `inu send` is recorded by default, and the entry's id goes to stderr (`→ saved as 7f3a2c`).
- Pass `--no-save` to skip recording, or set `INU_NO_HISTORY=1` for scripts and CI.
- History keeps each request exactly as sent, sensitive header values (`Authorization`, `Cookie`, `Proxy-Authorization`) included, so every entry can be re-sent as it was. The database stays on the user's machine, and most auth is short-lived tokens. Output that travels further, such as `--json-result`, still redacts those three. *Amended by the maintainer (decision 51):* the plan first sent these values to the OS secret store instead.

#### Other commands

| Command | Purpose |
|---|---|
| `inu open [id]` | Opens the history entry in the GUI (the latest one if no id). Focuses a running GUI instance, or launches one. |
| `inu history` | Lists recent entries, filterable by host, status, and date. `--json` for scripts. |
| `inu save <id> --to <collection>/<folder>/<name>` | Promotes a history entry into a Bruno collection. |
| `inu run <file.bru> [--env <name>]` | Sends a saved request from a collection, with variables resolved. |

*Setup note:* `inu run` takes whichever collection file format the Bruno format question settles (see the roadmap's open questions); `<file.bru>` is the plan's example, not a commitment to `.bru` only.

#### Two binaries, one install

The CLI and the GUI ship as separate executables.
- **Why two:** on Windows, a console-subsystem exe opens a console window when it launches a GUI, and a GUI-subsystem exe can't write cleanly to the console that launched it.
- **What goes in each:** `inu` references Core only, with no Avalonia, so it starts in milliseconds. `INU` (`INU.app` on macOS) is the desktop app.
- **Installers:** they put `inu` on the PATH.

### 4.4 Shared history store

- **Location:** one SQLite database in WAL mode in the platform data directory: `%LOCALAPPDATA%\INU` on Windows, `~/Library/Application Support/INU` on macOS. *Amended by the maintainer (decision 100):* INU's settings live in the same database, in a table retention never touches (built in decision 109).
- **Concurrent access:** the CLI and the GUI may both have it open at the same time. Writers use a busy timeout and short transactions.
- **Large bodies:** bodies over 256 KB are stored as files beside the database, referenced by content hash. Bodies over 8 MB are stored truncated unless the user opts into keeping them in full: a GUI setting from M4, which `inu send` reads too, and `INU_HISTORY_FULL_BODIES` (`1` or `0`) to decide for one CLI run (decisions 55, 64, 97).
- **Live updates:** the GUI checks `PRAGMA data_version` about once a second while it's visible. That's cheap, and it works on both platforms, unlike file watchers. A request sent from the CLI appears in an open GUI within about a second.
- **Retention:** history is capped by entry count and total size (defaults: 10,000 entries, 1 GB). The oldest entries are pruned first.
- **Writes never block requests:** if the store is unwritable (disk full, permissions, a locked database past the timeout), the request still completes and prints. The CLI warns on stderr that the entry wasn't saved.

*Setup note:* the plan names no Linux data directory. Linux is a development and CI platform, not a target; tests always inject a temporary directory, and a Linux default (`$XDG_DATA_HOME/inu`, else `~/.local/share/inu`) exists only so the binaries run there.

### 4.5 Large-response pipeline (GUI)

- **Buffering:** response bodies stream into a buffer that spills to a temp file above 8 MB.
- **Formatting:** pretty-printing runs off the UI thread. Above 2 MB the editor shows a truncated preview with a "load full" action.
- **Syntax highlighting:** turned off above 5 MB, or for any line over 10,000 characters that hasn't been pretty-printed.
- **Binary bodies:** shown as a hex preview with a save-to-file action. The GUI never tries to decode them as text.

*Amended by decisions 66, 68, and 69 to 71:* highlighting is per line, so it has no line-length rule of its own; lines over 1,000 characters are cut in the view; "load full" shows at most 200,000 lines and 8 MB; spilling to disk landed with M19, in the CLI as well as the GUI.

### 4.6 Variables and environments

- **Syntax:** `{{name}}` substitution in the URL, headers, query, body, and auth fields, in both the GUI and `inu run`. `inu send` takes literal values. Shell variables already cover substitution there, and adding a second templating layer to curl-style arguments would surprise people.
- **Resolution order:** request variables, then folder, then environment, then collection, then global. *Amended by the maintainer (decision 125):* Bruno's order, so an environment overrides a collection's default and a collection sends the same request from INU and Bruno. Global variables are INU's own, kept in its database and shared by both front ends (decision 126).
- **Undefined variables:** highlighted before sending, and sending warns about them.
- **Cycles:** detected and reported, never looped.
- **Secret variables:** stored in the OS secret store (Keychain on macOS, DPAPI on Windows). They are never written into `.bru` files. A request they resolve into is saved to history as sent, like any other (decision 51). *Amended by the maintainer (decisions 100, 101):* the MVP has no secret store. Secret values are kept in plain text in INU's database, and M10 may write them into collection files: functionality first, hardening later.

### 4.7 Collections (Bruno compatibility)

- **Round-tripping:** reading a collection and writing it back without edits produces byte-identical files. Blocks INU doesn't understand are kept as they are.
- **Layout:** each folder in the tree is a directory, as in Bruno.
- **External changes:** when files change outside INU, it reloads them. If the open request has unsaved changes, it asks before overwriting.
- **Saving history:** a history entry can be saved into a collection from either front end (`inu save`, or "Save to collection" in the GUI).

*Setup note:* which on-disk format comes first (`.bru`, Bruno's OpenCollection YAML, or both) is an open question that blocks M8. Since Bruno v3.1, new collections default to YAML and `.bru` remains supported.

### 4.8 GraphQL (GUI)

- A query editor plus a variables pane (JSON). *Amended by decision 142:* any tab can be GraphQL, not only a collection's request: New tab offers it, and a tab that isn't a collection's switches its body between text and GraphQL. *Amended by decision 146:* a history entry whose body is a GraphQL request body reopens in the query editor, whatever sent it, and the sidebar marks it.
- Introspection is fetched on demand and cached per endpoint and environment. *Amended by decision 148:* the cache is kept in INU's history database across restarts, until it is fetched again or forgotten, and read only when a tab asks for it.
- *Added by decision 147:* a schema documentation pane beside the query: the schema's roots, types, fields, arguments, values, and directives, with Back and Forward, search, and F1 or Ctrl+click (Cmd+click) to open it at the name under the caret. Descriptions' Markdown is drawn as text, never as HTML.
- Completion covers fields, arguments, enum values, and fragments, and validation errors show inline.
- Subscriptions are out of scope for v1 (confirmed by decision 144).

### 4.9 Performance and footprint budgets (setup defaults)

These are targets, not measured facts. M6 produces the first real numbers, and DECISIONS records them.

| Metric | Budget (AOT release, mid-range machine) |
|---|---|
| **CLI:** `inu send` overhead to a loopback server, cold (start + send + history write + exit) | ≤ 75 ms |
| **CLI:** binary size | ≤ 25 MB |
| **GUI:** cold start to interactive window | ≤ 1.0 s |
| **GUI:** idle working set, one empty request tab | ≤ 120 MB |
| **GUI:** UI-thread stall during any operation | none > 50 ms |
| **GUI:** 20 MB minified JSON, from last byte to first visible preview | ≤ 1.5 s |
| **GUI:** working set after loading that response | ≤ 400 MB |
| CLI request appearing in an open GUI | ≤ 1.5 s |

The bar that matters is a measurement against Bruno (GUI) and curl (CLI) on the maintainer's oldest real machines. CI reports relative budgets on every platform it builds; it doesn't fail on them (decision 93).

*Measured by M6 (decision 73):* the footprint harness (`bench/Inu.Footprint`, `make footprint`) reports these on every CI run for Linux, Windows, and both macOS architectures, and flags a regression of more than 15% over each platform's baseline. *Since decision 93* it reports and never fails CI: shared runners swing by more than that between runs of the same binary.

## Intended architecture

*Intended until M0 makes `docs/ARCHITECTURE.md` as-built.*

```
src/
  Inu.Core/       # pure: models, engine, variables, history store, Bruno I/O, GraphQL schema logic
                  # NO Avalonia, NO console I/O, NO static mutable state
  Inu.Cli/        # `inu` console app: argument parsing, curl-subset parser, output formatting
                  # references Core only
  Inu.App/        # Avalonia desktop app: views + thin view-models over Core
tests/
  Inu.Core.Tests/
  Inu.Cli.Tests/          # in-process: run the CLI entry point with fake stdout/stderr/TTY against Kestrel
  Inu.App.Tests/          # Avalonia.Headless view-model and interaction tests
  Inu.Architecture.Tests/ # enforces the boundary rules
bench/
  Inu.Bench/              # BenchmarkDotNet + footprint harness for both binaries
fixtures/
  bruno/                  # sample collections for round-trip tests
  curl/                   # curl command lines with expected parsed requests
```

**Boundary rules:**
- `Inu.Core` references no UI or console assembly. It reaches the filesystem, the secret store, and the clock only through injected abstractions.
- `Inu.Cli` must not reference Avalonia.
- The CLI and the GUI never talk to each other directly. They share state through the history store, and the only exception is the `inu open` handoff.
- The architecture tests fail the build if any of these rules is broken.

**AOT rule:** every project sets `IsAotCompatible=true`. Trim and AOT analyzer warnings are errors. Reflection-based libraries are not allowed.

**`inu open` handoff:**
- The GUI listens on a per-user named pipe (`inu-<user>`). On Unix, .NET implements named pipes as Unix domain sockets.
- `inu open <id>` sends the id over the pipe. If nothing is listening, it launches the GUI with `--open <id>`, using `open -a INU --args …` on macOS.
- The pipe accepts only one message type, an "open this history id" request. It ignores anything else.
- *As built (decision 81):* on macOS and Linux the socket is `inu.sock` in the history directory, which both front ends already agree on, rather than `inu-<user>` in the temporary directory, which a shell with its own `TMPDIR` would look for in the wrong place.

## Testing strategy

- **Engine:** an in-process Kestrel server on loopback, with endpoints for each awkward case. Echo endpoints return the raw request exactly as received, so tests can assert byte-for-byte on header case, order, duplicates, and bodies.
- **CLI:**
  - Tests run the CLI's entry point in-process with injected stdout and stderr streams, a fake TTY flag, and a temporary history directory.
  - They assert on stdout bytes, stderr text, exit code, and the resulting history row.
  - Golden tests in `fixtures/curl` map curl command lines to expected parsed requests.
  - Separate tests prove unsupported flags fail by name.
- **History concurrency:** two writer processes plus a reader, run as separate test processes against one database. Asserted: no lost entries, no `SQLITE_BUSY` surfaced to the user, and the reader sees new rows.
- **Bruno round-tripping:** golden-file tests over `fixtures/bruno`. Each fixture is read and written back, and the output must be identical byte for byte.
- **GraphQL:** an in-process Hot Chocolate server with a fixture schema. Completion tests assert the suggestions at given cursor positions.
- **GUI:** Avalonia.Headless tests drive the view-models and key interactions, asserting on state rather than pixels.
- **Performance:** BenchmarkDotNet covers the hot paths. A footprint harness launches both AOT binaries and reports startup time and working set, and CI reports a regression of more than 15% against the stored baseline (decision 93).
- **Network:** no test touches the internet.

## Risks and unknowns

| Risk | Found out by |
|---|---|
| System.CommandLine or Microsoft.Data.Sqlite isn't AOT-clean | M2 / M3 (both have fallbacks: a hand-rolled parser, or file-per-entry storage with an index) |
| SQLite WAL misbehaves when the history directory is on a network or redirected home folder | M3. If so, document a local-only data directory requirement. |
| CLI startup overhead from the history write misses budget on old machines | M3 benchmark, M6 hardware run |
| macOS quarantines an unsigned `inu` CLI | M6. This is tied to the code-signing question. |
| AvaloniaEdit and TextMate choke on huge documents even after pretty-printing | M5 |
| Real GUI footprint on old hardware doesn't beat Bruno by enough to matter | M6 go/no-go |
| `HotChocolate.Language` isn't trim or AOT clean | M12 (a one-hour spike; check it early). *Checked in M12:* clean, and not used (decision 137) |
| Bruno's format changes under us | M8 / M9 (pin fixtures to a Bruno version) |
| Byte-identical round-tripping of Bruno's YAML format needs a lossless reader and writer; general YAML libraries reformat on write, and the common one (YamlDotNet) is reflection-based unless its static generator is used | M8 / M9, if the format question chooses YAML (*setup addition*) |
| `SocketsHttpHandler` hides timing phases or normalises something it shouldn't | M1 |
| The nightly cloud session can't install the .NET SDK | *Checked at setup:* `dot.net` and `builds.dotnet.microsoft.com` are blocked on the default network, but Ubuntu 24.04's own archive carries `dotnet-sdk-10.0` and `dotnet-sdk-aot-10.0`, and the session-start hook installs from there (decision 20). NativeAOT publish worked in a spike. |
| macOS and Windows problems are invisible to the Linux-only nightly agent | M6 CI matrix |
| Repo ownership and IP | Settled by the maintainer before merging the setup PR (decision 19) |

## Milestones

The task-level breakdown, with Needs and acceptance criteria, is in `docs/ROADMAP.md`. In brief:

- **M0** Bootstrap the toolchain: solution, pinned SDK, `make check`, architecture tests, AOT publish, CI on.
- **M1** Request engine: send exactly what was specified, capture exactly what came back.
- **M2** `inu send`: curl-style requests from the terminal, with the output rules and exit codes.
- **M3** Shared history store: every send saved; `inu history`.
- **M4** GUI first slice: request editor, response pane, live history sidebar.
- **M5** Large and awkward responses in the GUI.
- **M6** Release builds for win-x64, osx-arm64, osx-x64, and the footprint harness.
- **M7** `inu open` handoff from terminal to GUI.
- **M8** Bruno collections (read).
- **M9** Bruno collections (write), and saving from history.
- **M10** Variables, environments, and `inu run`.
- **M11** Auth: Basic, Bearer, API key, OAuth2 client credentials.
- **M12** GraphQL with schema-aware completion.
- **M13** Import from Postman, Insomnia, and pasted curl.
