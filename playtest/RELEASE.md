**Windows x64 · Linux x64 · macOS on Intel and Apple silicon**

Unofficial playtest. Requires [lazer 2026.1223.1](https://github.com/ppy/osu/releases/tag/2026.1223.1-lazer) installed.

Merry Christmas! This is the last planned feature release. I’ll keep the fork compatible as osu! updates. Thanks to everyone who tried a build, shared feedback or helped track down a bug.

### What's new in Playtest 5

- **Blind testing on your own maps.** Select an osu! or osu!mania difficulty in Solo and open **Settings → Input and audio → Start a blind test**. Play the same 15-second section twice, once with stock timing and once with your saved mix. Pick the one that felt more responsive or choose no difference. After five rounds you’ll see the order and your picks. Audio device settings stay fixed. No scores, replays or votes are saved.
- **Updated presets.** **Input + song clock + hitsounds** includes separate judgement, direct hitsounds and preloading. The Playtest 4 mix, normal A/B button and **All except…** preset are still there. Existing settings stay intact.
- **Less memory churn during play.** Cursor movement, spinner speed and accuracy counters, replay playback, active object sorting and keysound lookup do less repeated work. Every changed cursor position still reaches gameplay.
- **Check what happened during a hitch.** Enable **Settings → Input and audio → Diagnostics → Record frame timings**, play osu! or osu!mania, then return to the same section. It shows the three slowest frames and the timing of a scored input. The recorder is off by default and keeps measurements in memory.
- **More consistent replays.** Uncapped plays preserve fractional timestamps at judgement boundaries. New local osu! replays with precise timing also remember how slider ticks were judged when switching profiles. The jitter counter handles steady fractional frame intervals.

At 8,000 simulated updates/s, the update thread allocated about 49–52% less in spinner scenes, 44% less during circle replay and 4% less on dense circles compared with Playtest 4. The change in mania was small and varied across runs. Update times were mixed. Some high-rate cases had slower p99s. See the [measurements and limits](https://github.com/xxrgo/lazer-input-and-audio/blob/playtest-5/playtest/PLAYTEST-5-RESULTS.md) before drawing conclusions about responsiveness.

### Getting started

Close lazer and extract the archive for your platform into a fresh folder outside your game installation. The playtest shares your usual maps, skins, settings and saved login. Changes to shared settings carry over to the official client. Use the official client for online scores.

- **Windows x64** — Extract `InputAudio-win-x64.zip`, run `Prepare.cmd` once, then start `InputAudio.exe`. For a custom installation, drag the folder containing `osu!.exe` onto `Prepare.cmd`.
- **Linux x64 and macOS** — Choose the archive matching your installed game and follow the [platform setup instructions](https://github.com/xxrgo/lazer-input-and-audio/blob/playtest-5/PLAYTEST.md).

### Optional ASIO download for Windows x64

**Only ASIO users need this download.** The playtest ZIP does not include BASSASIO. Standard audio works without it.

1. Close the game and install your audio interface's ASIO driver if needed.
2. [Download BASSASIO 1.4.3 from Un4seen](https://www.un4seen.com/bassasio.html). Copy `x64/bassasio.dll` from that ZIP directly beside `InputAudio.exe` in the playtest folder. The DLL at the root of the download is 32-bit.
3. Start the game and enable **Settings → Input and audio → Use ASIO on Windows**. Select your driver and the output pair routed to your headphones or speakers. Start with **Driver default** for the buffer.

ASIO can silence other apps and takes priority over exclusive WASAPI. Turn ASIO off to restore your normal output. See [ASIO setup and troubleshooting](https://github.com/xxrgo/lazer-input-and-audio/blob/playtest-5/PLAYTEST.md#optional-asio-output-on-windows).

Exclusive WASAPI, ASIO and uncapped gameplay are off by default and excluded from presets. In **Settings → Input and audio**, use **A** for stock timing and **B** to restore your choices between plays.

[Original lazer vs Playtest 4 benchmarks](https://gist.github.com/xxrgo/f669c250d67b14e2f28860ce3e243bb4) · [Feedback and bugs](https://github.com/xxrgo/lazer-input-and-audio/issues/new/choose)

The benchmarks use synthetic taps, silent samples and simulated audio output. Physical input, display and audible latency depend on your setup. ASIO has been tested with simulated drivers and still needs feedback from players using real interfaces.
