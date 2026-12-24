#!/usr/bin/env bash
# Assemble a separate playtest from the user's local copy of lazer. Never write into the source.
set -euo pipefail

fail() { printf '%s\n' "$*" >&2; exit 1; }
root=$(cd "$(dirname "$0")" && pwd -P)
rid=$(cat "$root/platform.txt")
base=${1:-}
case "$rid" in
    linux-x64)
        target="$root/InputAudio-linux"
        ;;
    osx-x64|osx-arm64)
        base=${base:-/Applications/osu!.app}
        target="$root/InputAudio.app"
        ;;
    *) fail "Unknown platform." ;;
esac
[[ ! -e "$target" && ! -L "$target" ]] || fail "The playtest folder already exists. Extract a fresh copy."
[[ -d "$base" ]] || fail "Pass the installed osu!.app or the extracted AppImage folder. See Readme.txt."
base=$(cd "$base" && pwd -P)
if [[ -f "$base/Contents/MacOS/osu!.deps.json" ]]; then
    base="$base/Contents/MacOS"
elif [[ ! -f "$base/osu!.deps.json" ]]; then
    manifest=$(find "$base" -type f -name 'osu!.deps.json' -print)
    [[ -f "$manifest" ]] || fail "Expected one lazer install inside this directory."
    base=$(dirname "$manifest")
fi
case "$root/" in "$base/"*) fail "Extract outside your lazer installation." ;; esac

for required in "osu!/2026.1223.1-lazer" "runtimepack.Microsoft.NETCore.App.Runtime.$rid/10.0.16" \
                ppy.osu.Game.Resources/2026.1222.0 ppy.osu.Framework/2026.1222.0; do
    grep -Fq "\"$required\"" "$base/osu!.deps.json" || fail "Use lazer 2026.1223.1 for $rid."
done

# Preflight the entire list before creating the new app.
while IFS= read -r name; do
    [[ "$name" =~ ^([A-Za-z0-9-]+/)?[A-Za-z0-9_-][A-Za-z0-9._-]*\.(dll|dylib|so(\.[0-9]+)*)$ ]] ||
        fail "Invalid dependency name."
    [[ -f "$base/$name" && ! -e "$root/client/$name" ]] || fail "Missing or conflicting library $name."
done < "$root/dependencies.txt"

work=$(mktemp -d "$root/.prepare.XXXXXXXX")
if [[ "$rid" == linux-x64 ]]; then
    output="$work/InputAudio-linux"
    bin=$output
else
    output="$work/InputAudio.app"
    bin="$output/Contents/MacOS"
fi
mkdir -p "$bin"
cp "$root/client/"* "$bin/"
chmod +x "$bin/InputAudio"
while IFS= read -r name; do
    if [[ "$name" == */* ]]; then mkdir -p "$bin/${name%/*}"; fi
    cp "$base/$name" "$bin/$name"
done < "$root/dependencies.txt"

if [[ "$rid" == osx-* ]]; then
    cat > "$output/Contents/Info.plist" <<'PLIST'
<?xml version="1.0" encoding="UTF-8"?>
<plist version="1.0">
<dict>
    <key>CFBundleIdentifier</key><string>io.github.xxrgo.input-audio</string>
    <key>CFBundleExecutable</key><string>InputAudio</string>
    <key>CFBundleName</key><string>InputAudio</string>
    <key>CFBundlePackageType</key><string>APPL</string>
    <key>NSHighResolutionCapable</key><true/>
</dict>
</plist>
PLIST
    # Local ad-hoc signature for the new bundle. Leave the installed app alone.
    codesign --force --sign - "$output"
    codesign --verify --strict "$output"
fi
mv "$output" "$target"
rmdir "$work"
printf 'Prepared %s\n' "$target"
