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

Collections stay in git and can be shared with an existing tool, so INU reads and writes Bruno's format, round-trips it byte for byte, and never adds INU-specific extensions. Which of Bruno's two formats comes first is an open question in the roadmap (blocks M8). *Setup default.*

### 15. An in-process Kestrel fixture for engine and CLI tests

Tests are deterministic and run offline, and echo endpoints that return the raw request let them assert exactly what was sent over the wire. *Setup default.*

### 16. The footprint budgets are targets until M6 measures them

PLAN §4.9's numbers are setup defaults. M6 records the first measured baselines here, and CI then fails on a regression of more than 15%. Changing a budget is the maintainer's call. *Setup default.*

### 17. No TreeDataGrid until its licence is confirmed

Use Avalonia's virtualizing list controls instead. *Setup default.*

### 18. Unsigned releases until code signing is resolved

M6 produces unsigned artifacts. Whether signing certificates exist is an open question in the roadmap. *Setup default.*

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

`inu --version` prints `inu <version>\n` to stdout and exits 0. `--help`/`-h` print usage to stdout and exit 0. No arguments prints usage to stderr and exits 1, and any other argument, including one after `--version`, is refused by name with exit 1 (PLAN §4.3's usage-error code). Output is UTF-8 without a BOM and uses `\n` on every platform. The version is `Version` in `Directory.Build.props`, **0.1.0**, without the commit hash so builds are reproducible.

### 26. The GUI executable is `INU`, and `inu` goes in a `bin/` subfolder

*Decided by the maintainer* while PR #3 was in review, answering the roadmap question it raised. PLAN §4.3's names stand: the desktop app's executable is `INU` and the CLI is `inu`. Windows and macOS's default filesystems ignore case, so the two can't share a directory. Installs put `INU` at the install root and `inu` in a `bin/` subfolder that goes on the PATH: `INU.exe` and `bin\inu.exe` on Windows; on macOS the app is `INU.app`, and M6 decides where its `bin/` folder lives. `Inu.App.csproj` sets `AssemblyName` to `INU` (the project and namespaces keep `Inu.App`), and `make publish-aot` still writes the two to separate `cli/` and `app/` directories. M6 builds this layout, and M7 launches the GUI from it.
