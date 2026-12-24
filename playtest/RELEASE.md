**Windows x64 · Linux x64 · macOS on Intel and Apple silicon**

Unofficial playtest. Requires [lazer 2026.1223.1](https://github.com/ppy/osu/releases/tag/2026.1223.1-lazer) installed.

### Getting started

Close lazer and extract the archive for your platform into a fresh folder outside your game installation. The playtest shares your usual maps, skins and settings. Changes to shared settings carry over to the official client.

- **Windows x64** — Extract `InputAudio-win-x64.zip`, run `Prepare.cmd` once, then start `InputAudio.exe`. For a custom installation, drag the folder containing `osu!.exe` onto `Prepare.cmd`.
- **Linux x64 and macOS** — Choose the archive matching your installed game and follow the [platform setup instructions](https://github.com/xxrgo/lazer-input-and-audio/blob/playtest-4/PLAYTEST.md).

### Optional ASIO download for Windows x64

**Only ASIO users need this download.** The playtest ZIP does not include BASSASIO. Standard audio works without it.

1. Close the game and install your audio interface's ASIO driver if needed.
2. [Download BASSASIO 1.4.3 from Un4seen](https://www.un4seen.com/bassasio.html). Copy `x64/bassasio.dll` from that ZIP directly beside `InputAudio.exe` in the playtest folder. The DLL at the root of the download is 32-bit.
3. Start the game and enable **Settings → Input and audio → Use ASIO on Windows**. Select your driver and the output pair routed to your headphones or speakers. Start with **Driver default** for the buffer.

ASIO can silence other apps and takes priority over exclusive WASAPI. Turn ASIO off to restore your normal output. See [ASIO setup and troubleshooting](https://github.com/xxrgo/lazer-input-and-audio/blob/playtest-4/PLAYTEST.md#optional-asio-output-on-windows).

### Other changes in Playtest 4

- **Play hitsounds from the judgement thread** lets the judgement thread request eligible keyboard hitsounds as soon as it grades a tap. Enable separate hit judgement and multithreaded mode first.
- **Keep the clock steady across missing timestamps** bridges brief gaps in audio timing when tracking playback by sample count.
- **Reduce background work during play** skips idle overlays and avoids rebuilding unchanged input state.
- **Remove the 1,000 FPS limit during play** works with **Frame limiter → Unlimited**. It can increase GPU load and power use. VSync and VRR modes are unchanged.

ASIO and uncapped gameplay are off by default and excluded from presets. In **Settings → Input and audio**, use **A** for stock timing and **B** to restore your choices between plays.

[Lazer vs Playtest 4 benchmarks](https://gist.github.com/xxrgo/3bca596f8c1d41b2babc39c1041f58af) · [Feedback and bugs](https://github.com/xxrgo/lazer-input-and-audio/issues/new/choose)

The benchmarks use synthetic taps, silent samples and simulated audio output. Physical input, display and audible latency depend on your setup. ASIO has been tested with simulated drivers and still needs feedback from players using real interfaces.
