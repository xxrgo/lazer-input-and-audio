"""Build an overlay for the matching installed lazer, never a copy of the whole publish folder."""

import io
import json
import re
import shutil
import sys
import tarfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
HOSTS = {
    "linux-x64": bytes.fromhex("7f454c460201"),
    "osx-x64": bytes.fromhex("cffaedfe07000001"),
    "osx-arm64": bytes.fromhex("cffaedfe0c000001"),
}
CLIENT = (
    "InputAudio", "InputAudio.dll", "InputAudio.deps.json", "InputAudio.runtimeconfig.json",
    "osu.Framework.dll", "osu.Framework.dll.config", "osu.Game.dll", "osu.Game.Tournament.dll",
    "osu.Game.Rulesets.Catch.dll", "osu.Game.Rulesets.Mania.dll",
    "osu.Game.Rulesets.Osu.dll", "osu.Game.Rulesets.Taiko.dll",
)


def package(rid, publish, destination):
    runtime_config = json.loads((publish / "InputAudio.runtimeconfig.json").read_text(encoding="utf-8-sig"))
    if runtime_config["runtimeOptions"]["configProperties"].get("InputAudio.ManualUpdates") is not True:
        raise ValueError("Expected the manually updated playtest profile")
    deps = json.loads((publish / "InputAudio.deps.json").read_text(encoding="utf-8-sig"))
    header = (publish / "InputAudio").read_bytes()[:20]
    if not header.startswith(HOSTS[rid]) or (rid == "linux-x64" and header[18:20] != b"\x3e\x00"):
        raise ValueError(f"Wrong app host for {rid}")
    runtime = f"runtimepack.Microsoft.NETCore.App.Runtime.{rid}/10.0.16"
    if runtime not in deps["libraries"] or "ppy.osu.Game.Resources/2026.1222.0" not in deps["libraries"]:
        raise ValueError("Publish no longer matches the Playtest 4 base release")

    libraries = []
    for path in publish.rglob("*"):
        name = path.relative_to(publish).as_posix()
        if path.is_dir() or name in CLIENT or name == "createdump" or name.endswith(".xml"):
            continue
        if not re.fullmatch(r"(?:[A-Za-z0-9-]+/)?[A-Za-z0-9_-][A-Za-z0-9._-]*\.(dll|dylib|so(?:\.\d+)*)", name):
            raise ValueError(f"Unexpected published file {name}")
        libraries.append(name)
    if "osu.Game.Resources.dll" not in libraries or "System.Private.CoreLib.dll" not in libraries:
        raise ValueError("Missing game resources or runtime dependency")

    # Take the licences from the SDK selected by actions/setup-dotnet.
    sdk = Path(shutil.which("dotnet") or shutil.which("dotnet.exe")).resolve().parent
    notices = {
        "game.txt": ROOT / "LICENCE",
        "framework.txt": ROOT / "osu-framework/LICENCE",
        "Roboto.txt": ROOT / "osu-framework/osu.Framework/Resources/Fonts/Roboto/LICENSE.txt",
        "Credits.txt": ROOT / "playtest/Credits.txt",
        "dotnet.txt": sdk / "LICENSE.txt",
        "ThirdPartyNotices.txt": sdk / "ThirdPartyNotices.txt",
    }
    folder = f"InputAudio-{rid}"
    with tarfile.open(destination / f"{folder}.tar.gz", "x:gz") as archive:
        def add(name, data, executable=False):
            entry = tarfile.TarInfo(f"{folder}/{name}")
            entry.mode = 0o755 if executable else 0o644
            entry.size = len(data)
            archive.addfile(entry, io.BytesIO(data))

        for name in CLIENT:
            add(f"client/{name}", (publish / name).read_bytes(), name == "InputAudio")
        for name, path in notices.items():
            add(f"Licences/{name}", path.read_bytes())
        add("Prepare.sh", (ROOT / "playtest/Prepare.sh").read_bytes(), True)
        add("Readme.txt", (ROOT / "PLAYTEST.md").read_bytes())
        add("platform.txt", (rid + "\n").encode("ascii"))
        add("dependencies.txt", ("\n".join(sorted(libraries)) + "\n").encode("ascii"))


if __name__ == "__main__":
    package(sys.argv[1], Path(sys.argv[2]), Path(sys.argv[3]))
