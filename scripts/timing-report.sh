#!/usr/bin/env bash
# timing-report.sh <dir> <title>
#
# Turns the measurements tests recorded through Inu.Testing's Timings (one tab-separated file per
# test process in <dir>, decision 93) into a markdown table, worst first against each allowance.
# Appends it to $GITHUB_STEP_SUMMARY when CI sets it, and prints it otherwise. On GitHub Actions each
# measurement over its allowance is also a warning on the run. Never fails: timings are reported,
# not gated. POSIX awk and sort only, so Git Bash on Windows and macOS's BSD tools run it too.
set -euo pipefail

dir="${1:?usage: timing-report.sh <dir> <title>}"
title="${2:?usage: timing-report.sh <dir> <title>}"

shopt -s nullglob
files=("$dir"/timings-*.tsv)
if [ ${#files[@]} -eq 0 ]; then
  echo "timing-report: no measurements in $dir" >&2
  exit 0
fi

# Columns: test, what, measured ms, PLAN ms, allowed ms, detail. Prefix each row with its
# measured/allowed ratio so sort can put the worst first.
rows="$(cat "${files[@]}" | awk -F'\t' 'NF >= 5 && $5 > 0 { printf "%.4f\t%s\n", $3 / $5, $0 }' | sort -t"$(printf '\t')" -k1,1 -n -r)"

table="$(printf '%s\n' "$rows" | awk -F'\t' '
  {
    status = ($1 > 1) ? "**over**" : (($4 > $5) ? "over PLAN" : "✓")
    printf "| %s | %s | %.0f ms | %s ms | %s ms | %s |\n", $2, $3, $4, $5, $6, status
  }')"
over="$(printf '%s\n' "$rows" | awk -F'\t' '$1 > 1' | wc -l | tr -d ' ')"
count="$(printf '%s\n' "$rows" | grep -c . || true)"

report="$(
  printf '## Timings: %s\n\n' "$title"
  printf '%s measurements from the tests, %s over the allowance the tests give a shared CI runner (five times PLAN, decision 80). Reported, not gated (decision 93): a functional failure fails the build, a slow runner does not. "over PLAN" is over the figure INU itself is held to, AOT-compiled on a laptop; a JIT-compiled Debug test on a CI runner usually is.\n\n' "$count" "$over"
  printf '| Test | Measures | Took | PLAN | Allowed | |\n|---|---|---:|---:|---:|---|\n'
  printf '%s\n\n' "$table"
)"

if [ -n "${GITHUB_STEP_SUMMARY:-}" ]; then
  printf '%s\n' "$report" >> "$GITHUB_STEP_SUMMARY"
else
  printf '%s\n' "$report"
fi

if [ "${GITHUB_ACTIONS:-}" = "true" ]; then
  # Workflow commands: one warning per measurement over its allowance, with the detail (a stall's
  # timeline, say) that says where the time went.
  printf '%s\n' "$rows" | awk -F'\t' -v title="$title" '$1 > 1 {
    detail = ($7 != "") ? " " $7 : ""
    printf "::warning title=Slow: %s (%s)::%s took %.0f ms against %s ms allowed (PLAN %s ms).%s\n", $2, title, $3, $4, $6, $5, detail
  }'
fi
