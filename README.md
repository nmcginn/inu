# INU

[![CI](https://github.com/nmcginn/inu/actions/workflows/ci.yml/badge.svg?branch=master)](https://github.com/nmcginn/inu/actions/workflows/ci.yml?query=branch%3Amaster)
[![Ko-fi](https://img.shields.io/badge/Ko--fi-support%20INU-FF5E5B?logo=ko-fi&logoColor=white)](https://ko-fi.com/nmcginn)

<img src="assets/mascot/inu-256.png" width="128" align="right" alt="INU's mascot, a shiba with a </> tag on its collar">

**INU's Not Unwieldy.** A fast, local-first REST and GraphQL client for Windows and macOS: a curl-shaped CLI and a light native desktop app that share one engine and one history.

Fire a request from your terminal with the curl flags you already know (`inu send -X POST … -H … -d …`), pipe the byte-exact body to `jq`, and when the response needs a closer look, find it in the INU desktop app's history, ready to edit, re-send, or save into a Bruno collection. It is built for developers whose laptops are already running a browser, an IDE, Teams, and Docker: NativeAOT binaries, no webview, no accounts, no telemetry, and no network traffic except the requests you send.

犬 (inu) is Japanese for dog. The mascot is a shiba; the artwork is in [`assets/mascot/`](assets/mascot/).

## What works today

INU is early: not yet released, and built one reviewed pull request at a time ([`docs/ROADMAP.md`](docs/ROADMAP.md) says what's next). What's there:

- **`inu send`**: curl's common flags (`-X`, `-H`, `-d`, `-u`, `-L`, `-k`, `-x`, `-o`, `-i`, `-v`, and more), a byte-exact body on stdout when piped, pretty JSON on a terminal. A curl flag INU doesn't support is refused by name, never ignored.
- **History**: every send is saved. `inu history` lists it, `inu open` shows an entry in the desktop app, and `inu save` saves one into a Bruno collection.
- **Bruno collections**, in both YAML and `.bru`: opened, edited, and saved in the desktop app without disturbing the rest of each file; environments, variables, and secrets; `inu run` sends a request from one, as Bruno's CLI would. A Postman collection export can be imported into a new one, written as Bruno's own import writes it, with a list of anything that didn't come across.
- **Auth**: Basic, Bearer, API key, and OAuth 2.0 client credentials, in collections and with `inu send --bearer` or `--oauth2-profile`.
- **GraphQL**: a query editor that checks and completes against the endpoint's schema, fetched only when you ask.
- **The desktop app** also takes a pasted curl command (Ctrl+Shift+V), shows 20 MB responses without freezing, and has light and dark themes. Both front ends honour curl's proxy variables.

```sh
inu send http://localhost:8080/users/1                # pretty JSON on a terminal
inu send -d '{"name":"shiba"}' -H 'Content-Type: application/json' http://localhost:8080/users | jq .id
inu history                                           # what you've sent
inu open                                              # the latest send, in the desktop app
inu save <id> --to my-api/users/create-user           # into a Bruno collection
inu run my-api/users/get-user.yml --env local         # a collection request, variables filled in
```

## Installing a build

There are no releases yet ([the roadmap](docs/ROADMAP.md) has a task for them). CI attaches unsigned builds to each run's summary page, under **Artifacts**: `inu-win-x64` from every [CI](https://github.com/nmcginn/inu/actions/workflows/ci.yml?query=branch%3Amaster) run on `master`. It holds the desktop app with the `inu` CLI beside it. CI doesn't build for macOS; `make package` on a Mac does, into `artifacts/package/`.

**Windows.** Unzip `inu-<version>-win-x64.zip` wherever you keep tools; you get `INU\INU.exe` and `INU\bin\inu.exe`. Add `INU\bin` to your `PATH` for `inu`, and keep it inside `INU`: `inu open` starts the app from the folder above its own. The files aren't signed, so SmartScreen may stop the first launch: choose **More info**, then **Run anyway**. Right-clicking the zip and ticking **Unblock** in its properties before unzipping avoids that.

**macOS.** Unzip `inu-<version>-osx-arm64.zip` (or `osx-x64` on an Intel Mac) and move `INU.app` to `/Applications`. Because the app isn't signed with an Apple Developer ID, macOS refuses to open a downloaded copy; clear the download flag once with `xattr -dr com.apple.quarantine /Applications/INU.app`. For `inu` on your `PATH`, link it from inside the app: `sudo ln -s /Applications/INU.app/Contents/MacOS/bin/inu /usr/local/bin/inu`. `inu open` asks macOS for the app named INU, which it finds in `/Applications` or anywhere you have opened it from before.

## Development

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (10.0.115 or later, per `global.json`), GNU `make`, and bash (on Windows, Git Bash with `make` added). Release builds also need the platform's NativeAOT toolchain: the Xcode command-line tools on macOS, the C++ build tools on Windows, and clang and zlib's development headers on Linux.

```sh
make                         # list every target
make run                     # the desktop app, from source
make run-cli ARGS="send --help"
make check                   # what CI gates on: format, build, the functional tests. Run before pushing
make format                  # fix what `make check` says is misformatted
make package                 # a NativeAOT install for this machine, in artifacts/package (RID= for another)
```

A first look around:

- `src/Inu.Core` is the engine, history, Bruno I/O, variables, and GraphQL, with no UI. `src/Inu.Cli` and `src/Inu.App` (Avalonia) are thin shells over it. [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md) maps every module.
- Tests run against in-process servers on loopback, so they need no network or setup: `tests/Inu.Core.Tests` for behaviour, `Inu.Cli.Tests` and `Inu.App.Tests` (headless Avalonia) for each front end, and `Inu.Architecture.Tests` to keep Core pure.
- `fixtures/bruno/` holds sample collections to open in the app or `inu run`; `fixtures/postman/` holds Postman exports to import.
- [`CLAUDE.md`](CLAUDE.md) has the priorities and rules every change is judged by; [`docs/PLAN.md`](docs/PLAN.md) is the design and [`docs/DECISIONS.md`](docs/DECISIONS.md) the reasoning behind it.

## How it's built

Most changes are written by Claude and land as one reviewed pull request per night. [`docs/ROADMAP.md`](docs/ROADMAP.md) is the backlog that drives it (`/nightly` in [`.claude/commands/`](.claude/commands/nightly.md) is the procedure), and the maintainer reviews each one in the morning.

## Support

INU is free, and it stays that way: no accounts, no paid tier, no nag screens. If it saves you time and you'd like to say thanks, you can [buy the maintainer a coffee on Ko-fi](https://ko-fi.com/nmcginn).

## Licence

MIT. See [`LICENSE`](LICENSE).
