SHELL := /bin/bash
# CI runs `make check`, and on every platform the scripts behind publish-aot, package, and footprint
# (.github/workflows/ci.yml).
SOLUTION := Inu.slnx
RID ?= linux-x64
PUBLISH_DIR := artifacts/publish/$(RID)
ARGS ?=
BENCH ?= *

export DOTNET_CLI_TELEMETRY_OPTOUT := 1
export DOTNET_NOLOGO := 1
# Avalonia's build task sends build telemetry unless this is set (decision 45).
export AVALONIA_TELEMETRY_OPTOUT := 1

.PHONY: check perf restore format build test run run-cli publish-aot package footprint bench clean

## check: what gates CI (format, warnings-as-errors build, the functional tests). Must pass before a push.
# Timings inside these tests are recorded, not asserted (decision 93): set INU_GATE_TIMINGS=1 to
# fail on them, and INU_TIMING_REPORT=<dir> to keep them.
check: restore
	dotnet format $(SOLUTION) --verify-no-changes --no-restore
	dotnet build $(SOLUTION) --no-restore -warnaserror
	dotnet test $(SOLUTION) --no-build --filter "Category!=Performance"

## perf: the performance tests (UI stalls, the stall probe), bars gated. CI reports them without gating.
# In a process of their own, so no other test's garbage is on the heap their collections pause for
# (decisions 62 and 75).
perf: restore
	dotnet build $(SOLUTION) --no-restore -warnaserror
	INU_GATE_TIMINGS=1 dotnet test tests/Inu.App.Tests --no-build --filter "Category=Performance"

restore:
	dotnet restore $(SOLUTION)

## format: apply the formatting `make check` verifies.
format: restore
	dotnet format $(SOLUTION) --no-restore

## run: the desktop app, from source.
run:
	dotnet run --project src/Inu.App

## run-cli: the CLI from source, e.g. make run-cli ARGS="--version"
run-cli:
	dotnet run --project src/Inu.Cli -- $(ARGS)

## publish-aot: NativeAOT builds of `inu` and the GUI for $(RID), failing on any warning.
publish-aot:
	scripts/publish-aot.sh $(RID)

## package: publish-aot, then the install layout and its archive in artifacts/package (decision 72).
package: publish-aot
	scripts/package.sh $(RID)

## footprint: package, then measure it against PLAN §4.9 and bench/footprint/$(RID).json (decision 73).
# Linux needs a display for the GUI: run it under xvfb-run there, as CI does.
footprint: package
	dotnet run -c Release --project bench/Inu.Footprint -- --package artifacts/package/$(RID) --rid $(RID) \
		--baseline bench/footprint/$(RID).json --out artifacts/footprint/$(RID)

## bench: BenchmarkDotNet in Release over Core's hot paths, e.g. make bench BENCH='*Save*'.
# Not part of `make check`: a full run takes a few minutes. Results go to artifacts/bench.
bench:
	dotnet run -c Release --project bench/Inu.Bench -- --filter '$(BENCH)' --artifacts artifacts/bench

clean:
	dotnet clean $(SOLUTION)
	rm -rf artifacts
