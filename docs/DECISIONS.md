# Decisions

Short records of choices that would otherwise get re-litigated. Each says what was decided and why, in a few lines; the PR that landed it has the detail. Append as they are made, and amend rather than delete when one is reversed. Code comments cite these by number, so numbers are never reused or renumbered.

Decisions marked *setup default* were made while bootstrapping, without asking. Most come straight from the maintainer's implementation plan; the maintainer may overrule any of them in review of the setup PR.

---

### 1. .NET 10 and Avalonia 12

C# on .NET 10 with Avalonia 12 for the GUI. .NET 10 is LTS and .NET 11 is STS, and an internal tool should favour the longer support window. The stack is one a C# team can maintain, and Avalonia gives a native-rendered UI on Windows and macOS with no webview. Electron and webview-based toolkits were rejected on footprint (CLAUDE.md priority 3). *Setup default.*

### 2. One reviewable pull request per night

Work lands as one PR per night, from a scheduled routine running `/nightly`, sized as one complete change rather than to a line count. This keeps `master` releasable and a human on every change. The procedure lives in `.claude/commands/nightly.md` so it can be improved by ordinary PRs. See `CLAUDE.md`.

### 3. CI is gated until M0

`.github/workflows/ci.yml` skips its checks until the project manifest (`Inu.slnx`) exists, so the setup PR is green without pretending to test anything. M0 removes the gate as part of its acceptance criteria. *Done in M0:* CI now runs `make check` and `make publish-aot` on every pull request and push to `master`.

### 4. Core is pure; the CLI and the GUI are thin shells that share only the history store

`Inu.Core` holds every behaviour worth testing, references no UI or console assembly, holds no static mutable state, and reaches the filesystem, secret store, and clock through injected abstractions. `Inu.Cli` never references Avalonia. The two front ends communicate only through the history store, plus the one-message `inu open` pipe. This is what lets wire fidelity and history concurrency be tested in-process against loopback Kestrel, and it is enforced by `Inu.Architecture.Tests`.

### 5. NativeAOT from day one, for both binaries

Every project sets `IsAotCompatible=true`; trim and AOT analyzer warnings are errors and are never suppressed; reflection-based libraries are not allowed. Retrofitting AOT later is expensive, and enforcing it from M0 costs little. *Setup default.*

### 6. Two binaries (`inu` and INU), not one

Windows can't handle a console app and a GUI app well in a single exe: a console-subsystem exe opens a console window when it launches a GUI, and a GUI-subsystem exe can't write cleanly to the console that launched it. Keeping the CLI free of Avalonia is also what makes its startup fast. *Setup default.*

### 7. CLI before GUI in the roadmap

`inu send` is the cheapest slice the maintainer can actually use. It also forces the engine and the history store to exist before the GUI depends on them. *Setup default.*

### 8. Curl subset, with refusal by name

`inu send` supports a documented subset of curl's flags (PLAN §4.3). Any other flag is a usage error that names it and suggests the nearest supported one. Silently ignoring a flag would break the first priority, wire fidelity. *Setup default.*

### 9. History is on by default in the CLI

Every `inu send` is recorded, with `--no-save` and `INU_NO_HISTORY=1` to opt out. The CLI-to-GUI workflow only works if saving is the default; scripts and CI can opt out. *Setup default.*

### 10. SQLite in WAL mode as the history store

It's the standard answer for several processes sharing a store. A directory of files would need hand-built locking and indexing. Bodies over 256 KB live beside the database as content-addressed files. *Setup default; AOT cleanliness verified in M3.*

### 11. The GUI polls `PRAGMA data_version` instead of using file watchers

File watchers are unreliable across platforms and network home directories, and the poll (about once a second while visible) is cheap. *Setup default.*

### 12. CommunityToolkit.Mvvm over ReactiveUI

It's AOT-safe (source generators) and simpler. *Setup default.*

### 13. AvaloniaEdit + TextMate for editing

No webview means a low footprint and no JavaScript. The package IDs are `Avalonia.AvaloniaEdit` and `AvaloniaEdit.TextMate` (12.0.0 at setup); the old `AvaloniaEdit` ID is abandoned at 0.10.12. *Setup default.*

### 14. Bruno compatibility instead of a custom format

Collections stay in git and can be shared with an existing tool, so INU reads and writes Bruno's format, round-trips it byte for byte, and never adds INU-specific extensions. Which of Bruno's two formats comes first is an open question in the roadmap (blocks M8). *Setup default.* *Answered in decision 43:* OpenCollection YAML first, `.bru` second.

### 15. An in-process Kestrel fixture for engine and CLI tests

Tests are deterministic and run offline, and echo endpoints that return the raw request let them assert exactly what was sent over the wire. *Setup default.*

### 16. The footprint budgets are targets until M6 measures them

PLAN §4.9's numbers are setup defaults. M6 records the first measured baselines here, and CI then fails on a regression of more than 15%. Changing a budget is the maintainer's call. *Setup default.*

### 17. No TreeDataGrid until its licence is confirmed

Use Avalonia's virtualizing list controls instead. *Setup default.*

### 18. Unsigned releases until code signing is resolved

M6 produces unsigned artifacts. Whether signing certificates exist is an open question in the roadmap. *Setup default.* *Answered in decision 44:* unsigned for now; signing is later polish.

### 19. This repository is the project's home, under the name INU

The plan asked that repo home, ownership, and the name be settled before any code exists. The maintainer created this public repository under the name `inu`, and merging the setup PR (which contains no code) confirms both; ownership and IP are the maintainer's to settle, not the loop's. At setup, the NuGet package ID `inu` was unregistered; Homebrew, winget, and trademark searches were not reachable from the setup session. Fallback names if one turns out to be taken: MARU, SHIBA. *Setup default.*

### 20. Cloud sessions install the .NET SDK from Ubuntu's archive

The default cloud network blocks `dot.net` and `builds.dotnet.microsoft.com`, so `dotnet-install.sh` can't run there. Ubuntu 24.04's own archive (reachable as a package mirror) carries `dotnet-sdk-10.0` and `dotnet-sdk-aot-10.0` (10.0.115 at setup); installing them took about 8 seconds, and a NativeAOT hello-world published and ran. `.claude/hooks/session-start.sh` installs from there, and falls back to `dotnet-install.sh` only if the pinned SDK isn't available that way. The same apt pass adds `sqlite3` and GNU `time` for `/nightly`'s hands-on checks. Verified at setup from a clean container: about 9 seconds cold, 0.1 seconds when everything is present. *Setup default.*

### 21. The SDK pin and the shared build settings

`global.json` pins SDK **10.0.115** with `rollForward: latestPatch`. It is the newest 10.0.1xx SDK (released 2026-11-10 with runtime 10.0.15), and it is both what Ubuntu 24.04's `dotnet-sdk-10.0` package installs in cloud sessions and a version Microsoft publishes, so `actions/setup-dotnet` installs the identical SDK in CI. `latestPatch` lets a cloud session keep working when Ubuntu moves to 10.0.116 before the pin is bumped. Bump the pin only to a version both sources carry.

`Directory.Build.props` applies to every project, tests included: `net10.0`, `Nullable`, `TreatWarningsAsErrors`, `AnalysisLevel=latest-recommended`, `EnforceCodeStyleInBuild`, `IsAotCompatible` with the trim, AOT, and single-file analyzers on during ordinary builds. NuGet audit warnings are therefore errors too: a newly published advisory against a pinned package fails `make check` until the package is bumped, which is intended. `EnableSourceControlManagerQueries=false` because the SDK's git reader rejects repositories with SHA-256 object names (cloud session clones use them) and nothing needs the commit. `.editorconfig` turns off CA1707 under `tests/` only, because test names are sentences with underscores.

### 22. Test stack: xunit.v3 3.2.2 on the VSTest runner

xunit.v3 **3.2.2**, not the current 4.0.x, because `Avalonia.Headless.XUnit` 12.2.1 is built against xunit.v3 3.2.2 and one version across all test projects keeps them uniform. `dotnet test` runs them through `xunit.runner.visualstudio` 3.1.5 and `Microsoft.NET.Test.Sdk` 18.12.0. Its harmless "VSTEST_ARTIFACTS_DIRECTORY environment variable was not found" line comes from the test SDK being newer than the SDK's own VSTest (18.0.2). Revisit both when Avalonia ships a Headless.XUnit built on xunit.v3 4.x. None of these ship in a binary.

### 23. The GUI uses Avalonia's Fluent theme

Fluent (`Avalonia.Themes.Fluent` 12.2.1) is the stock theme, the closest to native on Windows 11, and the one Avalonia's own controls are tuned for. Simple is lighter but plainer; switching is a one-line change in `App.axaml` if M6 shows it is needed. Measured at M0 on linux-x64 (not a target, so indicative only): the AOT GUI is 19.0 MB plus 13.4 MB of native Skia and HarfBuzz, 32.3 MB in total without symbols, and an empty window idles at about 115 MB RSS under Xvfb with software rendering. That is close to the 120 MB budget before any feature exists, so M6's measurement on Windows and macOS matters, and the theme is the first thing to try if it misses. The executable's name is decision 26.

### 24. Architecture tests read IL metadata, with per-module package allow-lists

`Inu.Architecture.Tests` reads the built assemblies with `System.Reflection.Metadata` (in the BCL), not a rules library such as NetArchTest (reflection and Mono.Cecil, another dependency). Reading assembly, type, and member references catches a usage however it is spelled. Core and the CLI each have an allow-list of non-framework assemblies; "framework" means any assembly in the shared runtime directory the tests run on. A milestone that adds a package to Core or the CLI (System.CommandLine in M2, Microsoft.Data.Sqlite in M3) adds it to the list in the same PR as its DECISIONS entry. `RuleSelfTests` proves the reader sees console use, clock reads, and static mutable fields, so a rule can't pass by reading nothing. M0 demonstrated each rule failing on a deliberate violation.

### 25. What the CLI does before `inu send` exists

`inu --version` prints `inu <version>\n` to stdout and exits 0. `--help`/`-h` print usage to stdout and exit 0. No arguments prints usage to stderr and exits 1, and any other argument, including one after `--version`, is refused by name with exit 1 (PLAN §4.3's usage-error code). Output is UTF-8 without a BOM and uses `\n` on every platform. The version is `Version` in `Directory.Build.props`, **0.1.0**, without the commit hash so builds are reproducible. *Amended in M2:* `send` is now a command (decision 31), and an unknown command one letter off, or with its letters swapped, gets "Did you mean 'send'?".

### 26. The GUI executable is `INU`, and `inu` goes in a `bin/` subfolder

*Decided by the maintainer* while PR #3 was in review, answering the roadmap question it raised. PLAN §4.3's names stand: the desktop app's executable is `INU` and the CLI is `inu`. Windows and macOS's default filesystems ignore case, so the two can't share a directory. Installs put `INU` at the install root and `inu` in a `bin/` subfolder that goes on the PATH: `INU.exe` and `bin\inu.exe` on Windows; on macOS the app is `INU.app`, and M6 decides where its `bin/` folder lives. `Inu.App.csproj` sets `AssemblyName` to `INU` (the project and namespaces keep `Inu.App`), and `make publish-aot` still writes the two to separate `cli/` and `app/` directories. M6 builds this layout, and M7 launches the GUI from it.

### 27. The engine speaks HTTP/1.1 itself instead of using `SocketsHttpHandler`

*M1.* PLAN §4.1 named `HttpClient` over `SocketsHttpHandler`, and its risks table flagged that the handler might normalise what it shouldn't. Checked at M1: given `x-a: 1`, `accept`, `X-B`, `x-a: 3`, and `content-type`, it sent `Host` first (unasked), `x-a: 1, 3` on one line, `Accept` and `Content-Type` re-cased, and `Content-Length` added after the content headers. That fails three of M1's acceptance criteria, and no handler setting turns it off. So `RequestEngine` (in `Inu.Core/Http`) opens the socket, does TLS with `SslStream` (ALPN `http/1.1`), writes the request head itself from an ordered list of `HttpHeader` lines, and parses the response by hand. Consequences, each deliberate:

- **Nothing is added.** No `Host`, `User-Agent`, `Accept`, `Accept-Encoding`, or `Connection`. `RequestDefaults.For` gives front ends curl's three defaults (`Host`, `User-Agent: inu/<version>`, `Accept: */*`, plus `Content-Length` for a body) as ordinary, visible, removable headers.
- **Body framing is checked, not fixed.** A non-empty body needs a matching `Content-Length` or `Transfer-Encoding: chunked`; otherwise the send is refused (`InvalidRequest`) with the header to add, because the server would read those bytes as another request. `Host` is not required: a request without it is sent as written.
- **Encodings.** Header values go out as UTF-8. Response header bytes are read as UTF-8 when valid, otherwise Latin-1, which keeps one character per byte.
- **HTTP/1.1 only, one connection per hop, no pooling.** HTTP/2 has no header case to preserve. Every hop pays DNS and connect again, which is also what makes those phases measurable on every send.
- **No proxy support yet.** The handler would have honoured `HTTP(S)_PROXY`; this engine connects directly. Proxy support is scheduled as M14 (decision 35).
- **Every timing phase is measured:** DNS (null for an IP literal), connect, TLS (null for `http://`), send, wait (time to first byte), download, total, all from the injected `TimeProvider`. None is unavailable or estimated.
- **Bodies are held in memory**, up to 2 GB (a larger one is refused as a protocol error), and decoded with the BCL's gzip, zlib/raw deflate, and Brotli streams, capped at the same 2 GB. M5's spill-to-disk buffer replaces this.

Measured on linux-x64 with a throwaway NativeAOT harness over Core (the CLI doesn't reference the engine until M2): zero trim or AOT warnings; 7.3 MB binary; plain HTTP to loopback about 10 ms cold at 17 MB peak RSS; a 25 MB chunked body about 160 ms at 76 MB peak; HTTPS about 90 ms cold, of which the first TLS handshake (OpenSSL load and RSA) was 66 ms.

### 28. URLs are split by hand, and only non-ASCII and spaces are escaped

*M1.* `System.Uri` canonicalises paths and escapes, so `RequestUrl` splits the URL itself. The request target is the path and query exactly as typed (dot segments, `%2F`, `+`, a lone `%`, `[` all kept), except that non-ASCII characters and spaces, which a request line can't carry, are percent-encoded as UTF-8. The fragment is never sent. A Unicode host becomes its IDN ASCII form. The default `Host` keeps the authority as typed, including an explicit default port. Refused with a message rather than guessed at: no scheme (curl would assume `http://`; M2's parser can do that visibly), schemes other than http and https, `user:pass@` in the URL (credentials belong in a header), IPv6 zone ids, control characters, and unpaired surrogates.

### 29. Following redirects works like curl's `-L`, and every rewrite is recorded

*M1.* Off by default. When on, the cap is 50 (curl's `--max-redirs` default), the timeout covers all hops together, and each hop is an `Exchange` holding the request actually sent. Rewrites: 303 turns any method but HEAD into GET, and 301 and 302 turn POST into GET; either way the body and its `Content-Length`, `Content-Type`, `Transfer-Encoding`, and `Content-Encoding` headers are dropped. 307 and 308 repeat the method and body. On a change of origin (scheme, host, or port), `Authorization`, `Cookie`, and `Proxy-Authorization` are dropped and a `Host` header is rewritten to the new authority; on the same origin a custom `Host` is kept. A `Location` resolves with `System.Uri` (RFC 3986 resolution, which is correct for a server-supplied reference). Reaching the cap, or a `Location` INU can't follow, ends with `RedirectStopped` and the last redirect as the response. *Amended by decision 39:* with `SendOptions.KeepMethodOnRedirect` (the CLI's `-X`), the method is kept on every hop as curl's `-L` keeps it. *Amended by decision 46:* when the body is dropped, the user's own `Content-Type` and `Content-Encoding` stay; only the front end's defaults and the framing headers go.

### 30. Shared test fixtures live in `tests/Inu.Testing`, and the architecture tests keep the two front ends apart

*M1.* `Inu.Testing` is a plain library (not a test project; `tests/Directory.Build.props` only makes `*.Tests` projects into xunit executables) that any test project can reference: `LoopbackServer` (in-process Kestrel on loopback, HTTP, HTTPS with a fresh self-signed certificate, and `[::1]` where the OS has IPv6, with `/echo` returning the raw request bytes captured by connection middleware below Kestrel's parser), `RawServer` (a TCP listener for scripted, malformed, or truncated responses, and for requests Kestrel would reject, such as one without `Host`), and `FakeHostResolver`. It uses the shared ASP.NET Core framework, so it adds no package. The `[::1]` end-to-end test skips, saying why, on a machine that can't bind IPv6 loopback (the nightly container can't; GitHub's runners can).

The architecture tests failed on a clean build of `master` after decision 26: `inu.dll` and `INU.dll` differ only in case, and MSBuild dedupes copy-local files case-insensitively, so `inu.dll` silently never reached the test folder. M0's last CI run hit a GitHub `startup_failure`, so CI never saw it. The test project now builds both front ends without referencing them and copies each into its own folder under `modules/`, where `AssemblyMetadata` finds it by exact name.

### 31. Commands are routed by hand, not with System.CommandLine

*M2.* System.CommandLine 3.0.0 is AOT-clean: a NativeAOT spike routing `inu send` published with zero warnings. It still costs more than it gives. Against the same routing written by hand, it added 1.5 MB to the binary (3.1 MB against 1.6 MB), about 2.8 ms to every start (5.6 ms against 2.8 ms, mean of 200 runs on linux-x64), and 6.6 MB of peak RSS. Its defaults also fight curl's argv: it claims `-h` and `--help` at every level, and it expands `@file` arguments as response files, which would turn `--data-binary @body.json` into the file's tokens unless turned off. `inu` has one command now and four planned (`send`, `history`, `open`, `save`, `run`), and `send`'s flags need curl's own parser anyway, so `CliApp` matches the command name and hands the rest of argv to that command. Nothing was added to `CliAllowedPackages`. Revisit if the command set grows to the point where hand-written help and routing get hard to keep consistent.

### 32. `inu send`'s output rules and exit codes

*M2*, filling in what PLAN §4.3 left open (confirmed in review, except the default status line; see decision 40):

- **stderr by default** carries the final status line exactly as received (`HTTP/1.1 200 OK`), and nothing else unless there is a warning or an error. `-i` replaces it with every hop's status line and headers; `-v` replaces that with the request head exactly as written to the connection (`>`), the response head (`<`), body sizes, and each hop's timing (`*`). Output is ASCII-only in inu's own words so a Windows console on a legacy code page shows it intact.
- **On a terminal**, a body whose `Content-Type` is JSON (`*/json` or `+json`, UTF-8 or no charset) and which is exactly one valid, UTF-8 JSON value is indented by two spaces. Every token's bytes are copied as received, so escapes and number spellings never change, and keys, strings, and `null` are coloured as jq colours them. `NO_COLOR`, `TERM=dumb`, or a Windows console that refuses virtual-terminal mode turns colour off. Anything else prints as received.
- **The binary guard** is curl's: a body containing a NUL byte isn't printed to a terminal without `-o <file>`, `-o -`, or `--force`. It exits **1**, since the fix is a change to the command. When the body is encoded and `--compressed` wasn't given, the message says so.
- **`--compressed`** sends `Accept-Encoding: deflate, gzip, br` and decodes. Without it, a body is printed exactly as it came over the wire even if the server compressed it anyway, as curl does.
- **`-f`** on a 4xx or 5xx writes no body (not to stdout, not to `-o`), says so on stderr, and exits **3**.
- **Exit codes:** `Completed` is 0; `InvalidRequest` (the engine refused the request as written), a usage error, an unreadable `@file`, an unwritable `-o` or stdout is **1**; DNS, connect, TLS, timeout, a dropped or malformed response, and a redirect chain cut short (`RedirectStopped`, curl's exit 47) are **2**; `-f` with 4xx/5xx is **3**; Ctrl+C is **130**, with nothing printed. A reader closing the pipe early (`| head`) ends quietly with 0: .NET's Unix console stream treats EPIPE as success.
- **Ctrl+C:** `Program` registers SIGINT (`PosixSignalRegistration`, which is Ctrl+C on Windows too). The first cancels the request and inu exits once the engine returns; a second falls through to the default handler and ends the process. Stdin for `@-` is read asynchronously under the same token before anything is sent, so Ctrl+C also works while inu waits on a terminal nobody has typed into.
- **`--no-save`** is accepted and does nothing until M3.

*Amended by decision 40:* stderr is quiet by default; the status line is printed only with `-i` or `-v`.

### 33. How curl's request options become a request

*M2.* The aim is the request curl would send for the same argv, with every header visible in the `RequestSpec` (decision 27).

- **Default headers, in curl's order:** `Host`, then `Authorization` from `-u`, `User-Agent: inu/<version>`, `Accept: */*`, and `Accept-Encoding` with `--compressed`; then every `-H` in order; then `Content-Length` and curl's `Content-Type: application/x-www-form-urlencoded` when there is a data option. A `-H` naming a default replaces it, in the `-H` position, as curl does.
- **`-H` forms:** `Name: value` sends it; `Name:` removes it (a default, or an earlier `-H`); `Name;` sends it with an empty value; `@file` reads one header per line. A header with no colon is refused, without echoing it. The value starts after the colon and any spaces or tabs, and the engine writes `Name: value`. curl sends the user's text verbatim, so `-H 'X:1'` reaches the wire as `X:1` from curl and `X: 1` from inu; the usual `Name: value` spelling is byte-identical.
- **Bodies:** `-d` is literal or `@file` with every CR and LF removed; `--data-binary` is literal or `@file` exactly; `--data-raw` is always literal; `@-` reads stdin. Repeats are joined with `&`. A data option makes the method POST unless `-X` says otherwise. A user-given `Transfer-Encoding: chunked` replaces `Content-Length`.
- **`-u user`** without a password is refused (inu doesn't prompt).
- **A URL without `://`** goes over `http://`, as in curl, with a warning naming the URL used (decision 28).
- **Parsing:** short switches bundle (`-fL`), a short option's value may be attached (`-XPOST`), and long options never take `=value` (curl doesn't); `--request=POST` is refused with the right spelling. `-o` given twice is refused; for other options the last one wins, as in curl.
- **Not curl:** with `-L`, a redirect rewrites the method by decision 29's rules even after an explicit `-X POST`; curl would keep sending the `-X` verb (without the body) to every hop. The `-v` trace shows each hop's request.
- **A JSON `Content-Type` with a body that isn't valid JSON** is sent as written, with a warning that names Windows PowerShell 5.1's habit of stripping double quotes from native arguments, the commonest cause.
- **Unsupported options:** 160 spellings of curl options outside the subset map to a hint naming what to use instead (`SendOptionTable.Unsupported`); none suggests `-k`. Anything else gets the closest supported long option within two edits, or a case hint for a short option, or a pointer to `inu send --help`.
- **Where the parser lives:** in `Inu.Cli`, as `CLAUDE.md` places it. M13's GUI paste-a-curl needs it too and can't reference the CLI; see the roadmap's open question.

*Amended:* `-H` lines are now sent exactly as typed (decision 38); an explicit `-X` survives redirects (decision 39); `--json` is curl's, refused, and inu's switch is `--json-result` (decision 37); the parser moves to Core in M13 (decision 41).

### 34. The `--json` object

*M2.* One object, on one line when stdout isn't a terminal and indented when it is, written with `Utf8JsonWriter` (no reflection). Top level: `outcome` (`completed`, `invalidRequest`, `dnsFailed`, `connectFailed`, `tlsFailed`, `timedOut`, `cancelled`, `connectionLost`, `protocolError`, `redirectStopped`), `error`, `historyId` (`null` until M3), `statusCode` (the final response's, or `null`), `totalMs` (all hops), and `exchanges`, one per hop: `request` (`method`, `url`, `headers` as `{name, value}`, `bodySizeBytes`), `remoteAddress`, `response` (`httpVersion`, `statusCode`, `reasonPhrase`, `headers`, `trailers` if any, `encodedSizeBytes`, `decodedSizeBytes`, `decoding`, `decodingNote`) or `null`, and `timing` (`dnsMs`, `connectMs`, `tlsMs`, `sendMs`, `waitMs`, `downloadMs`, `totalMs`, milliseconds to three places, `null` for a phase that didn't happen). The value of a sensitive request header (`Authorization`, `Proxy-Authorization`, `Cookie`) is replaced by `"redacted": true`. No body is included; `-o` still writes it. It is printed for failures too, and the exit code is unchanged by it. *Amended by decision 37:* the switch is `--json-result`.

### 35. Proxy support is scheduled, and `inu send` doesn't warn about proxy variables meanwhile

*Decided by the maintainer* in review of PR #5 (open question Q1). Proxies will be needed early, so "Upstream HTTP proxy settings" moved from Ideas into the roadmap as M14, placed right after M3. Until it lands, `inu send` connects directly and says nothing when `http_proxy`, `https_proxy`, or `ALL_PROXY` is set. Amends decision 27's "no proxy support yet".

### 36. curl's output-only flags stay refused

*Decided by the maintainer* (Q2). `-s`, `-S`, `-g`, `--http1.1`, and the other flags that would change nothing in inu are refused by name like any other unsupported option, with a hint to remove them (decision 33). They are not accepted as no-ops.

### 37. `--json` is curl's; inu's JSON summary is `--json-result`

*Decided by the maintainer* (Q3), with the principle behind it: **on the CLI, be consistent with curl wherever possible.** PLAN §4.3 called the summary switch `--json`, but curl 7.82's `--json <data>` sends a JSON body, so inu's switch is renamed `--json-result` (same object, decision 34) and `--json` is refused by name as an unsupported curl option, with a hint to use `-d` plus the two headers, and a pointer to `--json-result`. Implementing curl's `--json <data>` is under Ideas. `inu history` (M3) has no curl counterpart, so its `--json` keeps PLAN's name; M3 may revisit that.

### 38. `-H` lines go on the wire exactly as typed

*Decided by the maintainer* (Q4), amending decision 33. `HttpHeader` carries a `Separator`, the colon and any spaces or tabs after it, `": "` by default, and `RequestWriter` writes `Name`, `Separator`, `Value`, refusing a separator that isn't a colon followed only by spaces or tabs (so it can't split a line). The CLI keeps what was typed: `-H 'X:1'` goes out as `X:1`, `-H 'X:   2  '` keeps every space, and `-H 'X;'` goes out as `X:`, all as curl sends them. Response headers are unchanged: they are still parsed into a name and a trimmed value.

### 39. An explicit `-X` survives redirects, as in curl

*Decided by the maintainer* (Q5), amending decisions 29 and 33. `SendOptions.KeepMethodOnRedirect`, which the CLI sets whenever `-X` is given, makes every hop under `-L` use that method. The body (and its `Content-Length`, `Content-Type`, `Transfer-Encoding`, and `Content-Encoding`) is dropped exactly where curl's `-L` switches to GET: after a 301 or 302 when the request carried a body, and after any 303; 307 and 308 repeat everything. This follows curl's `lib/http.c` (`follow_switch_get`, `http_switch_to_get`) as read on master during this change: with `-L` (`CURLFOLLOW_ALL`) the custom method word is kept, and only the newer follow mode behind curl's `--follow` drops it. Without `-X`, decision 29's rewrite applies unchanged. `--follow` is refused with a hint to use `-L`.

### 40. stderr is quiet by default, like curl's

*Decided by the maintainer* (Q6), amending decision 32. A successful `inu send` without `-i` or `-v` writes nothing to stderr, whatever the status; PLAN §4.3's "stderr gets status" now means "status, with `-i` or `-v`". Warnings, errors, and `-f`'s message still go there. The rest of decision 32 stands, unchallenged in review: the binary guard and an unwritable output exit 1, a stopped redirect chain exits 2, and a reader closing the pipe early ends quietly with 0.

### 41. The curl parser moves into Core when M13 starts

*Decided by the maintainer* (Q7). M2 built the curl-subset parser in `Inu.Cli`, as `CLAUDE.md` places it. M13's paste-a-curl moves `SendArguments`, `RequestBuilder`, and `SendOptionTable` into `Inu.Core`, puts `@file` and `@-` reads behind an injected abstraction, and updates `CLAUDE.md` and the architecture tests to match.

### 42. On a Windows console, `inu` writes UTF-8 and restores the code page afterwards

*Decided by the maintainer* (Q8). When stdout is a Windows console, `inu` sets the console's output code page to UTF-8 (65001) while it runs and restores the original on exit, so non-ASCII JSON isn't mojibake on code pages 437 or 1252. Built and verified in M6 on the Windows runner, alongside the virtual-terminal and Ctrl+C checks M2 couldn't run on Linux.

### 43. Bruno: OpenCollection YAML first, `.bru` second, behind one interface

*Decided by the maintainer* (Q9). M8 and M9 read and write Bruno's OpenCollection YAML through a collection-format interface; `.bru` follows as its own task (M15) behind the same interface. Byte-identical round-tripping still means hand-written lossless readers and writers, not a general YAML library. Amends decision 14.

### 44. Releases stay unsigned; code signing is later polish

*Decided by the maintainer* (Q10). M6 ships unsigned artifacts with the documented workarounds (decision 18). Code signing (an Apple Developer ID and a Windows certificate) is under Ideas as a later polish step.

### 45. Builds opt out of Avalonia's build-time telemetry

*Decided by the maintainer* (Q11). `Avalonia.BuildServices`, which every Avalonia package pulls in, runs a collector during GUI builds that posts build telemetry to `av-build-tel-api-v1.avaloniaui.net`; it never runs in the shipped app. `AVALONIA_TELEMETRY_OPTOUT=1` is exported by the `Makefile`, set in CI's environment, and persisted by the session-start hook. Checked locally: a GUI build without it wrote a new event file under `~/.local/share/AvaloniaUI/BuildServices`, and the same build with it wrote none. Avalonia 12's package README says the opt-out is honoured for builds with no Avalonia licence (this repository has none) or a paid one, and ignored when every licence found is a Community or trial licence; adding such a licence key would turn telemetry back on.

### 46. A redirect that drops the body keeps the user's own headers, as curl does

*Decided by the maintainer* in review of PR #5, amending decision 29. When a redirect drops the body (decision 29's rewrites, or decision 39's), the front end's own body headers go with it and the user's stay: `SendOptions.DefaultHeaderNames` names the headers the front end added (the CLI passes every curl-style default it put in the request), and only `Content-Type` and `Content-Encoding` from that set are dropped. So `inu send -d '{}' -H 'Content-Type: application/json' -L` keeps that `Content-Type` on the GET after a 302, as curl does. One deliberate difference: `Content-Length` and `Transfer-Encoding` are always dropped with the body, even when the user gave them, because without the body they would misframe the request. curl sends a user's `Content-Length` anyway and the server waits for bytes that never come; inu's engine would refuse that hop outright.

### 47. History's "saved as" line appears only with `-v`

*Decided by the maintainer*, for M3. PLAN §4.3 printed the history id on every `inu send` (`→ saved as 7f3a2c`); with stderr quiet by default (decision 40), it is printed only with `-v`. Bare `inu open` opens the latest entry, and `inu history` lists the rest, so the id is rarely needed by hand. `--json-result`'s `historyId` carries it for scripts.
