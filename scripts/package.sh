#!/usr/bin/env bash
# Lays out what scripts/publish-aot.sh built as an install, and archives it (decisions 26 and 72):
#
#   win-x64      INU/INU.exe and its DLLs, INU/bin/inu.exe and e_sqlite3.dll     -> inu-<version>-win-x64.zip
#   osx-*        INU.app, with inu and libe_sqlite3.dylib in Contents/MacOS/bin  -> inu-<version>-osx-*.zip
#   linux-x64    INU/INU and its libraries, INU/bin/inu and libe_sqlite3.so      -> inu-<version>-linux-x64.tar.gz
#
# Unsigned (decision 44); the macOS bundle gets an ad-hoc signature, which needs no certificate.
# Debug symbols stay out. Finishes by checking the packaged `inu` runs and finds its SQLite library,
# and on macOS and Linux that it still does through a symlink, as a PATH install would be.
#
#   scripts/package.sh <rid>
set -euo pipefail

rid=${1:?usage: scripts/package.sh <rid>}
cd "$(dirname "$0")/.."
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props)
published=artifacts/publish/$rid
out=artifacts/package/$rid
name=inu-$version-$rid

if [ ! -x "$published/cli/inu" ] && [ ! -f "$published/cli/inu.exe" ]; then
    echo "package: nothing published for $rid; run scripts/publish-aot.sh $rid first." >&2
    exit 1
fi

rm -rf "$out" "artifacts/package/$name".*
mkdir -p "$out"

# Copies a publish folder's shipped files: everything but debug symbols.
copy_shipped() {
    mkdir -p "$2"
    for file in "$1"/*; do
        case "$(basename "$file")" in
            *.pdb | *.dbg | *.dSYM) continue ;;
        esac
        if [ -f "$file" ]; then
            cp -p "$file" "$2/"
        fi
    done
}

case "$rid" in
    osx-*)
        contents=$out/INU.app/Contents
        copy_shipped "$published/app" "$contents/MacOS"
        # In a bin/ folder because macOS's default file system ignores case, so INU and inu can't
        # share Contents/MacOS (decision 26). Executables belong under Contents/MacOS for signing.
        copy_shipped "$published/cli" "$contents/MacOS/bin"
        # The oldest macOS the binary itself says it runs on, so Finder refuses it with a message
        # on anything older instead of it crashing.
        minimum=$(otool -l "$contents/MacOS/INU" | awk '/LC_BUILD_VERSION/ { found = 1 } found && $1 == "minos" { print $2; exit }')
        sed -e "s/@VERSION@/$version/g" -e "s/@MINIMUM_SYSTEM_VERSION@/$minimum/g" packaging/macos/Info.plist > "$contents/Info.plist"
        plutil -lint "$contents/Info.plist"
        # Inner code first, then the bundle, which seals Info.plist. Apple Silicon runs nothing
        # unsigned; ad hoc is enough for that and needs no identity.
        codesign --force --sign - "$contents/MacOS/bin/"* "$contents/MacOS/"*.dylib
        codesign --force --sign - "$contents/MacOS/INU"
        codesign --force --sign - "$out/INU.app"
        codesign --verify --strict --deep "$out/INU.app"
        # ditto keeps permissions and signatures, which zip from other tools can lose.
        (cd "$out" && ditto -c -k --keepParent INU.app "../$name.zip")
        cli=$contents/MacOS/bin/inu
        ;;
    win-*)
        copy_shipped "$published/app" "$out/INU"
        copy_shipped "$published/cli" "$out/INU/bin"
        (cd "$out" && powershell -NoProfile -Command "Compress-Archive -Path INU -DestinationPath ../$name.zip -Force")
        cli=$out/INU/bin/inu.exe
        ;;
    *)
        copy_shipped "$published/app" "$out/INU"
        copy_shipped "$published/cli" "$out/INU/bin"
        tar -czf "artifacts/package/$name.tar.gz" -C "$out" INU
        cli=$out/INU/bin/inu
        ;;
esac

expected="inu $version"
actual=$("$cli" --version | tr -d '\r')
if [ "$actual" != "$expected" ]; then
    echo "package: the packaged inu says '$actual', expected '$expected'." >&2
    exit 1
fi

# The packaged inu has to find its SQLite library, and on macOS and Linux it must still find it when
# run through a symlink, as a PATH install usually is. A send that fails to connect is still saved,
# so history lists it only if the library loaded (decision 48).
check_history() {
    home=$(mktemp -d)
    HOME=$home XDG_DATA_HOME=$home LOCALAPPDATA=$home "$1" send http://127.0.0.1:9/ > /dev/null 2>&1 || true
    listed=$(HOME=$home XDG_DATA_HOME=$home LOCALAPPDATA=$home "$1" history 2>&1 || true)
    rm -rf "$home"
    case "$listed" in
        *"connectFailed"*"http://127.0.0.1:9/"*) ;;
        *)
            echo "package: $1 didn't save to history; it said: $listed" >&2
            exit 1
            ;;
    esac
}

check_history "$cli"
case "$rid" in
    win-*) ;;
    *)
        link_dir=$(mktemp -d)
        ln -s "$PWD/$cli" "$link_dir/inu"
        actual=$("$link_dir/inu" --version)
        if [ "$actual" != "$expected" ]; then
            echo "package: inu run through a symlink said '$actual', expected '$expected'." >&2
            exit 1
        fi
        check_history "$link_dir/inu"
        rm -rf "$link_dir"
        ;;
esac

echo "package: $(ls artifacts/package/"$name".*) ($expected)"
