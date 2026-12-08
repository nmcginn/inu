SHELL := /bin/bash
# Everything CI runs is `make check` and `make publish-aot` (.github/workflows/ci.yml).
SOLUTION := Inu.slnx
RID ?= linux-x64
PUBLISH_DIR := artifacts/publish/$(RID)
ARGS ?=
BENCH ?= *

export DOTNET_CLI_TELEMETRY_OPTOUT := 1
export DOTNET_NOLOGO := 1
# Avalonia's build task sends build telemetry unless this is set (decision 45).
export AVALONIA_TELEMETRY_OPTOUT := 1

.PHONY: check restore format build test run run-cli publish-aot bench clean

## check: everything CI runs (format, warnings-as-errors build, tests). Must pass before a push.
check: restore
	dotnet format $(SOLUTION) --verify-no-changes --no-restore
	dotnet build $(SOLUTION) --no-restore -warnaserror
	dotnet test $(SOLUTION) --no-build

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
# Trim and AOT warnings are already errors (TreatWarningsAsErrors), but ILC can also
# report warnings that don't fail the publish, so the log is checked too.
publish-aot:
	@rm -rf $(PUBLISH_DIR)
	@mkdir -p $(PUBLISH_DIR)
	set -o pipefail; dotnet publish src/Inu.Cli -c Release -r $(RID) -o $(PUBLISH_DIR)/cli 2>&1 | tee $(PUBLISH_DIR)/cli.log
	set -o pipefail; dotnet publish src/Inu.App -c Release -r $(RID) -o $(PUBLISH_DIR)/app 2>&1 | tee $(PUBLISH_DIR)/app.log
	@if grep -Eiq ': warning [A-Z]+[0-9]+' $(PUBLISH_DIR)/cli.log $(PUBLISH_DIR)/app.log; then \
		echo "publish-aot: warnings found (decision 5 says zero):"; \
		grep -Eih ': warning [A-Z]+[0-9]+' $(PUBLISH_DIR)/cli.log $(PUBLISH_DIR)/app.log | sort -u; \
		exit 1; \
	fi
	@echo "publish-aot: zero warnings. Sizes (debug symbols, *.dbg and *.pdb, excluded):"
	@for d in cli app; do \
		find $(PUBLISH_DIR)/$$d -type f ! -name '*.dbg' ! -name '*.pdb' -printf '%s %p\n' \
			| awk -v d=$$d '{ printf "  %-52s %6.1f MB\n", $$2, $$1 / 1048576; t += $$1 } END { printf "  %-52s %6.1f MB\n", d " total", t / 1048576 }'; \
	done

## bench: BenchmarkDotNet in Release over Core's hot paths, e.g. make bench BENCH='*Save*'.
# Not part of `make check`: a full run takes a few minutes. Results go to artifacts/bench.
bench:
	dotnet run -c Release --project bench/Inu.Bench -- --filter '$(BENCH)' --artifacts artifacts/bench

clean:
	dotnet clean $(SOLUTION)
	rm -rf artifacts
