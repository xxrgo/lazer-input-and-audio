# Input and audio playtest

Close [lazer 2026.1223.1](https://github.com/ppy/osu/releases/tag/2026.1223.1-lazer) and extract the playtest into a new folder outside your game installation. Setup copies libraries and resources from the matching release. The playtest uses your usual maps, skins and settings. Changes to shared settings carry over to your regular client.

This is an unofficial build. Lazer warns that scores from unofficial builds will not be submitted. Online services can still connect using your saved login. Use the official client for online scores.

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

Open **Settings → Input and audio**. Use **A** for stock timing and **B** to restore your choices between plays. Selecting a preset replaces the current mix. You can also change individual switches.

- **Input + song clock + hitsounds** includes separate judgement, direct hitsounds and sample preloading. It selects 19 changes on Windows and 13 on macOS and Linux. The original **Input + song clock (Playtest 4)** is still available.
- **Input only** includes separate judgement and slider tracking. **Song clock only** includes gap handling on Windows. **Judgement + live hitsounds** focuses on taps and sound requests.
- **All except…** selects 27 changes on Windows and 17 on macOS and Linux. Exclusive WASAPI, ASIO and uncapped gameplay still require individual opt-in. Some options only take effect in specific modes, on supported hardware or with particular inputs.

For cursor lag, try “Draw the latest cursor position”. For missed flicks, try “Match taps to cursor position”.

Raw Windows input, MMCSS and WASAPI options require Windows. The other desktop platforms use their normal input and audio backends.

## Blind test

1. In Solo, select an osu! or osu!mania map with an opening you know. Use the same mods throughout. Turn off Autoplay, Cinema, Autopilot and Relax. For random mods, choose a fixed seed.
2. Choose your mix in **Settings → Input and audio**. You can start on A or B. Hide external performance counters, then choose **Start a blind test**.
3. Play the same passage twice per round. Press **Enter** or click the play button to begin each sample. Each play ends 15 seconds of map time after the first object, or earlier if the map finishes. Interrupting a sample leaves it available to retry.
4. Choose **1** for the first play, **2** for the second or **3** for no difference. Use **Repeat this pair** to hear and play the same two setups again in the same order. Back on the comparison screen discards the session.

Each pair contains stock timing and your saved mix. The order is randomized so each goes first two or three times. Both use the current ASIO, exclusive output and audio period settings because switching devices can reveal the order. Use the manual A/B button to test those options. The in-game FPS counter and frame recording are suspended during the test.

After five votes, the test reveals the order, your picks and the totals. These are personal preferences. They cannot establish a latency improvement or statistical significance. The test restores your original settings and saves no scores, replays or votes. The existing latency certifier remains under Maintenance.

## Check a hitch after playing

In Playtest 5, enable **Settings → Input and audio → Diagnostics → Record frame timings** before playing osu! or osu!mania. Return to that section after leaving the player. The same recorder works with A and B. It starts off and keeps the results in memory.

The three slowest frame intervals show where the time went. Update and rendering can overlap. The input section shows the slowest capture-to-score time among the last 256 scored inputs. A sound request can come before score application. First mix and frame submission describe software events, so your audio device and screen can add more delay.

The recorder shows how old the latest update was when the game submitted the frame. It cannot tell when the monitor displayed it. Missing readings appear as unknown. Recording leaves frame pacing unchanged.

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
