# Input and audio playtest

Close [lazer 2026.1223.1](https://github.com/ppy/osu/releases/tag/2026.1223.1-lazer) and extract the playtest into a new folder outside your game installation. Setup copies libraries and resources from the matching release. The playtest uses your usual maps, skins and settings. Changes to shared settings carry over to your regular client.

## Windows x64

Extract InputAudio-win-x64.zip. Run Prepare.cmd once, then run InputAudio.exe. For a custom install, drag the folder containing osu!.exe onto Prepare.cmd.

## Linux x64

Extract InputAudio-linux-x64.tar.gz. In a terminal, open the extracted InputAudio-linux-x64 folder. If you have the official AppImage, use its extraction option in a fresh directory to get the squashfs-root folder.

```sh
/path/to/osu.AppImage --appimage-extract
bash Prepare.sh ./squashfs-root
./InputAudio-linux/InputAudio
```

You can also pass the folder containing osu!.deps.json directly to Prepare.sh.

## macOS

Use InputAudio-osx-arm64.tar.gz on Apple silicon or InputAudio-osx-x64.tar.gz on Intel. Use the same architecture for your installed game. Extract the archive and open the extracted folder in Terminal.

```sh
bash Prepare.sh '/Applications/osu!.app'
open InputAudio.app
```

Replace the path with your own app location if needed. Setup signs the new bundle locally. This is an unofficial build without Apple notarization.

## Compare

Open Settings → Input and audio. Choose “Input + song clock” or turn on a single change. Use A for stock and B to bring back your choices between plays.

For cursor lag, try “Draw the latest cursor position”. For missed flicks, try “Match taps to cursor position”.

Raw Windows input, MMCSS and WASAPI options require Windows. The other desktop platforms use their normal input and audio backends.
