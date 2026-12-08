# INU

[![CI](https://github.com/nmcginn/inu/actions/workflows/ci.yml/badge.svg?branch=master)](https://github.com/nmcginn/inu/actions/workflows/ci.yml?query=branch%3Amaster)
[![Ko-fi](https://img.shields.io/badge/Ko--fi-support%20INU-FF5E5B?logo=ko-fi&logoColor=white)](https://ko-fi.com/nmcginn)

<img src="assets/mascot/inu-256.png" width="128" align="right" alt="INU's mascot, a shiba with a </> tag on its collar">

**INU's Not Unwieldy.** A fast, local-first REST and GraphQL client for Windows and macOS: a curl-shaped CLI and a light native desktop app that share one engine and one history.

Fire a request from your terminal with the curl flags you already know (`inu send -X POST … -H … -d …`), pipe the byte-exact body to `jq`, and when the response needs a closer look, find it in the INU desktop app's history, ready to edit, re-send, or save into a Bruno collection. It is built for developers whose laptops are already running a browser, an IDE, Teams, and Docker: NativeAOT binaries, no webview, no accounts, no telemetry, and no network traffic except the requests you send.

犬 (inu) is Japanese for dog. The mascot is a shiba; the artwork is in [`assets/mascot/`](assets/mascot/).

> **Status: early.** `inu send` works: curl's common flags, a byte-exact body on stdout, and pretty JSON on a terminal (`inu send --help` lists the flags). Every send is saved to history, and `inu history` lists it; the desktop app that browses it is still an empty window. The code is being built one reviewed pull request at a time. See [`docs/ROADMAP.md`](docs/ROADMAP.md).

## Development

```sh
dotnet restore
make run                       # the desktop app
make run-cli ARGS="send --help"  # the CLI
make check                     # everything CI runs; run before pushing
make publish-aot               # NativeAOT builds of both, linux-x64 by default (RID=osx-arm64 etc.)
```

You'll need the .NET 10 SDK, pinned in `global.json`, plus the platform's NativeAOT prerequisites for `make publish-aot` (clang and zlib development headers on Linux, the Xcode command-line tools on macOS, the C++ build tools on Windows).

## How it's built

Most changes are written by Claude and land as one reviewed pull request per night. [`docs/ROADMAP.md`](docs/ROADMAP.md) is the backlog that drives it, [`docs/PLAN.md`](docs/PLAN.md) is the design, and [`CLAUDE.md`](CLAUDE.md) holds the priorities everything is judged by.

## Support

INU is free, and it stays that way: no accounts, no paid tier, no nag screens. If it saves you time and you'd like to say thanks, you can [buy the maintainer a coffee on Ko-fi](https://ko-fi.com/nmcginn).

## Licence

MIT. See [`LICENSE`](LICENSE).
