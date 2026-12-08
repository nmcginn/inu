#!/usr/bin/env bash
# SessionStart hook: make the .NET 10 SDK available and restore packages in
# Claude Code cloud sessions. Local sessions are left alone: the maintainer
# manages their own SDK. Safe before M0 (no global.json, no solution yet).
#
# Anything printed to stdout is shown to the session, so keep it short and
# useful; installer noise goes to $LOG.
set -uo pipefail

[ "${CLAUDE_CODE_REMOTE:-}" = "true" ] || exit 0

cd "${CLAUDE_PROJECT_DIR:-$(git rev-parse --show-toplevel)}" || exit 0
LOG="${TMPDIR:-/tmp}/inu-session-start.log"
: > "$LOG"

# Export for this script and, via CLAUDE_ENV_FILE, for the session's shells.
persist() {
  eval "$1"
  if [ -n "${CLAUDE_ENV_FILE:-}" ]; then echo "$1" >> "$CLAUDE_ENV_FILE"; fi
}
persist 'export DOTNET_CLI_TELEMETRY_OPTOUT=1'
persist 'export DOTNET_NOLOGO=1'
persist 'export AVALONIA_TELEMETRY_OPTOUT=1'
persist 'export DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1'

# With global.json (from M0), `dotnet --version` fails unless the pinned SDK
# resolves under its rollForward policy. Before M0, any 10.0 SDK will do.
sdk_ok() {
  command -v dotnet >/dev/null 2>&1 || return 1
  if [ -f global.json ]; then
    dotnet --version >/dev/null 2>&1
  else
    dotnet --list-sdks 2>/dev/null | grep -q '^10\.'
  fi
}

# Decision 20: the default cloud network blocks dot.net, but Ubuntu's own
# archive is reachable and carries the SDK and the NativeAOT compiler.
# sqlite3 and GNU time are for /nightly's hands-on checks (inspecting the
# history database, measuring peak memory).
pkgs=()
sdk_ok || pkgs+=(dotnet-sdk-10.0 dotnet-sdk-aot-10.0)
command -v sqlite3 >/dev/null 2>&1 || pkgs+=(sqlite3)
[ -x /usr/bin/time ] || pkgs+=(time)
if [ "${#pkgs[@]}" -gt 0 ] && [ "$(id -u)" = 0 ] && command -v apt-get >/dev/null 2>&1; then
  {
    apt-get update -qq
    DEBIAN_FRONTEND=noninteractive apt-get install -y -qq "${pkgs[@]}"
  } >> "$LOG" 2>&1
fi

# Fallback: Microsoft's installer. Needs dot.net and builds.dotnet.microsoft.com
# on the environment's allowed hosts.
if ! sdk_ok; then
  if [ -f global.json ]; then src=(--jsonfile global.json); else src=(--channel 10.0); fi
  if curl -fsSL https://dot.net/v1/dotnet-install.sh -o "${TMPDIR:-/tmp}/dotnet-install.sh" >> "$LOG" 2>&1 \
    && bash "${TMPDIR:-/tmp}/dotnet-install.sh" "${src[@]}" --install-dir "$HOME/.dotnet" >> "$LOG" 2>&1; then
    persist "export DOTNET_ROOT=\"$HOME/.dotnet\""
    persist "export PATH=\"$HOME/.dotnet:\$PATH\""
  fi
fi

if ! sdk_ok; then
  echo "session-start: could not install the .NET SDK that global.json pins (log: $LOG)."
  echo "Ubuntu's dotnet-sdk-10.0 package may be older than the pin, or the apt mirror unreachable."
  echo "Fix: pin global.json to the apt version, or add dot.net and builds.dotnet.microsoft.com to the environment's allowed hosts."
  exit 0
fi

# Before M0 there is nothing to restore.
if [ ! -f Inu.slnx ]; then
  echo "session-start: .NET SDK $(dotnet --version) ready; no Inu.slnx yet (M0 creates it)."
  exit 0
fi

if dotnet restore Inu.slnx >> "$LOG" 2>&1; then
  echo "session-start: .NET SDK $(dotnet --version) ready; packages restored."
else
  echo "session-start: dotnet restore failed (log: $LOG). Run it yourself to see why before building."
fi
exit 0
