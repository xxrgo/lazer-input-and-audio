#!/usr/bin/env bash
# Assemble a separate playtest from the user's local copy of lazer. Never write into the source.
set -euo pipefail

fail() { printf '%s\n' "$*" >&2; exit 1; }
root=$(cd "$(dirname "$0")" && pwd -P)
[[ -d "$root/client" && ! -L "$root/client" && -s "$root/dependencies.txt" && ! -L "$root/dependencies.txt" ]] ||
    fail "Extract the complete archive into a fresh folder."
for marker in framework.ini storage.ini game.ini client.realm osu!.deps.json; do
    [[ ! -e "$root/$marker" && ! -e "$root/client/$marker" ]] || fail "Choose a folder outside the game installation and data."
done
for file in "$root/client/"*; do
    [[ -f "$file" && ! -L "$file" ]] || fail "Expected regular client files."
done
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
case "$root/" in "$base/"*) fail "Extract outside your lazer installation." ;; esac
if [[ -f "$base/Contents/MacOS/osu!.deps.json" ]]; then
    [[ ! -L "$base/Contents" && ! -L "$base/Contents/MacOS" ]] || fail "Use the original app bundle."
    base="$base/Contents/MacOS"
elif [[ ! -f "$base/osu!.deps.json" ]]; then
    manifest=$(find "$base" -type f -name 'osu!.deps.json' -print)
    [[ -f "$manifest" ]] || fail "Expected one lazer install inside this directory."
    base=$(dirname "$manifest")
fi
[[ ! -L "$base/osu!.deps.json" ]] || fail "Use an original game manifest."

for required in "osu!/2026.1223.1-lazer" "runtimepack.Microsoft.NETCore.App.Runtime.$rid/10.0.16" \
                ppy.osu.Game.Resources/2026.1222.0 ppy.osu.Framework/2026.1222.0; do
    grep -Fq "\"$required\"" "$base/osu!.deps.json" || fail "Use lazer 2026.1223.1 for $rid."
done

# Preflight the entire list before creating the new app.
LC_ALL=C awk 'seen[tolower($0)]++ { exit 1 }' "$root/dependencies.txt" || fail "Duplicate library in the manifest."
while IFS= read -r name; do
    [[ "$name" =~ ^([A-Za-z0-9-]+/)?[A-Za-z0-9_-][A-Za-z0-9._-]*\.(dll|dylib|so(\.[0-9]+)*)$ ]] ||
        fail "Invalid dependency name."
    if [[ "$name" == */* && -L "$base/${name%/*}" ]]; then fail "Unexpected link in $name."; fi
    [[ -f "$base/$name" && ! -L "$base/$name" && ! -e "$root/client/$name" ]] ||
        fail "Missing, linked or conflicting library $name."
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
    # The .NET host needs its libraries and manifests beside the executable.
    # macOS treats these as nested code. Sign unsigned copies before the bundle,
    # preserving signatures copied from the installed app.
    for component in "$bin"/* "$bin"/*/*; do
        [[ -f "$component" && "$component" != "$bin/InputAudio" ]] || continue
        if ! codesign --display "$component" 2>/dev/null; then
            codesign --sign - "$component"
        fi
    done
    codesign --force --sign - "$output"
    codesign --verify --deep --strict "$output"
fi
mv "$output" "$target"
rmdir "$work"
printf 'Prepared %s\n' "$target"
