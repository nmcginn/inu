# Architecture

## Shape

*Intended until M0 lands, then as-built. Update in every PR that adds, moves, or removes a module.*

```
Inu.slnx
global.json                 # pinned .NET 10 SDK
Directory.Build.props       # Nullable, warnings as errors, IsAotCompatible, analyzers
Directory.Packages.props    # every package version, pinned in one place
Makefile                    # check, run, run-cli, publish-aot (+ bench targets from M3)
src/
  Inu.Core/                 # pure: request/response models, the engine, variables, history store,
                            # Bruno I/O, GraphQL schema logic. No UI, no console, no static mutable state.
  Inu.Cli/                  # `inu`: subcommand routing, curl-subset parser, output formatting, exit codes.
                            # References Core only.
  Inu.App/                  # INU: Avalonia views and thin CommunityToolkit.Mvvm view-models over Core.
tests/
  Inu.Core.Tests/           # engine against in-process Kestrel, history store, variables, Bruno round-trips
  Inu.Cli.Tests/            # the CLI entry point in-process with fake stdout/stderr/TTY and a temp history dir
  Inu.App.Tests/            # Avalonia.Headless view-model and interaction tests
  Inu.Architecture.Tests/   # the boundary rules below
bench/
  Inu.Bench/                # BenchmarkDotNet + footprint harness for both binaries
fixtures/
  bruno/                    # sample collections for round-trip tests, pinned to a Bruno version
  curl/                     # curl command lines with expected parsed requests
```

## The rule

There are three layers, and only one of them has logic worth testing on its own.

- **`Inu.Core`** owns behaviour: what a request is, how it goes over the wire, what came back, how it's stored, how variables resolve, how collection files are read and written. It may use the BCL and AOT-clean libraries. It may not reference Avalonia or any UI assembly, write to `System.Console`, hold static mutable state, or touch the filesystem, the OS secret store, or the clock except through abstractions passed in (`TimeProvider`, a file-system interface, an `ISecretStore`). Expected failures come back as values.
- **`Inu.Cli`** owns the terminal: argv in, bytes out, exit code. It parses curl-style flags into a Core request, calls the engine, and formats the result under the PLAN §4.3 output rules. Its entry point takes its stdout, stderr, TTY flags, environment, and history directory as parameters so tests can run it in-process. It may not reference Avalonia.
- **`Inu.App`** owns the window: views, view-models, dispatching. View-models call Core off the UI thread and marshal results back; they hold UI state, not behaviour.

The CLI and the GUI never call each other. They meet in the history store (SQLite WAL, polled via `PRAGMA data_version`), and in exactly one other place: the `inu open` named pipe, which carries a single well-formed "open this history id" message and rejects anything else.

This boundary is load-bearing because it is what makes the first two priorities checkable. Every byte the engine sends can be asserted against an echo server in the same process; history concurrency can be tested with plain processes and a temp directory; and nothing interesting needs a window, a real terminal, or the internet to reach from a test. `Inu.Architecture.Tests` enforces it, and M0 proves the test fails on a deliberate violation.

## Testing

Run `make check`. The suite needs no credentials and no network, and that is a property to defend rather than a coincidence.

- **Engine (Core):** in-process Kestrel on loopback with an endpoint per awkward case; echo endpoints return the raw request as received, so header case, order, duplicates, and bodies are asserted byte for byte. Timeouts, cancellation (≤ 100 ms), trickling chunked responses, redirect loops, and TLS failures with a generated self-signed certificate.
- **CLI:** the entry point run in-process with injected streams, a fake TTY, and a temp history directory; assertions on stdout bytes, stderr text, exit code, and the history row. Golden tests map `fixtures/curl` command lines to expected parsed requests, and every unsupported flag has a test proving it fails by name.
- **History store:** multi-process concurrency (two writers plus a reader as separate processes), retention caps, an unwritable directory, and a scan of everything written proving no secret value appears.
- **Collections:** golden round-trip tests over `fixtures/bruno`; output must equal input byte for byte, including blocks INU doesn't understand.
- **GUI:** Avalonia.Headless tests drive view-models and key interactions and assert on state, not pixels; a dispatcher-stall probe fails any test that blocks the UI thread for 50 ms or more.
- **GraphQL:** an in-process Hot Chocolate server with a fixture schema; completion asserted at fixed cursor positions.
- **Architecture:** assembly-reference and API-usage rules from the section above.
- **Performance:** BenchmarkDotNet for hot paths; a footprint harness that launches both AOT binaries and compares startup time and working set against stored baselines (fails on a regression over 15%).

## Errors

- Core's public surface returns expected failures as typed results (for example a send result that distinguishes DNS, connect, TLS, timeout, cancelled, and HTTP status), not exceptions. Exceptions mean a bug.
- The CLI maps those results to the PLAN §4.3 exit codes (0, 1, 2, 3, 130) and writes one plain sentence to stderr saying what failed and what to do next. Usage errors name the offending flag and the nearest supported one.
- The GUI shows the same failures in the response pane, worded the same way; it never shows a stack trace to the user.
- A failed history write is a warning, never a failed request: the response is still printed or shown.
- No error message, log line, or exception message contains a secret value (an `Authorization` header, a secret variable, a token).
