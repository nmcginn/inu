SHELL := /bin/bash
# CI runs `make check`, and on every platform the scripts behind publish-aot, package, and footprint
# (.github/workflows/ci.yml).
SOLUTION := Inu.slnx
ARGS ?=
BENCH ?= *

# NativeAOT builds only for the operating system it runs on, so the release targets default to this
# machine's runtime identifier. RID=<rid> overrides it (linux-x64, win-x64, osx-arm64, osx-x64).
HOST_OS := $(shell uname -s)
HOST_ARCH := $(shell uname -m)
ifeq ($(HOST_OS),Darwin)
  HOST_RID_OS := osx
else ifneq ($(filter MINGW% MSYS% CYGWIN%,$(HOST_OS)),)
  HOST_RID_OS := win
else
  HOST_RID_OS := linux
endif
ifneq ($(filter arm64 aarch64,$(HOST_ARCH)),)
  HOST_RID_ARCH := arm64
else
  HOST_RID_ARCH := x64
endif
RID ?= $(HOST_RID_OS)-$(HOST_RID_ARCH)

export DOTNET_CLI_TELEMETRY_OPTOUT := 1
export DOTNET_NOLOGO := 1
# Avalonia's build task sends build telemetry unless this is set (decision 45).
export AVALONIA_TELEMETRY_OPTOUT := 1

.DEFAULT_GOAL := help
.PHONY: help restore run run-cli check format perf bench publish-aot package footprint clean

# `make help` lists every target with a `## name: what it does` line above it, under the `##@`
# heading before it.
help:
	@echo "Usage: make <target> [RID=$(RID)] [ARGS=\"...\"] [BENCH='...']"
	@awk '/^##@ / { printf "\n%s\n", substr($$0, 5) } \
		/^## [a-z-]+: / { name = $$2; sub(/:$$/, "", name); desc = $$0; sub(/^## [a-z-]+: /, "", desc); \
			printf "  %-12s %s\n", name, desc }' $(firstword $(MAKEFILE_LIST))

##@ Develop

## run: the desktop app, from source.
run:
	dotnet run --project src/Inu.App

## run-cli: the CLI from source, e.g. make run-cli ARGS="send --help"
run-cli:
	dotnet run --project src/Inu.Cli -- $(ARGS)

## restore: fetch the NuGet packages (the targets that need them do this first).
restore:
	dotnet restore $(SOLUTION)

## clean: remove build output and artifacts/.
clean:
	dotnet clean $(SOLUTION)
	rm -rf artifacts

##@ Check

## check: what gates CI: format, a warnings-as-errors build, the functional tests.
# Must pass before a push. Timings inside these tests are recorded, not asserted (decision 93): set
# INU_GATE_TIMINGS=1 to fail on them, and INU_TIMING_REPORT=<dir> to keep them.
check: restore
	dotnet format $(SOLUTION) --verify-no-changes --no-restore
	dotnet build $(SOLUTION) --no-restore -warnaserror
	dotnet test $(SOLUTION) --no-build --filter "Category!=Performance"

## format: apply the formatting `make check` verifies.
format: restore
	dotnet format $(SOLUTION) --no-restore

## perf: the performance tests (UI stalls), bars gated. Run after any GUI change.
# CI reports them without gating. In a process of their own, so no other test's garbage is on the
# heap their collections pause for (decisions 62 and 75).
perf: restore
	dotnet build $(SOLUTION) --no-restore -warnaserror
	INU_GATE_TIMINGS=1 dotnet test tests/Inu.App.Tests --no-build --filter "Category=Performance"

## bench: BenchmarkDotNet over Core's hot paths, e.g. make bench BENCH='*Save*'.
# Not part of `make check`: a full run takes a few minutes. Results go to artifacts/bench.
bench:
	dotnet run -c Release --project bench/Inu.Bench -- --filter '$(BENCH)' --artifacts artifacts/bench

##@ Release builds (for this machine's RID unless RID= is given)

## publish-aot: NativeAOT builds of `inu` and INU, failing on any warning.
publish-aot:
	scripts/publish-aot.sh $(RID)

## package: publish-aot, then the install layout and its archive (decision 72).
package: publish-aot
	scripts/package.sh $(RID)

## footprint: package, then measure it against PLAN §4.9's budgets (decision 73).
# Linux needs a display for the GUI: run it under xvfb-run there, as CI does.
footprint: package
	dotnet run -c Release --project bench/Inu.Footprint -- --package artifacts/package/$(RID) --rid $(RID) \
		--baseline bench/footprint/$(RID).json --out artifacts/footprint/$(RID)
