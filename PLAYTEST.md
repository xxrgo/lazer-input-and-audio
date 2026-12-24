# Input and audio playtest

Close [lazer 2026.1223.1](https://github.com/ppy/osu/releases/tag/2026.1223.1-lazer) and extract the playtest into a new folder outside your game installation. Setup copies libraries and resources from the matching release. The playtest uses your usual maps, skins and settings. Changes to shared settings carry over to your regular client.

## Windows x64

Extract InputAudio-win-x64.zip. Run Prepare.cmd once, then run InputAudio.exe. For a custom install, drag the folder containing osu!.exe onto Prepare.cmd.

**Using ASIO?** Follow the [optional ASIO setup](#optional-asio-output-on-windows) below. Standard Windows audio needs no extra download.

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

## Optional ASIO output on Windows

**ASIO requires a compatible driver and a separate BASSASIO download.** The playtest ZIP does not include BASSASIO. ASIO can silence other applications.

1. Close the game and install your audio interface's ASIO driver if needed.
2. [Download BASSASIO 1.4.3 from Un4seen](https://www.un4seen.com/bassasio.html) and check its licence terms. Open the downloaded ZIP and go into the `x64` folder.
3. Copy `x64/bassasio.dll` into the playtest folder so `bassasio.dll` sits directly beside `InputAudio.exe`. The DLL at the root of the downloaded ZIP is 32-bit. No system-wide DLL installation is needed.
4. Start `InputAudio.exe`. In **Settings → Input and audio**, turn on **Use ASIO on Windows**. Select your **ASIO driver** and leave **ASIO buffer** at **Driver default** to start.
5. Choose the **ASIO output pair** routed to your headphones or speakers. The default is 1/2. For an RME Babyface Pro FS, select **ASIO Fireface USB** and match the software playback pair in TotalMix FX. The physical headphone outputs are 3/4, but your headphone mix may already receive playback 1/2.
6. Check the status for the active pair, sample rate, buffer and driver-reported delay. If only one buffer is offered, set it in your interface's control panel and refresh. Smaller buffers can help, but choose a larger one if you hear dropouts.

If the status says `bassasio.dll 1.4.3 unavailable`, close the game, check that you copied the 64-bit DLL directly beside `InputAudio.exe` and reopen the game.

If the driver is missing, refuses the format or disconnects, the game tries your normal audio path. ASIO takes priority over the exclusive WASAPI trial. Use **Refresh ASIO drivers** between plays to retry. Turning off ASIO or switching to stock restores your normal selection.
