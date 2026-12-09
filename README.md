# INU

[![CI](https://github.com/nmcginn/inu/actions/workflows/ci.yml/badge.svg?branch=master)](https://github.com/nmcginn/inu/actions/workflows/ci.yml?query=branch%3Amaster)
[![Ko-fi](https://img.shields.io/badge/Ko--fi-support%20INU-FF5E5B?logo=ko-fi&logoColor=white)](https://ko-fi.com/nmcginn)

<img src="assets/mascot/inu-256.png" width="128" align="right" alt="INU's mascot, a shiba with a </> tag on its collar">

**INU's Not Unwieldy.** A fast, local-first REST and GraphQL client for Windows and macOS: a curl-shaped CLI and a light native desktop app that share one engine and one history.

Fire a request from your terminal with the curl flags you already know (`inu send -X POST … -H … -d …`), pipe the byte-exact body to `jq`, and when the response needs a closer look, find it in the INU desktop app's history, ready to edit, re-send, or save into a Bruno collection. It is built for developers whose laptops are already running a browser, an IDE, Teams, and Docker: NativeAOT binaries, no webview, no accounts, no telemetry, and no network traffic except the requests you send.

犬 (inu) is Japanese for dog. The mascot is a shiba; the artwork is in [`assets/mascot/`](assets/mascot/).

> **Status: early.** `inu send` works: curl's common flags, a byte-exact body on stdout, and pretty JSON on a terminal (`inu send --help` lists the flags). Every send is saved to history, `inu history` lists it, `inu open` shows an entry in the desktop app, starting the app if it isn't running, and `inu save` saves an entry into a Bruno collection as a new request. The desktop app sends requests, browses that history as it grows, shows large responses without freezing, opens Bruno collections and sends their requests, and saves any entry into one. The code is being built one reviewed pull request at a time. See [`docs/ROADMAP.md`](docs/ROADMAP.md).

## Installing a build

There are no releases yet. CI attaches unsigned builds to each run's summary page, under **Artifacts**: `inu-win-x64` from every [CI](https://github.com/nmcginn/inu/actions/workflows/ci.yml?query=branch%3Amaster) run, and `inu-osx-x64` from every [macOS](https://github.com/nmcginn/inu/actions/workflows/macos.yml?query=branch%3Amaster) run on `master`. Each holds the desktop app with the `inu` CLI beside it. CI doesn't build for Apple silicon; `make package RID=osx-arm64` on a Mac does.

**Windows.** Unzip `inu-<version>-win-x64.zip` wherever you keep tools; you get `INU\INU.exe` and `INU\bin\inu.exe`. Add `INU\bin` to your `PATH` for `inu`, and keep it inside `INU`: `inu open` starts the app from the folder above its own. The files aren't signed, so SmartScreen may stop the first launch: choose **More info**, then **Run anyway**. Right-clicking the zip and ticking **Unblock** in its properties before unzipping avoids that.

**macOS.** Unzip `inu-<version>-osx-arm64.zip` (or `osx-x64` on an Intel Mac) and move `INU.app` to `/Applications`. Because the app isn't signed with an Apple Developer ID, macOS refuses to open a downloaded copy; clear the download flag once with `xattr -dr com.apple.quarantine /Applications/INU.app`. For `inu` on your `PATH`, link it from inside the app: `sudo ln -s /Applications/INU.app/Contents/MacOS/bin/inu /usr/local/bin/inu`. `inu open` asks macOS for the app named INU, which it finds in `/Applications` or anywhere you have opened it from before.

## Development

```sh
dotnet restore
make run                       # the desktop app
make run-cli ARGS="send --help"  # the CLI
make check                     # what gates CI: format, build, the functional tests; run before pushing
make perf                      # the performance tests (UI stalls); CI reports them without gating
make publish-aot               # NativeAOT builds of both, linux-x64 by default (RID=osx-arm64 etc.)
make package                   # those builds laid out as an install, zipped, in artifacts/package
make footprint                 # measure the install against the budgets in docs/PLAN.md §4.9
```

You'll need the .NET 10 SDK, pinned in `global.json`, plus the platform's NativeAOT prerequisites for `make publish-aot` (clang and zlib development headers on Linux, the Xcode command-line tools on macOS, the C++ build tools on Windows).

## How it's built

Most changes are written by Claude and land as one reviewed pull request per night. [`docs/ROADMAP.md`](docs/ROADMAP.md) is the backlog that drives it, [`docs/PLAN.md`](docs/PLAN.md) is the design, and [`CLAUDE.md`](CLAUDE.md) holds the priorities everything is judged by.

## Support

INU is free, and it stays that way: no accounts, no paid tier, no nag screens. If it saves you time and you'd like to say thanks, you can [buy the maintainer a coffee on Ko-fi](https://ko-fi.com/nmcginn).

## Licence

MIT. See [`LICENSE`](LICENSE).
