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
- **No proxy support yet.** The handler would have honoured `HTTP(S)_PROXY`; this engine connects directly. Proxy support is scheduled as M14 (decision 35). *Amended by decision 56:* it is built, and with proxy credentials the engine adds `Proxy-Authorization` to an absolute-form request, visibly.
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

*Amended by decision 40:* stderr is quiet by default; the status line is printed only with `-i` or `-v`. *Amended by decision 56:* a tunnel the proxy refused (`TunnelFailed`) exits 2, like the other transport failures.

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

*M2.* One object, on one line when stdout isn't a terminal and indented when it is, written with `Utf8JsonWriter` (no reflection). Top level: `outcome` (`completed`, `invalidRequest`, `dnsFailed`, `connectFailed`, `tlsFailed`, `timedOut`, `cancelled`, `connectionLost`, `protocolError`, `redirectStopped`), `error`, `historyId` (`null` until M3), `statusCode` (the final response's, or `null`), `totalMs` (all hops), and `exchanges`, one per hop: `request` (`method`, `url`, `headers` as `{name, value}`, `bodySizeBytes`), `remoteAddress`, `response` (`httpVersion`, `statusCode`, `reasonPhrase`, `headers`, `trailers` if any, `encodedSizeBytes`, `decodedSizeBytes`, `decoding`, `decodingNote`) or `null`, and `timing` (`dnsMs`, `connectMs`, `tlsMs`, `sendMs`, `waitMs`, `downloadMs`, `totalMs`, milliseconds to three places, `null` for a phase that didn't happen). The value of a sensitive request header (`Authorization`, `Proxy-Authorization`, `Cookie`) is replaced by `"redacted": true`. No body is included; `-o` still writes it. It is printed for failures too, and the exit code is unchanged by it. *Amended by decision 37:* the switch is `--json-result`. *Amended by decision 56:* each exchange also has `proxy` (`authority`, `settingName`, or `null`), `tunnel` (`target`, redacted `headers`, and the proxy's `response` status, headers, and `bodySizeBytes`, or `null`), and `timing.tunnelMs`; the outcome may be `tunnelFailed`.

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

### 48. Microsoft.Data.Sqlite 10.0.15 in Core, with e_sqlite3 beside each binary

*M3.* The history store uses Microsoft.Data.Sqlite **10.0.15** (the line that tracks .NET 10; 11.0.0 is current), which brings SQLitePCLRaw 2.1.13 and the native `e_sqlite3` library, SQLite 3.53.3. Checked under NativeAOT, first in a throwaway spike and then in `make publish-aot`: zero trim or AOT warnings. On linux-x64, `inu` went from 7.3 MB to 8.3 MB, plus `libe_sqlite3.so` at 1.4 MB beside it (9.7 MB in all, against the 25 MB budget); the GUI binary is unchanged at 19.0 MB because it doesn't use history yet, but it carries the 1.4 MB library too. Opening a connection costs about 2.5 ms cold, and a send that saves peaks at about 20 MB RSS against 14 MB with `--no-save`. The native library is a separate file (`e_sqlite3.dll`, `libe_sqlite3.dylib`), so M6's packaging puts it beside `inu` in `bin/` and beside `INU`. If it is missing, a send still prints and warns that the installation looks incomplete; it never crashes after the body. `Microsoft.Data.Sqlite` is in `CoreAllowedPackages`; the CLI reaches it only through Core.

### 49. How history is stored

*M3*, filling in what PLAN §4.4 left open.

- **One database**, `history.db` in WAL mode (`synchronous=NORMAL`), with `bodies/` beside it. Every save opens its own connection, takes the write lock with `BEGIN IMMEDIATE`, waits up to 5 s for another process (`busy_timeout`), and writes one transaction. Readers never block writers. Schema version 1 is `PRAGMA user_version`; a newer version is refused for reading and writing with a message, never migrated down.
- **`entries`** holds what `inu history` lists and filters on (id, start time, source, method, URL, host, outcome, final status, total time, final body size) as columns, and everything else in one `detail` JSON column written with `Utf8JsonWriter` and read with `JsonDocument`: the send options, the request as specified, and every hop's request, response head (headers and trailers exactly as received, interim 1xx responses), timings in ticks, and remote address. The exact request-head bytes are not stored: the request's headers rebuild them.
- **Every send that reaches the engine is saved**, failures included: DNS, connect, timeout, a refused request, and a Ctrl+C (PLAN §4.2: "the cancellation is recorded"). A usage error, which never builds a request, is not.
- **Ids** are 8 random lowercase hex digits, drawn again on a clash. PLAN's example had 6; 8 keeps clashes rare at 10,000 entries without being harder to type.
- **Bodies** are content-addressed by SHA-256 and shared between entries and hops. Up to 256 KB they are a BLOB in `blobs`; above that, a file `bodies/<hash>` written to a temporary name first and renamed into place under the write lock, so a reader never sees half a file and pruning in another process can't delete it underneath. Request and response bodies alike over 8 MB keep their first 8 MB and are marked truncated, with the original size, unless `KeepFullBodies` is set (the user's opt-in, decision 55). A truncated or missing request body makes `StoredRequest.ToRequestSpec()` return null rather than send something different.
- **Retention**: after each save, inside the same transaction, the oldest entries by start time go until there are at most 10,000 and at most 1 GB is stored, counting body sizes once each plus each entry's own record; the totals are kept by triggers so the check is one row read. The entry just saved is never pruned, even if it alone is over the size cap. Bodies no remaining entry uses, and their files, go with them.
- **Not tested here**: a history directory on a network share (PLAN's risk table). SQLite's WAL needs shared memory, which network filesystems may not provide. M6's hardware run is the first chance to see it.

### 50. Core reaches the disk only through `IFileSystem`

*M3.* `Inu.Core.Storage.IFileSystem` is the filesystem Core uses: create a directory, check, write, read, move, and delete a file. `PhysicalFileSystem` is the real one and the only Core type allowed to use `File`, `Directory`, `FileInfo`, `DirectoryInfo`, `FileSystemInfo`, `FileStream`, or `RandomAccess`. `Inu.Architecture.Tests` enforces it by reading method bodies' IL: every call, field access, and token load is attributed to its outermost declaring type, so code in a lambda or an async state machine counts as the type that wrote it. Checked by adding a `File.Exists` to `HistoryStore`, which failed the rule by name. SQLite opens the database file itself, given a path; that is the one exception, and why the "unwritable store" tests use a path under a regular file rather than a fake.

### 51. History keeps secret headers as sent

*Decided by the maintainer* in review of PR #6, amending PLAN §4.3 and the `CLAUDE.md` guardrail on secrets. History stores every request header with its value as sent, `Authorization`, `Cookie`, and `Proxy-Authorization` included, so any entry can be re-sent exactly as it was. The reasons: the database lives in the user's own data directory, most auth is short-lived JWTs, and an OS secret store (Keychain, DPAPI) would add platform code the nightly Linux machine can't run, for little gain. The known cost: a password from `-u`, or a long-lived API key or session cookie, sits in `history.db` in plain text, readable by anything running as that user.

What still keeps secrets out: `--json-result` redacts those three headers' values (`SensitiveHeaders.Default`), because that output ends up in logs and CI; `inu history` never prints headers; no error message contains a header value; and collection files (M9) still write variable references, never values. The M3 draft's `ISecretStore`, withheld headers, and the M16 task for Keychain and DPAPI were removed with this decision. This also settles open question Q1: only those three are redacted, since redaction now affects output alone.

### 52. When `inu send` saves, and what it says

*M3.* The body is printed first and history is written after, so saving never delays output (CLAUDE.md priority 2); a test watches stdout to prove the database doesn't exist yet when the body is written. With `--json-result` the save comes first, because the object carries `historyId`. The save is not cancellable: after Ctrl+C the cancelled send is recorded and nothing is printed, and a second Ctrl+C still ends the process. `--no-save` skips it, and so does `INU_NO_HISTORY` set to anything except empty or `0`; `INU_HISTORY_FULL_BODIES`, read the same way, keeps bodies over 8 MB whole (decision 55). A failed save is one warning line saying why and that the response is unaffected, and never changes the exit code. With `-v` the last line is `* Saved to history as <id>` (decision 47, in `-v`'s ASCII `*` form rather than PLAN's `→`). The directory is PLAN §4.4's on Windows and macOS; on Linux, `$XDG_DATA_HOME/inu`, else `~/.local/share/inu`. With no home directory in the environment, sends warn and `inu history` fails, each saying which variable to set.

### 53. `inu history`

*M3.* Lists the most recent 20 entries (`-n <count>`, `--all`), oldest first so the newest is next to the prompt. Filters: `--host` (exact, ignoring case and port; a Unicode host matches its IDN form), `--status` (a code or a class such as `5xx`; a send with no response never matches), `--since` and `--until` (relative `30m`/`2h`/`7d`/`1w`, a local date, a local date and time, or ISO 8601 with an offset; `--until` with a bare date includes that day). On a terminal it prints an aligned table in local time; piped, one tab-separated line per entry with no heading (id, UTC start, method, status or outcome, milliseconds, body bytes, URL), as `gh` does; `--json` prints one array, indented on a terminal. It keeps decision 37's `--json` name, since there is no curl flag to collide with. Control characters in a saved URL or method are percent-encoded on output, so a pasted escape sequence can't drive the terminal. A missing database is an empty history; an unreadable one exits 1 with a message, as an unwritable `-o` does (decision 32). Options are refused by name, with the nearest spelling or the `--opt value` form.

### 54. The first benchmark, and what saving costs

*M3.* `bench/Inu.Bench` uses BenchmarkDotNet **0.15.8**; it is never shipped, and it built with zero trim or AOT analyzer warnings, so nothing was suppressed. `make bench` runs it in Release (a few minutes; not part of `make check`). The history benchmarks run against a store already at its 10,000-entry cap, so every save also prunes, as on a machine that has used inu for a while. Measured on the nightly container (linux-x64, so indicative only), each save opening its own connection as the CLI does: a typical save (a GET with an `Authorization` header and a 6.6 KB JSON body) **2.2 to 3.3 ms** mean across two runs, a save with a 300 KB body written to a file **5.6 to 7.6 ms**, and listing the 20 most recent **0.3 to 0.4 ms**.

Cold, with the AOT `inu` against a loopback server, alternating 60 runs of each, three times: `inu send` took a median **6.3 to 7.8 ms** with `--no-save` and **12.1 to 15.3 ms** saving, so saving adds **5.6 to 7.5 ms**. That is inside the M3 bar of 10 ms, and the whole send is well inside PLAN §4.9's 75 ms. Master's `inu send` took 6.8 ms against the same server.

Most of that cost is CPU: loading the native library and opening the database. Each CLI run is also the last connection to close, so SQLite checkpoints the WAL into the database on close, with four fsyncs. These are cheap here (about 60 µs each) but may cost milliseconds each on an older laptop disk, which M6's hardware run will show.

**Tried and reverted:** turning that checkpoint off with `SQLITE_DBCONFIG_NO_CKPT_ON_CLOSE`. A save then did no fsync, but with one short-lived connection at a time the WAL never restarted: it passed 290 MB during the benchmark's 10,000-save setup, and every open slowed down as it grew. `Many_saves_one_connection_at_a_time_keep_the_WAL_small` guards against reintroducing it. If fsync cost turns out to matter on real machines, the GUI (which holds a connection open) or a periodic `wal_checkpoint(TRUNCATE)` is the place to look, not skipping the checkpoint.

### 55. Keeping bodies over 8 MB whole: an environment variable now, a GUI setting with M4

*Decided by the maintainer* in review of PR #6 (open question Q2, options A and B). PLAN §4.4 cuts history bodies at 8 MB "unless the user opts into keeping them in full". The CLI reads `INU_HISTORY_FULL_BODIES`, set to anything but empty or `0` (as `INU_NO_HISTORY` is read), and saves such bodies whole; it changes only what history keeps, never what is sent or printed. M4 adds the same switch as a GUI setting. Proposed for M4, not yet confirmed: the CLI reads that setting too, and the environment variable overrides it for a run. *Confirmed in decision 64.* Whole bodies still count toward the 1 GB cap, so a few large ones push older entries out sooner.

### 56. Sending through an HTTP proxy, the way curl does

*M14*, built as the roadmap specified (decision 35 scheduled it). Where curl's behaviour was the answer, `lib/url.c` and `lib/noproxy.c` were followed; each place inu differs is named here.

- **The engine.** `SendOptions.Proxy` (a `ProxySettings`, `null` by default) is asked once per hop, so a redirect that changes the scheme or host is routed again. An `http://` hop is sent to the proxy in absolute form (`GET http://host/path HTTP/1.1`) with exactly the headers a direct send would carry. An `https://` hop opens `CONNECT host:port` first, then TLS to the server through the tunnel, checked against the server's name. The `CONNECT` carries `Host`, the proxy's `Proxy-Authorization`, and the request's own `User-Agent` if it has one; no other request header goes to the proxy. `Exchange.Proxy` and `Exchange.Tunnel` record which proxy was used and the whole `CONNECT` exchange; `PhaseTimings.Tunnel` times it. DNS and connect are the proxy's; the server's name is never resolved locally.
- **The one header the engine adds.** With credentials, an absolute-form request gets `Proxy-Authorization` right after `Host`, where curl puts it, unless the request already has one (the user's wins, as in curl). The hop's recorded request includes it, so `-v`, `--json-result` (redacted), and history show it; it is the user's setting made visible, not a silent default. The engine owns it rather than the CLI so that it follows the proxy across redirects and never goes into a tunnel to the server. A `-H 'Proxy-Authorization: …'` still follows decision 29 and is dropped on a cross-origin redirect.
- **Answers from the proxy.** A 407 (or anything else) to an `http://` request is the response: `Completed`, printed as usual, with a warning naming the proxy and how to give credentials, and `-f` exits 3. A non-2xx answer to `CONNECT` ends the send with the new outcome `TunnelFailed` (exit 2, `tunnelFailed` in `--json-result` and history; curl exits 56): nothing reached the server, so stdout stays empty, and the proxy's status, headers, and body are kept in `Exchange.Tunnel`, shown by `-i` and `-v`. Neither is ever retried.
- **The CLI, as curl.** `-x/--proxy` for every URL, overriding the environment, `-x ""` for none. Otherwise per scheme: `http_proxy` (lowercase only), `https_proxy` then `HTTPS_PROXY`, then `all_proxy` then `ALL_PROXY`; the first that is set decides, even when empty, which means no proxy. `--noproxy` replaces `no_proxy` (then `NO_PROXY`), applies to `-x` too, and `--noproxy ""` clears an inherited list. `-U user:password` gives Basic credentials to whichever proxy is used; credentials in the proxy's address are percent-decoded and win. `-U` without a colon is refused (no prompt), and `-U` with no proxy set warns that it goes unused. A proxy for a scheme no hop uses is never parsed, so `ALL_PROXY=socks5://…` only fails a send that would go through it. On Windows, environment variable names ignore case, so `HTTP_PROXY` is the same variable as `http_proxy` there, as it is for curl.
- **Addresses.** `[http://][user:password@]host[:port][/…]`, anything after the authority ignored, port **1080** when none is given (curl's default; a connect failure says so). `https://` proxies and SOCKS (`socks4`, `socks4a`, `socks5`, `socks5h`) are refused by name as `InvalidRequest` (exit 1), as are `--socks5` and the other proxy flags outside the subset, `-p/--proxytunnel` among them.
- **`no_proxy` matching** is `Curl_check_noproxy`: entries separated by commas or blanks; the whole list `*` matches everything (`*` inside a longer list doesn't); a name matches itself or any host under it, ignoring case, one leading dot, and one trailing dot, and `*.example.com` is a literal that matches nothing; an IP literal host matches only IP entries, exactly or by CIDR prefix, and never a name. Ports play no part: an entry matches whatever the URL's port, and an entry written with a port matches nothing, as in curl. Two small differences: a Unicode entry is compared in its IDN form, and an IPv6 URL host is matched as an address (with CIDR), which is what curl's unit tests expect.
- **Not sent, on purpose:** curl's `Proxy-Connection: Keep-Alive`. inu opens one connection per hop (decision 27) and closes it, so the header would promise something untrue; without it, a proxied request's headers are byte-identical to a direct one's, which M14's acceptance asks for.
- **No secrets in messages.** `ProxyServer`, `ProxySettings`, and `ConfiguredProxy` print only the proxy's `host:port` and the setting's name. No error, warning, or `--json-result` value contains a proxy password; `-v` shows the `Proxy-Authorization` it sent, as it shows `Authorization`. History keeps the hop's request and the `CONNECT` headers as sent (decision 51), plus `proxy` and `tunnel` objects in the hop's detail, written only for hops that used a proxy, so direct entries are unchanged and older entries read the same.
- **Cost.** Measured on linux-x64 with the AOT `inu`: 8,688,872 to 8,738,200 bytes (+48 KB); zero trim or AOT warnings. A direct send with no proxy configured: median 7.9 ms on master and 8.0 ms here (60 alternating runs each, within noise), peak RSS 13.9 MB on both. With nothing set, the CLI reads seven environment variables and the engine does no proxy work at all (`SendOptions.Proxy` stays `null`). Through a loopback proxy, about 8 ms for `http://`.
- **Tests.** `Inu.Testing.LoopbackProxy` is a real forward proxy on loopback (records each head as it arrives, tunnels `CONNECT`, forwards absolute form, can demand credentials or refuse tunnels). `BuiltBinaryTests` now removes the proxy variables from the child's environment, so the machine's own proxy can't redirect its loopback requests.

### 57. The GUI's packages: CommunityToolkit.Mvvm and AvaloniaEdit, with AvaloniaEdit's own JSON highlighting instead of TextMate

*M4*, amending decision 13 and PLAN §4.1's editor row for now. The GUI adds **CommunityToolkit.Mvvm 8.4.2** (decision 12; source-generated properties and commands, partial-property form) and **Avalonia.AvaloniaEdit 12.0.0**. Both published with zero trim or AOT warnings. The body editors highlight JSON with AvaloniaEdit's built-in `Json` definition, not `AvaloniaEdit.TextMate`. Measured in a spike on linux-x64 (AOT, one window with a JSON editor, RSS after 2 s under Xvfb, three runs each): TextMate made the binary 32.7 MB against 25.6 MB, added the 0.6 MB native `libonigwrap`, and idled at 123 MB against 113 MB. `TextMateSharp.Grammars` alone is 6.7 MB of embedded grammars and themes, and JSON was the only one M4 needs, with idle memory already near its budget (decision 23). Both worked under AOT, so this is size, not correctness. M12 needs GraphQL highlighting, which AvaloniaEdit doesn't ship: that milestone chooses between TextMate (with these costs) and a small hand-written definition.

`MediaTypes` (the JSON media-type test and curl's NUL-byte binary test) moved from the CLI to `Inu.Core.Http`, so both front ends judge a body the same way. The CLI binary is unchanged at 8,738,200 bytes.

### 58. Settings live in `settings.json` beside the history database

*M4.* The GUI's settings are one JSON object in INU's data directory (PLAN §4.4's, the one history uses), read with `JsonDocument` and written with `Utf8JsonWriter` by `Inu.Core.Settings.SettingsStore`, through `IFileSystem` (decision 50). The first setting is decision 55's: `keepFullHistoryBodies`, off by default, applied to the next send. Saving keeps every property the running version doesn't know, so an older INU never drops a newer one's settings, and writes a temporary file that replaces the old one in one step (`IFileSystem.Replace`, added for this). A missing file is the defaults; a damaged one is the defaults plus a message naming the file, and is replaced only when the user changes a setting. The CLI reads it too (decision 64, task M17); until that lands, only `INU_HISTORY_FULL_BODIES` affects the CLI.

### 59. Every header is a row; Host and Content-Length follow the request until typed over

*M4*, filling in what PLAN §4.2 ("any default header is visible and can be removed") leaves to the GUI.

- **A new tab** starts with curl's visible defaults as rows, in the CLI's order and with the CLI's values (`RequestDefaults`): `Host`, `User-Agent: inu/<version>`, `Accept: */*`, and `Content-Length`. So a new tab sends a GET exactly as `inu send <url>` does. Nothing is added at send time that isn't a row.
- **Auto rows.** `Host` follows the URL's authority and `Content-Length` the body's size, so neither goes stale as the URL or body is edited. Typing a value turns the row into an ordinary one, sent as typed (a wrong `Content-Length` is then refused by the engine with its reason). An auto `Content-Length` isn't sent without a body, as curl sends none. Auto rows are what the GUI reports as its default headers (`SendOptions.DefaultHeaderNames`, decision 46).
- **Opening a history entry** gives back the request exactly as specified, before any redirect: every header in order, with its case, duplicates, and separator (decision 38's `X:1`), the method and URL as typed, the body, and the options (`-L`, `-X`'s redirect rule, timeout, `-k`, decoding, the redirect cap, default header names). The first `Host` matching the URL and the first `Content-Length` matching the body become auto rows; unchanged, they send the same value. Sent again unchanged, the echo fixture receives the same bytes as the original.
- **Bodies the editor can't hold unchanged** are kept as bytes and sent exactly: anything not valid UTF-8 or containing a NUL byte, and anything over 2 MB. One that history cut at 8 MB, or whose file is gone, can't be sent until it is replaced; INU says why instead of sending something different (decision 49's rule for `ToRequestSpec`).
- **The GUI sends directly**, with no proxy, until M18 builds decision 63; an entry sent through a proxy from the CLI goes direct when re-sent from the GUI. New tabs use decision 29's redirect rewrites (curl's `-L` without `-X`).

### 60. The history sidebar: one held connection, `data_version` once a second, the latest 1,000 entries

*M4*, building decision 11. `HistoryWatcher` (Core) keeps one read connection open and compares `PRAGMA data_version`, which changes on that connection when any other connection commits, in any process. The sidebar asks it once a second while the window isn't minimised, and at once after INU's own send, and reloads only when it changed; every query runs on the thread pool, and the UI thread swaps in the finished list in one change notification. It lists the most recent 1,000 entries, newest first, in a virtualising list (search and filters are later work). A click or Enter opens an entry in a tab, replacing an untouched empty tab and selecting a tab that already holds the entry unchanged. An unreadable store, or no data directory at all, is a message in the sidebar; requests still send.

### 61. What the response pane shows

*M4*, the first part of PLAN §4.5 (M5 does the rest: spilling to disk, pretty-printing, "load full", hex, charsets). The pane shows status, headers as received, a timing table (every phase the engine measured, per hop when redirects were followed), sizes (decoded, and on the wire when they differ), and the body, decoded off the UI thread into a read-only editor. A body with a NUL byte (curl's test, as the CLI uses it) isn't decoded as text. Above 2 MB the editor shows the first 2 MB, cut on a character boundary, and says so. **Lines over 4,000 characters are cut in the view with a marker** saying how many characters follow, and the body is then not highlighted. AvaloniaEdit lays out and draws a whole line at once: one 300 KB line of minified JSON held the UI thread for 80 to 250 ms, and even a 10,000 character line, PLAN's highlighting limit, pushed opening an entry past 50 ms. This is a display rule only; history and the request keep every byte. Link detection is off in both editors (it scanned every line with a regular expression, and a click would open a browser). Text is decoded as UTF-8 until M5's charset handling.

### 62. Keeping the GUI under the 50 ms bar, and how the tests check it

*M4.* `DispatcherStallProbe` (in `Inu.App.Tests`) posts a timestamped job to the UI thread every 2 ms at the highest priority and records how late each runs; the worst is the longest the UI thread was busy. Its self-tests show it reports a deliberate 120 ms block and stays under 50 ms when idle. The stall tests run JIT-compiled, so each first runs every path once to compile it (the shipped app is AOT-compiled and never pays that), and they run in their own non-parallel collection, because every headless test shares one UI thread and another test's work would count as a stall.

What it found, and what was changed (Debug build, JIT, on the nightly container):

- **Switching tabs** rebuilt the whole tab view (about 45 ms each time). Each tab now keeps its view while open and only the selected one is visible: 0 to 3 ms.
- **Header rows** used Fluent's `TextBox`, about 2 ms each to lay out, two per row. The headers grid uses a lighter text box and button (`CellTextBox`, `CellButton` in `App.axaml`), about 5 times cheaper, and is virtualised. Its rows are handed over after the tab's first layout, because on that first pass the list doesn't know its viewport and builds every row: about 100 ms for 20 headers before, under 40 after.
- **Opening an entry** built the tab's editor and its response pane in one pass (60 to 80 ms). The response now follows a frame later.
- **Long lines** in the response: decision 61.

### 63. The GUI chooses its proxy as the CLI does, with a settings field that overrides the environment

*Decided by the maintainer* (open question Q1, option A), after M4. The GUI reads the proxy variables `inu send` reads (`http_proxy`, `https_proxy` and `HTTPS_PROXY`, `all_proxy` and `ALL_PROXY`, `no_proxy` and `NO_PROXY`) with the same precedence and matching (decision 56), so the same request goes the same way from either front end. A proxy field in `settings.json` (decision 58) overrides them, as `-x` overrides them for the CLI; it exists because a GUI started from the Dock or Start menu never sees shell variables. Following the operating system's proxy settings and PAC files (option B) is not planned; it is in Ideas, for when someone asks. Task M18 builds this, moving the CLI's proxy resolution into Core so both front ends share it.

### 64. The CLI reads the GUI's keep-full-bodies setting; the environment variable overrides it

*Decided by the maintainer* (open question Q2, option A), confirming decision 55's proposal. `inu send` reads `keepFullHistoryBodies` from `settings.json` (decision 58). `INU_HISTORY_FULL_BODIES`, when set and not empty, overrides it for that run in both directions: `0` keeps the 8 MB cut even with the setting on, and any other value keeps bodies whole even with it off. The GUI doesn't read the variable. Task M17 builds this and measures the cost of reading the file against PLAN §4.9.

### 65. The mascot artwork lives in `assets/mascot/`, outside every build

*Added at the maintainer's request.* The maintainer supplied the shiba mascot and a sheet of eight expressions. The originals are kept unchanged in `assets/mascot/source/`; `assets/mascot/build.py` derives the committed PNGs from them (the mascot at 1024 down to 64 px, each expression on its own 512 px transparent square) and needs only Pillow, so regenerating them is one command and the derivation can be reviewed. No project references the folder, so neither binary grows and nothing changes against PLAN §4.9. Embedding any of it later (a window or app icon with M6, the mascot states in Ideas) is a footprint cost to measure and record then, and an app icon at 32 and 16 px probably wants a simpler head-only drawing; that is a design decision for the maintainer, not something to derive from this artwork.

### 66. How the response pane shows a body

*M5*, building PLAN §4.5 on decision 61. `Inu.Core.Bodies.BodyPresenter` turns a body into what the pane shows; it is pure, so the GUI runs it off the UI thread and the benchmarks call it directly.

- **Pretty by default, Raw one click away.** A JSON body (by `Content-Type`, as the CLI judges it) is pretty-printed, as `inu send` does on a terminal; "Raw" shows the text exactly as received, and a tab keeps the choice for its next response. The CLI's formatter moved to Core as `JsonFormatter`, so both front ends indent identically (only whitespace changes; every token's bytes are copied); the CLI's ANSI colours are passed in. A body that doesn't parse, or that history cut short, is shown as received with a note saying why.
- **The preview** is the first 2 MB of what is shown (the pretty-printed form when there is one), cut on a character boundary in any charset. "Load full" shows the rest, up to the line cap.
- **Lines over 1,000 characters are cut in the view** with a marker, replacing decision 61's 4,000 (decision 68 says why). A body with a cut line isn't highlighted; neither is one over 5 MB (PLAN §4.5).
- **At most 200,000 lines go into an editor**, preview or full; beyond that the note says how many lines there are and to save the body to a file. So "Load full" on a 20 MB minified JSON body (2.9 million lines pretty-printed) shows its first 200,000 lines (decision 68). This departs from PLAN §4.5's "load full" for bodies that large.
- **Binary bodies** (curl's NUL-byte test over the first 2 MB, as before, except for text declared as UTF-16 or UTF-32) show the first 64 KB as a `hexdump -C` view. "Save to file…" is offered for every body and writes the bytes exactly as received after content decoding; for an entry history cut, the bytes history kept, and the message says so. The dialog suggests the `Content-Disposition` file name, else the URL's last segment, else `response`, with an extension from the media type, stripped of anything a Windows or macOS file name can't hold.
- **History entries** go through the same pipeline, whether their bodies were stored inline or as files.
- **Not built: spilling response bodies to a temporary file above 8 MB** (PLAN §4.5's buffering). It changes the engine's response reading, the CLI's output path, and the history save, none of which M5 otherwise touches, and the measured footprint doesn't need it yet: 227 MB after opening a 21 MB response, 275 MB after "Load full", against 400 MB. It is task M19.

### 67. Charsets: a byte order mark, then the label, then UTF-8

*M5.* A text body is decoded the way browsers choose (WHATWG Encoding): a byte order mark (UTF-8, UTF-16 LE or BE) wins and isn't shown; otherwise the `charset` in `Content-Type`; otherwise UTF-8. The labels `iso-8859-1`, `latin1`, `us-ascii`, and `ascii` are read as windows-1252, as browsers do: the two differ only in 0x80 to 0x9F, which are control characters in Latin-1 that no server means and `€ “ ” —` in windows-1252, which servers send under a Latin-1 label all the time. Code pages .NET doesn't build in (Shift_JIS, EUC-KR, GB18030, windows-125x, KOI8-R) come from `CodePagesEncodingProvider.Instance`, asked directly, so nothing is registered process-wide and Core keeps no static state. An unknown label is named in a note and the body is shown as UTF-8; text with no label that isn't valid UTF-8 gets a note explaining the `�`. JSON outside UTF-8 is shown decoded but never pretty-printed, as in the CLI. Cost: the GUI binary grew from 28,671,656 to 29,973,928 bytes on linux-x64 (+1.3 MB, mostly the code-page tables) and idles about 1 MB higher; the CLI never calls it and grew 8,224 bytes (the formatter's output limits).

### 68. Keeping large bodies under the 50 ms bar

*M5.* What the stall probe (decision 62) found on the way to a 20 MB body with no stall over 50 ms, and what changed. Times are Debug builds on the nightly container.

- **JSON colouring is per line.** AvaloniaEdit's JSON definition tracks object and array nesting across lines, so showing the end of a highlighted 2 MB body made it read every line before: a 2.2 s stall. `JsonColorizer` (App) colours property names, strings, numbers, booleans, and null one line at a time, which JSON allows (a string can't hold a raw newline), so it costs the same for any size of body. Both editors use it; the request editor's 256 KB highlighting limit is gone.
- **Layout costs about half a microsecond a character on screen.** A screen of 60 lines cut at 4,000 characters took over 100 ms, at 1,000 about 40 ms; pretty-printed JSON with long strings puts a long line on every row. So the response pane cuts at 1,000 (decision 66). The request editor keeps 4,000, because one edited line is a fraction of a screen and JSON bodies often carry a token of a thousand characters or more.
- **Documents go in a part at a time.** Taking in a document costs AvaloniaEdit about 0.2 µs a line, and appending about 3 µs: a million lines at once held the UI thread for over 400 ms. The pane builds a document of up to 100,000 lines off the UI thread (about 17 ms to take in, so a 2 MB preview arrives in one step; decision 87 lowers this to 10,000) and appends the rest in slices of about 8 ms and at most 32,000 characters, yielding to input and rendering between them with a 1 ms timer (a background-priority job can be put off indefinitely by a busy dispatcher; it stretched one "Load full" to 503 s). A newer choice cancels the slices. Response documents keep no undo history.
- **AvaloniaEdit's watermark copied the whole document on every change.** Its text area template binds the watermark's visibility to `Document.Text`, so every change turned the entire document into a new string on the UI thread: 300 appends to a growing document allocated 2.8 GB and forced 39 full collections, which held the UI thread for 60 to 150 ms at a time, and every keystroke in the request editor copied the whole body. `App.axaml` gives `TextArea` AvaloniaEdit's own template without the watermark (INU sets none): 109 MB and no full collection for the same appends. `EditorThemeTests` fails at 407 MB without it.
- **Baselines.** `bench/baselines/BodyPresenterBenchmarks.md` holds M5's BenchmarkDotNet run: Core's share of the 20 MB preview is 77 ms (PLAN §4.9 allows 1.5 s from last byte to preview; the GUI's whole path measured 346 to 495 ms in the stall test, and the AOT app opened a 21 MB history entry at 227 MB RSS).
- **The formatter writes only what is shown.** `JsonFormatter.Format` reads and validates the whole body and counts its size and lines, but stops writing at the preview's 2 MB or the line cap; raw text is cut at the line cap before it is decoded, and decoding goes straight into the string. Formatting all of a 20 MB body into a 40 MB buffer for a 2 MB preview, and decoding all of it for "Load full", were large-object allocations that brought on full collections.
- **The line cap is 200,000.** At 500,000 lines "Load full" passed the bar only now and then: the collections that promote AvaloniaEdit's two tree nodes per line held the UI thread for 60 to 130 ms. At 200,000 the two 20 MB stall tests passed in each of the seven runs of the full suite since.
- **Pasting and dropping.** AvaloniaEdit's paste moves the caret to the end of the pasted text before any change handler runs, which lays out the whole pasted line: 238 ms for a 5 MB line. The request editor takes Ctrl+V and Shift+Insert (Cmd+V on macOS) itself, before AvaloniaEdit, and takes dropped text on the text view, which a drop passes before AvaloniaEdit's handler on the text area. A paste or drop that would leave a body over 2 MB or a line over 4,000 characters becomes a kept body (decision 59), sent exactly as pasted, with "Pretty-print it to edit" for JSON; it never reaches the editor. Text that arrives any other way and is too large is moved out right after the change that brought it, before the next layout. A history entry whose body has such a line opens kept. Worst stall pasting 5 MB: 15 to 34 ms.
- **What remains.** Collections still pause every thread, and their length depends on what else is on the heap. On this container the sidebar stall test that M4 added fails now and then on `master` too (2 of 5 runs alone, at 56 and 67 ms); on this branch it failed in some runs alone and passed in the last seven runs of the full suite. A smaller gen0 budget (`DOTNET_GCgen0size`) halved the pauses during "Load full" at 500,000 lines but didn't remove them; it isn't set. M6's footprint harness on real Windows and macOS machines is the first measurement outside a test host.

### 69. Response bodies over 8 MB go to a temporary file

*M19*, building PLAN §4.5's buffering, which decision 66 split from M5.

- **`MessageBody`** (`Inu.Core.Http`) is a response body: bytes in memory, or an open file read at any offset, from any thread at once. `ReceivedResponse.Body` and `StoredBody.Content` are one. `SendResult` owns its hops' bodies, the proxies' answers included, and is disposable. Request bodies stay `ReadOnlyMemory<byte>`: the user gave them, and they are in memory to be sent.
- **The engine** takes a `SpillSettings` and reads each body into a `BodyBuffer`: in memory up to 8 MB, then those 8 MB move to a temporary file and the rest is appended, so no more than 8 MB of a body is ever held. A `Content-Length` over 8 MB goes straight to the file; a smaller one gets an array of its size, as before. Decoding (gzip, deflate, br) reads the encoded body a part at a time into a buffer of its own, and closes the encoded one once it has decoded it. Cancelling, a lost connection, or a failed decode closes whatever was partly written. Without `SpillSettings` every body stays in memory, as before M19; both front ends pass one. Bodies keep the 2 GB ceiling they had in memory, in a file too: lifting it isn't part of M19, and it bounds a decompression bomb to 2 GB of disk.
- **The CLI** copies a body to stdout or `-o` 256 KB at a time, and the binary guard looks for a NUL the same way. JSON on a terminal is checked whole, then written (decision 71). The result is disposed last, after the history save.
- **History** hashes a body and copies the part it keeps (all of it, or its first 8 MB) a part at a time; what is stored, and the 8 MB and `KeepFullBodies` rules, are decision 49's, unchanged. Read back, a body file up to 8 MB is loaded as before, and a larger one (only `KeepFullBodies` keeps one) is opened and read as needed. `HistoryEntry` is disposable and closes those files. They are opened sharing delete, so pruning in another process isn't blocked, and an open entry stays readable after its file is pruned.
- **The GUI.** `ResponseViewModel` owns the result or history entry its body came from, and disposes it once the response is replaced or its tab closes and nothing still reads the body: presenting it, saving it to a file, or the history save of that send, which runs after the response is on screen. A test holds that save at a gate while a second send replaces the response, and checks the file outlives it.
- **Measured** on the nightly container, linux-x64, AOT, against a loopback server. `inu send` piping 200 MB, byte-identical to what was sent: peak RSS **21 MB** with `Content-Length` and **30 MB** chunked, against **225 MB** and **457 MB** on `master`; a 26-byte body peaks at 20 MB on both. A 20 MB JSON body pretty-printed to a terminal is byte-identical to `master`'s, at 21 MB instead of 232 MB, and takes 2.0 s instead of 1.75 s (it is read twice). Cold `inu send` of a small body: medians 9.8 to 11.3 ms on both, three rounds of 60. Binaries: `inu` 8,746,424 to 8,809,176 bytes (+61 KB), `INU` 29,978,024 to 30,028,104 (+49 KB); zero trim or AOT warnings. The GUI, receiving, showing, and saving a 200 MB JSON response: 61 MB allocated in all, worst UI-thread stall 29 to 34 ms over three runs, every one a full collection. The engine alone allocates 10 MB receiving 200 MB chunked and 1 MB with `Content-Length` (`SpillMemoryTests`).

### 70. Where temporary body files go, and how they never outlive INU

*M19.*

- **Where.** A folder named `inu` in the system's temporary directory (`Path.GetTempPath()`: `TMPDIR` on macOS and Linux, `TEMP` on Windows, both per user on Windows and macOS). On macOS and Linux the folder is created owner-only (0700) and each file 0600. Files are named `<16 hex digits>.inu-body`. They go through `IFileSystem.CreateTemporaryFile` (decision 50), whose files are read and appended by offset through their handle.
- **Gone when closed, crash included.** On macOS and Linux a file is unlinked the moment it is created: the open handle keeps its bytes, nothing else can open it by name, and no crash or kill can leave it behind. On Windows it is opened with delete-on-close and no sharing, so Windows deletes it when the handle closes, which a crash or kill also does.
- **Leftovers.** Only a power cut on Windows, or one in the microseconds between creating and unlinking, can leave a file. `SpillSettings.RemoveLeftovers` deletes `*.inu-body` files in the folder and nothing else; a file another running INU has open is refused by Windows, and isn't there by name elsewhere. The CLI runs it before each send (with no folder, that is one check that it is missing); the GUI runs it on the thread pool when its window opens.
- **When a file can't be written** (an unwritable directory, a full disk), the send ends with the new outcome `TempFileFailed` and a message naming the folder and saying to free space or set `TMPDIR` (`TEMP` on Windows). Nothing of the body is kept, and the partly written file is closed. The CLI exits 1, as it does when `-o` can't be written (decision 32); `--json-result` and history spell it `tempFileFailed`; the GUI shows it as it shows other failures.
- **Linux, not a target:** `/tmp` is shared, so a second user on one machine finds `/tmp/inu` owned by the first, and their sends of bodies over 8 MB fail with that message until they set `TMPDIR`.

### 71. Showing and formatting a body that is in a file

*M19.*

- **`BodyPresenter`** reads the first 2 MB of a body in a file (for the charset, the binary test, and the preview) and counts its lines a chunk at a time.
- **`JsonFormatter`** reads a body in a file 256 KB at a time, carrying `Utf8JsonReader`'s state across chunks and checking UTF-8 up to the last whole character of each. Its output is the in-memory form exactly: `SpilledBodyTests` compares both for every awkward case, with characters, numbers, and strings across chunk boundaries. A single token over 8 MB (a huge string) isn't formatted; the pane says "It has a single value over 8 MB, so it's shown as received", and the CLI prints the body as received. The CLI checks the whole body before writing a byte, then writes the formatted form in a second pass, so nothing half-formatted is ever printed.
- **"Load full" shows at most 8 MB** of the body, or of its pretty-printed form, as well as at most 200,000 lines (decision 66); past that, the note says to save it to a file. 8 MB is the spill threshold, so no body is ever read whole into memory to be shown, and bodies the engine keeps in memory (8 MB or less) look exactly as they did. This departs further from PLAN §4.5's "load full" than decision 66 did; a different cap is the maintainer's call.

### 72. Release builds: one CI job per platform, and the install layout

*M6.* NativeAOT can't build for another operating system, so CI has a `release` job per platform: `linux-x64` (ubuntu-latest), `win-x64` (windows-latest), `osx-arm64` (macos-latest), and `osx-x64` (macos-15-intel). Each publishes both binaries with `scripts/publish-aot.sh` (zero trim or AOT warnings, decision 5), lays them out with `scripts/package.sh`, measures them (decision 73), and attaches the archive to the run as `inu-<rid>` with its footprint report. The jobs on Windows and macOS run the whole test suite first (decision 75); `make check` stays the Linux job. The scripts are bash that Git Bash on Windows and the BSD tools on macOS also run, and the Makefile's `publish-aot`, `package`, and `footprint` call them, so CI and a laptop build the same way.

- **Windows:** `INU\INU.exe` with its DLLs (Skia, HarfBuzz, ANGLE, `e_sqlite3`), and `INU\bin\inu.exe` with its own `e_sqlite3.dll` (decision 48), zipped as `inu-<version>-win-x64.zip`.
- **macOS:** `INU.app`, with `inu` and its `libe_sqlite3.dylib` in `Contents/MacOS/bin` (decision 26 left where to M6). Inside the bundle, so one drag installs both and they can't drift apart; under `Contents/MacOS`, where Apple expects executables, so a Developer ID signature later (decision 44) covers `inu` without moving it; in `bin/` because the default file system ignores case and `INU` and `inu` can't share a folder. `inu` reaches the `PATH` through a symlink, and `package.sh` checks that `inu` run through one still finds SQLite and saves history. `Info.plist` (`packaging/macos/`) takes the version from `Directory.Build.props` and `LSMinimumSystemVersion` from the binary's own `minos`, so Finder refuses an older macOS with a message instead of a crash. The bundle identifier is `io.github.nmcginn.inu`, after the repository's home; macOS keys preferences and permissions on it, so changing it after people install is costly. There is no app icon yet.
- **Signing:** none with an identity (decision 44). The macOS bundle gets an ad-hoc signature (`codesign --sign -`), which needs no certificate: Apple silicon runs no unsigned code, and sealing the bundle keeps `Info.plist` and the binaries consistent. Gatekeeper still treats it as unsigned, so the README gives the `xattr -dr com.apple.quarantine` step, and SmartScreen's "Run anyway" for Windows.
- **Linux** gets a `.tar.gz` of the Windows layout, for the footprint harness; it isn't a target.
- Debug symbols (`.pdb`, `.dbg`, `.dSYM`) stay out of every archive. `package.sh` ends by running the packaged `inu --version` and a send that history must record.

### 73. The footprint harness, and the first measured baselines

*M6*, answering decision 16. `bench/Inu.Footprint` (its own project: `Inu.Bench` is BenchmarkDotNet's) measures the packaged binaries from outside, against `Inu.Testing`'s loopback server, with history and temporary files in a scratch folder. `make footprint` runs it; every CI `release` job runs it and attaches `footprint.json` and `footprint.md`, and the table goes on the run's summary page.

- **CLI:** the size of `inu` and of `bin/`; the wall time of a whole `inu send` (process start to exit, history write included) to a 35-byte JSON body, median of 21 after 4 warm-ups, alternating with `--no-save`. The very first run is reported apart.
- **GUI:** `INU --footprint` (`FootprintProbe`) prints `ready` once the window has drawn a frame and the UI thread is idle, sends when told on stdin through the Send button's command, prints `shown` once the response's frame is drawn, and quits when told. Nothing else changes, and without the switch none of it runs. The harness times launch to `ready` (median of 5, the first launch reported apart), reads the working set 10 times over 2 seconds after 5 seconds idle, times a 20 MB minified JSON response from `send` to `shown`, and reads the working set again 3 seconds later. Loopback transfer is included, so "send to shown" is an upper bound on PLAN's "last byte to preview".
- **The gate.** `bench/footprint/<rid>.json` is the baseline. A metric regresses when it is more than 15% over its baseline **and** more than its noise floor: 5 ms for a CLI send, 100 ms for a launch, 150 ms for the 20 MB response, 5 MB idle and 10 MB loaded, none for sizes. The floors exist because 15% of a 20 ms send is 3 ms, which one runner's runs differ by. A regression fails the job; a budget miss is reported in the table, never fails it, because a runner isn't PLAN's mid-range laptop. Timings are not gated on macOS (`--gate-times false`): across three runs, GUI launch on the Apple silicon runner measured 326 ms and then 932 ms, and its CLI send 30 ms and then 50 ms, while Linux and Windows stayed within a few per cent. On Windows the send that saves isn't gated either (decision 79). Sizes and working sets are gated everywhere. `--record <file>` writes a run as a new baseline; changing one is a reviewed change like any other.
- **Baselines** (committed from the third CI run of the M6 PR; GitHub's hosted runners, 3 or 4 vCPUs, not a laptop):

| | linux-x64 (Xvfb) | win-x64 | osx-arm64 | osx-x64 | Budget |
|---|---:|---:|---:|---:|---:|
| `inu` | 8.4 MB | 6.0 MB | 6.2 MB | 6.6 MB | 25 MB |
| `inu send`, saving (no save) | 23.9 (13.2) ms | 61.1 (20.6) ms | 50.4 (38.7) ms | 33.4 (22.5) ms | 75 ms |
| `INU` / whole install | 28.6 / 53.2 MB | 26.4 / 54.1 MB | 23.0 / 51.7 MB | 24.2 / 53.4 MB | |
| GUI launch to interactive | 150 ms | 244 ms | 932 ms | 589 ms | 1.0 s |
| GUI idle working set | 149.4 MB | 79.5 MB | 126.2 MB | 69.8 MB | 120 MB |
| 20 MB JSON, send to shown | 259 ms | 314 ms | 712 ms | 637 ms | 1.5 s |
| Working set after it | 202.4 MB | 137.9 MB | 178.4 MB | 119.8 MB | 400 MB |

  Over budget: the idle GUI on Apple silicon (122.8 and 126.2 MB in two runs; Intel macOS is 70 MB, Windows 80 MB) and on Linux under Xvfb (140 to 150 MB, mostly Mesa's software OpenGL, decision 23). On Windows, saving to history costs about 41 ms of the 61 ms send against 8 to 11 ms on Linux: the checkpoint's fsyncs, which decision 54 expected to cost more on real disks. The first GUI launch after unpacking took 0.3 to 0.5 s on Windows and 0.8 to 5.6 s on macOS; a cold disk cache explains part of that, and macOS's first-run checks of a new binary probably the rest, though the harness can't tell them apart.

### 74. The Windows console, as built and as tested

*M6*, building decision 42 and checking what M2 couldn't on Linux.

- **Code page.** While `inu` runs with stdout or stderr on a Windows console, the console's output code page is UTF-8 (65001); the original goes back when `inu` exits, on a second Ctrl+C before the default handler ends the process, and on Ctrl+Break. Stderr counts too because the console has one code page for both, and an error message can carry a non-ASCII URL or path. A console already on UTF-8, or one whose code page can't be read, is left alone. A killed `inu` can't put it back; nothing can. `Utf8ConsoleOutput` holds the bookkeeping and is tested with a fake on every platform.
- **How Windows is tested.** `WindowsConsoleTests` run the built `inu` on a real console: a pseudoconsole (ConPTY, as Windows Terminal uses) that the test reads the screen of and presses Ctrl+C on, through `WindowsPseudoConsole` in `Inu.Cli.Tests`. `Inu.ConsoleProbe` plays the user's shell: it sets code page 437 or 1252, runs `inu`, survives the Ctrl+C meant for `inu`, and reports the exit code and the code page afterwards. They check that non-ASCII JSON shows as written on 437 and 1252 and the code page comes back; that JSON is coloured with VT sequences and no escape code shows as text; that Ctrl+C mid-request exits 130 within 2 seconds with the code page restored; and that Ctrl+C during a body over 8 MB leaves no file in `%TEMP%\inu`. They skip elsewhere and run on CI's Windows job.
- **M19's files on Windows** (decision 70): besides Ctrl+C, `A_killed_inu_leaves_no_temporary_body_file_behind` kills `inu` mid-download on every platform (on Windows the file is seen by name first, on Linux through `/proc`), and `Pruning_in_another_process_deletes_a_body_file_this_one_holds_open_and_the_open_entry_still_reads` prunes from `Inu.HistoryProbe` in a second process while this one holds the entry open.

### 75. The test suite on Windows and macOS

*M6.* CI's `release` jobs run the whole suite on Windows, on macOS on Apple silicon, and on macOS on Intel, before building. The first runs found these, each fixed:

- **Line endings.** On Windows, `actions/checkout` follows git's `core.autocrlf`, so source files arrived with CRLF and C# raw string literals took them: the Windows `inu --help` printed carriage returns (`Output_has_no_byte_order_mark_and_no_carriage_returns`). `.gitattributes` checks every text file out with LF on every platform.
- **`HistoryLocation`** joined paths with the running platform's separator, so the Linux directory asked for on Windows came out `/data\inu`. It uses the target platform's separator; the tests compare whole strings.
- **One folder on Windows.** The built-binary tests pointed history (`LOCALAPPDATA\INU`) and temporary files (`TEMP\inu`) at the same folder, which on a case-blind file system made them one folder; temporary files now get their own.
- **Timing.** On 3- and 4-core runners, timeout and cancellation tests failed when the rest of the suite ran beside them (a 300 ms timeout firing at 1,620 ms, a Ctrl+C taking 464 ms), and UI-stall tests saw collections over 50 ms on a heap holding earlier tests' garbage. Off Linux, CI runs one project at a time with its collections in turn, and the stall tests in a process of their own; `make check` now runs the stall tests in their own process too. No assertion and no bar changed. `ExitCodeTests`' Ctrl+C test also runs its cancelled send once untimed before the timed one, as the stall tests do (decision 62): run first in a process, it failed on Linux and Windows alike (284 and 192 ms), the first history save paying to JIT-compile SQLite's path, which the AOT `inu` never does.
- **What remained**, each answered by the maintainer. On macOS runners the stall tests, alone in their process, still saw single stalls of 50 to 95 ms: one to three of the six missed the bar in four of the five macOS jobs measured. On Windows, M4's sidebar test passed in the first two gated runs, then missed twice on one commit (53 and 72 ms) and passed on the next, as it does now and then on Linux. Decision 76 is the answer. On Windows, Ctrl+C in `inu send` waits for the cancelled send's history save (decision 52), which took 51 to 54 ms on the runner after warm-up, 199 ms the first time in a test host, against 0 ms with `--no-save`. Decision 77 is the answer.

### 76. The UI-stall tests fail CI on every platform, and the probe no longer times its own start

*Decided by the maintainer* (Q2, in review of M6): the stall tests fail CI on all platforms, and either the performance is fixed or the tests allow a little more time. Measured first:

- **Part of every miss was the probe itself.** `DispatcherStallProbe` counted its first samples, which time its own thread starting and, in a JIT-compiled test host, compiling its callback: M19's 200 MB test failed on stalls of 36 to 53 ms before it had sent anything. The first five samples (`WarmUpSamples`) no longer count, and every stall test waits for them before acting, as most already meant to ("the probe to start"). `A_block_before_the_probe_has_warmed_up_is_not_counted` and `The_probe_counts_each_separate_stall` cover the probe.
- **The rest were single, isolated stalls.** Every miss seen on CI with the stall tests in their own process (macOS, Windows, and Linux) was one stall of 50 to 95 ms in a test, never two. The timeline now says how much of each stall the garbage collector spent with every thread paused (`paused N ms`); on the nightly container the stalls over 40 ms included some with no collection at all, so not every miss is the heap's.
- **The bar in the tests**, `AssertNoStall`, first allowed one isolated stall under 100 ms and failed on a second over 50 ms (6 of 6 local runs passed under it, against 1 of 3 under the bare 50 ms). The Intel macOS runner then had two stalls of 70 ms in one test, only 25 and 11 ms of them garbage collection, and the maintainer chose to give the tests more room on these slow runners: decision 79 sets the bar on CI. CLAUDE.md's target stays 50 ms for INU itself.
- CI's macOS jobs now fail on the stall tests as Windows and Linux do. The same tests check PLAN §4.9's last-byte-to-preview time, with decision 79's allowance.

### 77. Ctrl+C may take a little over 100 ms when it lands mid-save

*Decided by the maintainer* (Q1, in review of M6): decision 52 stands. A cancelled `inu send` is recorded in history before `inu` exits, and the 100 ms Ctrl+C target may grow a little by however long that save takes: about 52 ms on CI's Windows runner, 6 to 11 ms on Linux. `ExitCodeTests` keeps its 100 ms bar, timing a warm save (decision 75).

### 78. The maintainer's answers to M6's and M19's other review flags

*Decided by the maintainer*, in review of M6 and M19:

- The macOS bundle identifier `io.github.nmcginn.inu` stands (decision 72).
- Footprint timings are not gated on CI's macOS runners; sizes and memory are (decision 73).
- The macOS bundle's ad-hoc signature is not code signing in decision 44's sense, and stays.
- For now (M19, decisions 69 to 71): "Load full" stays capped at 8 MB as well as 200,000 lines; a single JSON value over 8 MB in a body that is in a file is shown as received with a note, not pretty-printed; and request bodies (`--data-binary @file`) stay read into memory, with no task for them yet.
- The 2 GB ceiling on a response body, in memory or in a file, stays (decision 69); it also bounds a decompression bomb to 2 GB of disk.

### 79. What CI doesn't gate on Windows, and twice PLAN's time budgets in the GUI tests

*Decided by the maintainer*, in review of M6.

- **Windows footprint.** On CI's Windows runner the footprint harness gates the `--no-save` send (`cli.coldSendNoSaveMs`) and reports the send that saves (`cli.coldSendMs`) without failing on it: `--report-only cli.coldSendMs`, set per platform in the workflow's matrix. With no product change, the saving send's median went from 58.7 and 64.0 ms to 91.2 and 270 ms; inside the 270 ms run single saves took 57 to 1,556 ms, slow while the runner's disk was still busy from the build and settling to about 60 ms, while the same sends without saving held at 16 to 20 ms. The harness refuses a metric name it doesn't know, so a misspelt one can't quietly stay gated. Everything else stays gated on Windows; macOS still gates sizes and memory only (decision 73).
- **PLAN §4.9's time budgets in the GUI tests.** CI's runners are slow, and the tests run a JIT-compiled Debug build, so the GUI tests allow twice PLAN's times (`CiBudgets`): 3 s for last byte to preview (`UiStallTests`) and for a CLI request to appear in the GUI (`HistorySidebarTests`), and 100 ms for a UI-thread stall (every stall test), which replaces decision 76's one-isolated-stall rule. Each stall test's message and report still count the stalls over 50 ms, so a path creeping towards the bar shows before it fails. The worst measured was 2,084 ms for the preview on the Intel macOS runner, where the AOT app took 637 ms. PLAN's figures stay what INU itself is held to, and the footprint harness reports the AOT app against them.


### 80. Five times the time budgets in every test, from one place

*Decided by the maintainer*, after a day of red CI with no product change behind it. Supersedes decision 79's factor of two, and decision 77's 100 ms bar in `ExitCodeTests`.

- **What kept failing.** Every failure on `master` and the release branch in the 24 hours after decision 79 was a timing assertion on a shared runner: a GUI cancel that took 275 ms against 100 ms (macOS arm64); UI-thread stalls of 61 to 72 ms against 50 ms, including one on an idle UI thread in the probe's own self-test. The cancel tests and the probe's self-tests still held PLAN's bare figures, outside `CiBudgets`.
- **The rule.** The timing tests exist to catch major regressions (work moved onto the UI thread, a cancel that waits for the server), not to measure INU against PLAN; that is the footprint harness's job, on the AOT app (decision 73). So every time limit in a test comes from `CiBudgets`, now in `Inu.Testing` and shared by the Core, CLI, and GUI tests, and allows five times PLAN's figure: 500 ms to cancel, 250 ms for a UI-thread stall, 7.5 s for last byte to preview and for a CLI request to appear in the GUI. A real regression of either kind misses those by seconds.
- **The probe's self-tests** block the UI thread for longer than the bar (350 ms), so they still show the probe catching a stall the stall tests would fail on, and check that an idle thread stays under the bar rather than under 50 ms.
- **Waits that were budgets in disguise** (`WaitUntilAsync` with a 1 or 2 s timeout in `HistorySidebarTests`) use the default 10 s.
- The stall tests' messages and reports still count stalls over 50 ms, so a path creeping towards CLAUDE.md's bar shows before it fails. PLAN §4.9 and CLAUDE.md's figures are unchanged: they are what INU itself is held to.

### 81. `inu open`: the handoff as built

*M7*, building PLAN's "`inu open` handoff" and decision 26.

- **The message.** `open <id>\n` in ASCII, answered `ok\n` once the GUI has taken the id. An id is 1 to 32 characters of `0-9a-f` (`HistoryIds`; the store draws 8). Anything else is dropped unanswered: another verb, a capital letter, a carriage return, a second line, bytes after the newline, more than 39 bytes (nothing past the 40th is read), or nothing within 2 seconds. The listener takes one connection at a time and goes back to listening after each, so a bad client costs at most 2 seconds.
- **Where.** On Windows the named pipe `inu-<user>`, as PLAN says. On macOS and Linux .NET's named pipe is a Unix socket file, put by default in `TMPDIR`; a shell with its own `TMPDIR` (nix, some SSH sessions) would then never find the GUI, and `open -a INU` would only bring the running app forward without the id. So there it is `inu.sock` in the history directory both front ends already agree on, falling back to `inu-<user>` when there is no data directory or the path is over 100 bytes (macOS allows 104). The user name is escaped (`_` and two hex digits for anything but letters, digits, `.` and `-`), so no two users share a name. Both ends use `CurrentUserOnly`: an ACL on Windows, the peer's user id checked on macOS and Linux.
- **One listener per user, the first.** On Windows the pipe has one instance, so a second INU can't create it. On macOS and Linux a new listener would take the socket path over, and the older one would delete it when it closed, leaving neither reachable; so the GUI connects first and listens only if nothing answers. A Unix socket refuses at once when nothing listens, so that check costs nothing. Two INUs starting in the same instant can both find nobody; the later one then holds the path. A second INU checks again every 5 seconds and takes over once the first closes, so the one still open keeps answering. A socket file left by a killed INU refuses connections, and the next INU replaces it.
- **The CLI.** `inu open [id]` checks the entry exists (a summary query by id, never its bodies), takes the id in either case, and without one opens the latest entry. Delivered: exit 0 and nothing printed, like the rest of inu; the window is the answer. Nothing listening: it starts INU with `--open <id>`. A GUI that is listening but doesn't answer within 2 seconds, or answers anything but `ok`, is an error, and INU isn't started a second time. Unknown and malformed ids, empty history, a missing history directory, unknown options, and two ids are errors with exit code 1; Ctrl+C is 130. When nothing listens, connecting costs one attempt on macOS and Linux and 200 ms on Windows, where .NET waits out its timeout before saying a pipe doesn't exist.
- **Starting INU.** Windows: `INU.exe` in the parent of `inu`'s folder, through `ShellExecute`, so it inherits none of inu's handles (a GUI holding a piped stdout would keep `inu open | more` waiting until the window closed). macOS: `open -a INU --args --open <id>`, waited for, because its exit code is the only way to hear that LaunchServices couldn't find the app. Linux, for development: `INU` beside `bin/`, with its standard streams cut off. A missing `INU` is reported with the path looked in.
- **Coming to the front.** The window un-minimises and calls `Activate()`. Windows lets a process bring its window forward only when the foreground process allows it, so `inu` calls `AllowSetForegroundWindow(ASFW_ANY)` first. That hasn't been tried on a real Windows desktop yet; if Windows refuses, the taskbar button flashes and the entry still opens.
- **Known gap, macOS.** If INU is running but not yet listening (in the moment between its window appearing and its listener starting, or for up to 5 seconds after another INU closed), `open -a INU` brings it forward and LaunchServices drops the arguments, so `inu open` exits 0 and opens nothing.
- **Architecture.** The pipe lives in Core (`Inu.Core.Handoff`); `Inu.Architecture.Tests` checks that nothing else in Core, and nothing in either front end, uses `System.IO.Pipes`. The listener makes the data directory through `IFileSystem`; .NET creates and deletes the socket file itself.

### 82. Reading OpenCollection YAML: a hand-written reader, and Bruno's own reading rules

*M8*, building decision 43.

- **The YAML reader** (`Inu.Core.Collections.Yaml`) is hand-written, with no package: block and flow mappings and sequences, plain, single- and double-quoted scalars with YAML's escapes and line folding, `|` and `>` blocks with chomping and indentation indicators, comments, `---` and `...`, a byte order mark, and CRLF. Every node keeps its offset, line, and column, and the document keeps its source text exactly, so M9 can write from it. Anchors, aliases, tags, `?` keys, `%` directives, a second document, duplicate keys, tab indentation, and nesting deeper than 256 are located errors, never exceptions; Bruno's writer produces none of them. An unquoted `*/*` is an alias to YAML, and the error says to quote it.
- **Plain values become text as Bruno makes them.** Bruno reads with the `yaml` library's YAML 1.2 core schema and then calls `String()` on what it needs as text, so INU does the same: `value: 1.0` is `1`, `0x1F` is `31`, `TRUE` is `true`, `~` is empty, and quoted values stay exactly as written. Numbers are laid out as JavaScript's Number::toString lays them out.
- **The walk is `@usebruno/cli` 4.4.0's:** `opencollection.yml` at the root, `folder.yml` in a folder, every other `.yml` a request (`.yaml` isn't). Left out: the root's `environments/` (M10), `.git`, `node_modules`, entries of `extensions.bruno.ignore` (matched by directory name or path from the root), and symbolic links and junctions, so a walk can't loop (other reparse points, such as OneDrive's online-only folders, are walked like any folder). Folders are ordered as `sortByNameThenSequence` orders them (by directory name, then moved to their `seq`), requests by `seq` (1 when absent) with ties in file-name order, and unreadable files after them. Files are read as UTF-8, invalid bytes as U+FFFD, as Node reads them.
- **Lenient where Bruno is, strict where Bruno would drop something silently.** Missing names, methods, and settings take Bruno's defaults. A file Bruno would mangle without a word (an unknown body type, which Bruno sends as no body; an unknown request type; headers that aren't a list) is a located error instead. A file that can't be read is a broken row in the tree with its file, line, and column, and the rest of the collection opens; a broken `folder.yml` leaves its folder open under its directory name without its defaults; only a broken `opencollection.yml` fails the open.
- **Unknown blocks.** Keys INU doesn't read are kept on their file, with their line and their exact source text (key to end of value), at the top level and inside `info`, `http`/`graphql`, `settings`, `runtime`, and a collection's or folder's `request` defaults. Keys Bruno writes but INU doesn't use yet (`examples`, `docs`, scripts) are known, not unknown; their text is in the kept source either way.
- **Size:** no dependency, so nothing for the CLI or the footprint; Core's allow-list is unchanged.

### 83. Sending a collection request: exactly what INU sends, and a note for what it doesn't do

*M8*. `CollectionRequestPreparer` in Core turns a request and the folders above it into a `PreparedRequest`, so the GUI now and `inu run` (M10) later send the same thing.

- **Headers are rows, in this order:** curl's visible defaults, as a new tab and `inu send` start with (`Host` following the URL, `User-Agent: inu/<version>`, `Accept: */*`); then the collection's headers, each folder's from the top down, and the request's own; then `Content-Length` following the body, and the `Content-Type` Bruno would add for the body type when no enabled row names one (`application/json` for non-empty JSON and for GraphQL, `text/plain`, `application/xml`, `application/sparql-query`, `application/x-www-form-urlencoded`, a file body's own type or `application/octet-stream`). A default whose name a row already has is left out. A header set lower down replaces an enabled header of the same name from above, in that header's place, as Bruno's merge does, but compared case-insensitively. The request's own rows are all kept, duplicates included, where Bruno would keep only the last. Disabled headers are unticked rows. INU doesn't imitate the headers axios adds for Bruno (`Accept: application/json, text/plain, */*`, its own `User-Agent`, `Accept-Encoding`); every visible default in INU is curl's.
- **Bodies are the bytes Bruno sends:** JSON, text, XML, and SPARQL as written; form fields as `URLSearchParams` encodes them, disabled ones left out; GraphQL as `JSON.stringify({query, variables})` with comments taken out of the variables; a file body read from its path, relative to the collection. A multipart form (INU has no multipart yet), a missing body file, or GraphQL variables that aren't JSON leave a body that can't be sent, saying why, until it is replaced. A JSON body with comments, which Bruno strips, is sent as shown, with a note.
- **Settings:** path parameters fill `:name` segments and OData keys as Bruno fills them; `followRedirects` (true unless the file says false), `maxRedirects` (5 by default), and `timeout` (0 for none) become the tab's options. The URL is otherwise left as written: INU's URL rules (decision 28) apply, not Bruno's `encodeUrl`.
- **Notes, never silence.** A tab says, above its rows, each thing Bruno would do that INU won't: `{{variables}}` sent as written (until M10), auth Bruno would add, with the folder or collection it's inherited from (until M11), and scripts, tests, and assertions, which don't run. A WebSocket or gRPC request doesn't open; it says INU sends HTTP and GraphQL only.

### 84. Open collections come back at the next start

*M8*. The folders of the collections open in the GUI are saved in `settings.json` as `openCollections`, in the order opened, and read again once settings have loaded, in the background, so an `inu open` entry never waits for a large collection. One that can no longer be opened (moved, deleted, broken) is dropped from the list and its reason shown. `SettingsStore` keeps the file's other properties as before (decision 58); a list that isn't strings makes the file read as damaged, as a wrong type already did.

### 85. The collections sidebar: a flat list of the rows in view

*M8*. The sidebar has two tabs, History and Collections. Avalonia's `TreeView` doesn't virtualise its children, and `TreeDataGrid` waits on its licence (decision 17), so the tree is a virtualised `ListBox` of the rows expanded into view: each open collection, then its folders and requests, indented by depth. Expanding or collapsing inserts or removes its rows as one ranged change, which Avalonia's lists take in one go and which leaves the other rows, and the keyboard focus, in place (a reset, tried first, lost the focus). Which folders are expanded is kept by path, so collapsing a parent or reading a collection again keeps them so. Enter or a tap opens a request or toggles a folder; Right and Left expand and collapse, Left on a request goes to its folder; Ctrl+O (Cmd+O) opens a collection, and the toolbar's Close closes the selected row's collection. Opening the same folder again reads it again in place.

Each row is two text blocks (the expander or method and the name as runs of one, and a broken file's error), with no button: what costs time is Avalonia laying out the screenful of rows that expanding or scrolling realises, and a first version, with a grid, five text blocks, and a close button per row, took 40 to 48 ms to lay out after expanding 1,500 requests. Measured under the stall probe (JIT, Debug, headless, four runs): opening a 2,000-request collection with 1,500 in one folder, expanding that folder, scrolling to its end, opening its last request, and collapsing it blocked the UI thread for at most 23 to 38 ms; reading and listing the collection took 160 to 200 ms, off the UI thread; and the open collection holds about 14 MB of managed heap, which is every file's text and parsed nodes, kept for saving (M9).

### 86. The maintainer's answers to M8's review flags

*Decided by the maintainer*, in review of M8.

- **The fixtures match Bruno.** The maintainer opened `fixtures/bruno/orders-api` in Bruno and saved each request; nothing changed on disk, so the fixtures stand as Bruno's own output for M9's round trip. Bruno showed an unknown error on the gRPC request (`realtime/orders-stream.yml`); that is left for now.
- **Decision 83's differences from Bruno stand:** curl's default headers, duplicate header rows all sent, inherited headers replaced by name whatever its case, and JSON comments sent as shown with a note.
- **Reopening collections at start (decision 84) stays for now.** It should become a user-facing setting eventually; that is under Ideas.
- **The 14 MB an open 2,000-request collection holds, and the refused YAML (anchors, aliases, tags), are fine.**
- **The stall margin (decision 85) isn't blocking.** The maintainer is working on performance separately.

### 87. The editor takes in 10,000 lines at once, not 100,000

*Amends decision 68.* The UI-stall test for a 20 MB JSON response kept failing on CI's Intel macOS runner after decision 80, with a single stall of 500 ms on `master` and 264 ms when measured again, against 250 ms allowed in tests and 50 ms for INU itself. It was INU's own work, not the runner's.

- **Where.** Both stalls landed on the one step that puts a new preview on screen (`RequestTabViewModel.Response` set to a presented response): the editor taking in the preview's first 100,000 lines. During them the garbage collector paused for 16 and 22 ms, and the probe's own thread kept running, so the UI thread was busy, not the whole process stopped. The probe now reports that alongside each stall (`probe thread also stopped N ms`), and the test marks each step of putting the preview on screen.
- **Measured on the runner** (`macos-15-intel`, Debug; each size taken in 8 times, in each of 8 runs): taking in 100,000 lines held the UI thread for 9 to 94 ms, plus 2 to 37 ms of layout, with one to three collections every time; 20,000 took 1 to 18 ms plus up to 41 ms of layout; 10,000 took 1 or 2 ms, 17 ms at worst; 5,000 about 1 ms. Decision 68's 17 ms came from the Linux container, where 100,000 still measures 7 to 28 ms. Closing and deleting the replaced response's 20 MB temporary file took 3 to 17 ms there; that stays on the UI thread for now, under the bar.
- **The change.** `ResponseViewModel.FirstPartLines` is 10,000. The rest of a 2 MB preview goes in by decision 68's slices of about 8 ms, as "Load full" already did, so the first screen appears as before and the rest of the preview follows a slice at a time. Scrolling to the end before then shows the end of what has gone in.
- **Verified** with the stall tests 8 times in a row on the Intel macOS runner, twice. Before: 2 of 8 rounds failed, each on a single stall of about 265 ms. After: 0 of 16 failed on the 20 MB tests, whose worst stall was 18 to 149 ms.
- **Still marginal: the sidebar.** In those 16 rounds, `Loading_a_full_sidebar_of_1000_entries_…` failed once on a single 282 ms stall, with no collection and the probe's thread running, and was over 50 ms in most rounds (35 to 199 ms otherwise). Its test now marks starting, and the list arriving, so the next failure says which step it was. Not changed here: the cause isn't known yet (task M20).

### 88. The sidebar's stall on Intel macOS was the JIT; the stall tests warm the sidebar at full height

*M20. Amends decision 62's warm-up.* `Loading_a_full_sidebar_of_1000_entries_…` stalled once per run on CI's `macos-15-intel` runner, 44 to 301 ms, and failed decision 80's 250 ms limit.

- **Where.** Every stall came straight after the 1,000-entry list was swapped in on the UI thread: the layout of the rows on screen (16 at the window's default size; the list virtualises, so it never builds more). The swap itself takes under 1 ms. The test now marks the swap (`1000 rows swapped in`).
- **Why.** The stall tests' warm-up listed one or two rows, so the scroll bar, row recycling, and a full screen of rows first ran in the measured step, and the JIT compiled them there. With tiering off (every method fully optimised on first call), the test still stalled 85 to 325 ms; in a throwaway test, later windows laid out the same 16 rows in 9 to 43 ms, and a reload in 7 to 48 ms. A lighter row template (one string instead of a `TextBlock` of three `Run`s) made no measurable difference, so the row was left as it is. The shipped app is AOT-compiled and pays none of this.
- **The change** is in the tests only. `WarmUpAsync` fills the sidebar with 40 entries, more than a screen, and reloads it 3 times, so the rows' code has run past the JIT's unoptimised first tier. The sidebar test also measures the reload a CLI send causes on a full sidebar, the path every send takes, which it didn't before.
- **Verified** with the stall suite 8 times in a row on `macos-15-intel`, twice, with tiering on, as CI then ran, and with tiering off: 16 of 16 rounds passed, against a failing round in 4 of 16 before. The sidebar's worst stall per round was 25, 35, 35, 41, 43, 44, 62, and 182 ms with tiering on (the 182 ms round also stalled 93 ms before loading began), and 9.5 to 27 ms with tiering off. The reload: 24 to 40 ms, and 15 ms or less with tiering off.
- **Still near the limit:** the 20 MB response's first display, worst 194 ms in those rounds (153 ms with tiering off), before the step decision 87 fixed. That is task M21. The tests now run with tiering off (decision 89).

### 89. Every test runs with the JIT's tiering off, and the stall probe samples every 2 ms on Windows too

*Decided by the maintainer* (Q1, in review of M20): the tests, and the timing tests above all, should be as consistent from run to run as possible.

- **What.** `tests/Directory.Build.props` sets `TieredCompilation` to `false` for every test project, so each test host compiles a method optimised on its first call and never runs it unoptimised first. The .NET programs the tests start (the built `inu` in `BuiltBinaryTests`, and `Inu.HistoryProbe`) get `DOTNET_TieredCompilation=0`. It holds wherever the tests run, `make check`, CI, or an IDE, with nothing to set.
- **Why.** With tiering on, code that first runs inside a measured step runs unoptimised there, then recompiles after about 30 calls, so the same test measured different code from run to run and from the AOT app (decision 88). Warm-ups (decisions 62 and 88) still matter: the first call still compiles.
- **Cost.** None measurable: `make check`'s tests took 69 s on the nightly container, against 77 s before.
- The shipped binaries, the benchmarks (`bench/`), and the footprint harness are unchanged; they measure what ships.
- **What it found on Windows: the probe sampled every 13 ms there, not 2.** Run 8 times on every CI platform, the stall suite passed on macOS and Linux, but on Windows the trickling-response test failed 5 of 8 on "only ~100 samples", and 2 of 8 with tiering on as well. `Thread.Sleep(2)` waits a whole timer tick, about 15.6 ms on Windows by default: 101 to 116 samples in a 1.3 s trickle, and each stall under-reported by up to a tick. The probe now waits on a high-resolution waitable timer on Windows (`ProbeTimer`; per timer, so the code under test keeps the process's usual timers): 486 to 580 samples in the same 1.3 s, and the trickling test passed 8 of 8.
- **Which exposed a bug in the tests: reading the probe too early.** Tests waited for a total of samples after a step (`Samples > 10`) before reading the probe. Sampling faster, the total could already be reached before the step, so the wait returned at once, before the job queued behind the step's stall had run, and the stall went unmeasured (the probe's own self-test, 2 of 8 on Windows). Traced on the runner: no job was late, and none ran during the block. `DispatcherStallProbe.SampleOnAsync(n)` waits for `n` more samples than when it's called, and every wait after a measured step uses it. `A_block_is_measured_however_many_samples_came_before_it` fails every time with the old wait.

### 90. The 20 MB first display on Intel macOS: slices sized to the machine, and the window opened before the probe starts

*M21. Amends decisions 68 and 87.* `A_20_MB_single_line_JSON_response_shows_a_preview_and_its_end_…` failed once in 16 rounds on CI's `macos-15-intel` runner (280 ms) before any change, and went past 100 ms in 5 others. Traced with marks on the probe's timeline, then with .NET's EventPipe sampler on the runner, which recorded the UI thread's stack every millisecond beside each stall.

- **What INU did: slices that never got smaller.** The rest of a preview, and "Load full", go into the editor in slices meant to take 8 ms. Each was sized as a count of lines, adapted from the last slice's time, but also cut at 32 KB; once the count passed what 32 KB holds, the cap set every slice however long it took. On the container 32 KB takes about 1.5 ms, so it never showed; on the runner the slices over 10 ms took 10 to 39 ms, twice 107 ms. `AppendSlices` now sizes each slice in characters from what the last one actually inserted (16 KB first, then between 1 KB and the same 32 KB cap), ends it after the last line break within reach, and never between the halves of a surrogate pair.
- **What the test did: open the window inside the measured step.** The 20 MB and 200 MB tests started their probe before opening a new window; every other stall test opens it first. The one failure was a single 280 ms stall between creating the window and its first layout, and opening it took 33 to 50 ms in most rounds (about 10 ms on the container). Opening the window is INU starting up, which PLAN §4.9's cold start measures on the AOT app, so these tests now open the window, wait for the sidebar's first listing, and then start the probe.
- **What neither did: the runner.** In the profiled stalls over 100 ms that remained, the UI thread was idle in the dispatcher's wait while the probe's job was late (110 to 131 ms), blocked on a lock inside `DispatcherTimer.Restart` (125 ms), or not sampled at all (1 or 2 samples in 100 ms or more, so the whole process was off the CPU). Others were Avalonia's compositor drawing with Skia, which the headless test platform runs on the UI thread and a desktop app runs on its render thread. None of it is INU's work, and none is the JIT's: tiering is off (decision 89) and the warm-up runs every step first.
- **Verified** with the whole stall suite 8 times, twice on `macos-15-intel` and once on Windows and Linux. The 20 MB first display passed all 16 Intel rounds, worst 12 to 207 ms (the 207 in a round where five unrelated tests were high too). The suite passed 13 of 16 rounds there: the 2,000-request collection failed twice (269 and 351 ms, its list's layout on a starved process) and Load full once (286 ms; profiled again, its high stalls were the idle wait and headless rendering, never a slice). Windows and Linux passed 8 of 8. How CI should treat that runner is Q1.
