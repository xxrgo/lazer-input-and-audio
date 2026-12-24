#!/usr/bin/env bash
# Exercise setup against the published libraries, without launching the client.
set -euo pipefail
rid=$1
archive=$2
publish=$3
scratch=$(mktemp -d "$(dirname "$archive")/verify.XXXXXXXX")
tar -xzf "$archive" -C "$scratch"
root="$scratch/InputAudio-$rid"
[[ -x "$root/Prepare.sh" && -x "$root/client/InputAudio" ]]
[[ ! -e "$root/client/osu.Game.Resources.dll" && ! -e "$root/client/libbass.so" && ! -e "$root/client/libbass.dylib" ]]

if [[ "$rid" == linux-x64 ]]; then
    base="$scratch/extracted linux"
    source="$base/usr/bin"
    bin="$root/InputAudio-linux"
else
    base="$scratch/test osu!.app"
    source="$base/Contents/MacOS"
    bin="$root/InputAudio.app/Contents/MacOS"
fi
mkdir -p "$source"
reject() {
    if bash "$root/Prepare.sh" "$base" > "$scratch/check.log" 2>&1; then
        echo "Invalid installation accepted." >&2
        exit 1
    fi
}

# A wrong architecture or missing dependency must leave the destination untouched.
echo '{}' > "$source/osu!.deps.json"
reject
printf '"%s"\n' "osu!/2026.1223.1-lazer" "runtimepack.Microsoft.NETCore.App.Runtime.$rid/10.0.16" \
    ppy.osu.Game.Resources/2026.1222.0 ppy.osu.Framework/2026.1222.0 > "$source/osu!.deps.json"
reject
[[ ! -e "$bin" ]]
while IFS= read -r name; do
    if [[ "$name" == */* ]]; then mkdir -p "$source/${name%/*}"; fi
    ln "$publish/$name" "$source/$name"
done < "$root/dependencies.txt"

bash "$root/Prepare.sh" "$base"
[[ -x "$bin/InputAudio" ]]
cmp "$bin/InputAudio.dll" "$publish/InputAudio.dll"
cmp "$bin/osu.Framework.dll" "$publish/osu.Framework.dll"
cmp "$bin/osu.Game.Resources.dll" "$publish/osu.Game.Resources.dll"
reject
