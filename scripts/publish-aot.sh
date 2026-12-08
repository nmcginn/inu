#!/usr/bin/env bash
# NativeAOT builds of `inu` and INU for one runtime identifier, failing on any trim or AOT warning
# (decision 5). Used by `make publish-aot` and by CI on every platform, so it sticks to what Git
# Bash on Windows and the BSD tools on macOS have too.
#
#   scripts/publish-aot.sh <rid>      e.g. linux-x64, win-x64, osx-arm64, osx-x64
set -euo pipefail

rid=${1:?usage: scripts/publish-aot.sh <rid>}
cd "$(dirname "$0")/.."
out=artifacts/publish/$rid

rm -rf "$out"
mkdir -p "$out"
dotnet publish src/Inu.Cli -c Release -r "$rid" -o "$out/cli" 2>&1 | tee "$out/cli.log"
dotnet publish src/Inu.App -c Release -r "$rid" -o "$out/app" 2>&1 | tee "$out/app.log"

# Trim and AOT warnings are already errors (TreatWarningsAsErrors), but ILC can also report
# warnings that don't fail the publish, so the logs are checked too.
if grep -Eiq ': warning [A-Z]+[0-9]+' "$out/cli.log" "$out/app.log"; then
    echo "publish-aot: warnings found (decision 5 says zero):"
    grep -Eih ': warning [A-Z]+[0-9]+' "$out/cli.log" "$out/app.log" | sort -u
    exit 1
fi

echo "publish-aot: zero warnings. Sizes (debug symbols, *.dbg, *.pdb and *.dSYM, excluded):"
for d in cli app; do
    total=0
    while IFS= read -r file; do
        size=$(wc -c < "$file" | tr -d ' ')
        total=$((total + size))
        awk -v f="$file" -v s="$size" 'BEGIN { printf "  %-52s %6.1f MB\n", f, s / 1048576 }'
    done < <(find "$out/$d" -type f ! -name '*.dbg' ! -name '*.pdb' ! -path '*.dSYM/*' | sort)
    awk -v d="$d" -v s="$total" 'BEGIN { printf "  %-52s %6.1f MB\n", d " total", s / 1048576 }'
done
