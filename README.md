# Input and audio playtest

An unofficial fork of [lazer 2026.1223.1](https://github.com/ppy/osu/releases/tag/2026.1223.1-lazer) for Windows x64, Linux x64 and macOS on Intel and Apple silicon. It uses your existing maps, skins and settings.

[Download the Windows ZIP](https://github.com/xxrgo/lazer-input-and-audio/releases/latest/download/InputAudio-win-x64.zip) · [Setup](PLAYTEST.md) · [Feedback and bugs](https://github.com/xxrgo/lazer-input-and-audio/issues/new/choose) · [Review the changes](https://github.com/xxrgo/lazer-input-and-audio/compare/a5b90d20b69ea20dbb64e8d363215fe8166bccd7...master)

For Linux and macOS, check the [release assets](https://github.com/xxrgo/lazer-input-and-audio/releases) for your architecture. Close lazer, extract the archive into a new folder and follow the [setup instructions](PLAYTEST.md) to copy the required libraries from your installed game.

In **Settings → Input and audio**, choose a preset or build your own mix. **A** uses stock timing. **B** restores the changes you picked. **All except…** enables every supported change except exclusive WASAPI, ASIO and uncapped gameplay.

### Why this fork exists

I’ve spent months researching input and audio timing. I built this fork so players can try those ideas on their own setups and help figure out which changes actually make lazer feel more responsive in competitive play.

The [code](https://github.com/xxrgo/lazer-input-and-audio/compare/a5b90d20b69ea20dbb64e8d363215fe8166bccd7...master) and [benchmark methods and results](https://gist.github.com/xxrgo/f669c250d67b14e2f28860ce3e243bb4) are open to scrutiny. If you spot a flaw in a test, get different results or find that stock feels better, [I’d like to hear about it](https://github.com/xxrgo/lazer-input-and-audio/issues/new/choose).

**Release history** · [Playtest 5](#new-in-playtest-5) · [Playtest 4](#new-in-playtest-4) · [Playtest 3](#new-in-playtest-3) · [Playtest 2](#new-in-playtest-2) · [Playtest 5 benchmarks](playtest/PLAYTEST-5-RESULTS.md) · [Playtest 4 benchmarks](https://gist.github.com/xxrgo/f669c250d67b14e2f28860ce3e243bb4)

### New in Playtest 5

[Playtest 5](https://github.com/xxrgo/lazer-input-and-audio/releases/tag/playtest-5) is the last planned feature release. I’ll keep the fork compatible as osu! updates. Thanks to everyone who tested a build, shared feedback or reported a bug.

[Start a blind test](PLAYTEST.md#blind-test) to compare stock timing and your saved mix on a real osu! or osu!mania map. Play the same section twice, vote for the more responsive play or choose no difference. You’ll see the order and your picks after five rounds. Device settings stay fixed.

**18 of the 30 timing switches** are available on Windows, macOS and Linux. They include separate judgement, direct hitsounds and sample preloading. The blind test and frame recorder are available separately on all three platforms.

The new **Input + song clock + hitsounds** preset selects 19 changes on Windows or 13 on macOS and Linux. **All except…** selects 27 on Windows or 17 on macOS and Linux. The original Playtest 4 preset and manual A/B button remain available. Your saved mix is unchanged.

Playtest 5 reduces repeated allocations in cursor movement, spinner and accuracy counters, active object sorting, keysound lookup and replay playback. It also preserves fractional hit timing in uncapped replays and fixes the jitter display at steady frame rates.

To investigate a hitch, turn on [Record frame timings](PLAYTEST.md#check-a-hitch-after-playing). Check the same section after a play. The recorder is optional and leaves frame pacing unchanged. See [measurements and limits](playtest/PLAYTEST-5-RESULTS.md).

### New in Playtest 4

Playtest 4 adds Linux x64 and macOS builds for Intel and Apple silicon. Windows has 30 individual switches. The [setup guide](PLAYTEST.md) covers each platform.

- **Play hitsounds from the judgement thread** lets the judgement thread request eligible keyboard hitsounds as soon as it grades a tap. Enable separate hit judgement and multithreaded mode first.
- **Keep the clock steady across missing timestamps** bridges brief gaps when tracking playback by sample count.
- **Reduce background work during play** skips idle overlays and redundant input and judgement work.
- **Remove the 1,000 FPS limit during play** lets drawing and updates run uncapped during active play with **Frame limiter → Unlimited**. VSync, VRR, other limiters and the normal menu cap stay in place. GPU load and power consumption can increase.
- **Use ASIO on Windows** lets you select your audio interface's ASIO driver, stereo output pair and buffer size.

ASIO and uncapped gameplay are off by default and excluded from presets.

#### Optional ASIO download for Windows x64

**Only ASIO users need this download.** The playtest ZIP does not include BASSASIO. Standard audio works without it.

Install your interface's ASIO driver and [download BASSASIO 1.4.3 from Un4seen](https://www.un4seen.com/bassasio.html). With the game closed, copy `x64/bassasio.dll` from the download into the folder containing `InputAudio.exe`. The DLL at the root of the download is 32-bit.

Open **Settings → Input and audio → Use ASIO on Windows** and select your driver. ASIO can silence other apps. See [ASIO setup and troubleshooting](PLAYTEST.md#optional-asio-output-on-windows) for output pairs and buffer settings.

### New in Playtest 3

[Playtest 3](https://github.com/xxrgo/lazer-input-and-audio/releases/tag/playtest-3) added five switches, bringing the Windows total to 25.

- **Judge hits on a separate thread** processes supported osu! and osu!mania taps even during slow updates.
- **Prioritise gameplay threads on Windows** asks Windows to prioritise the separate input and judgement threads during play.
- **Preload hitsounds** prepares samples as notes appear.
- **Time automatic hitsounds precisely** schedules predictable Autoplay and Cinema sounds within each audio block.
- **Try exclusive audio on Windows** compares shared and exclusive WASAPI output with legacy audio off. This switch stays out of presets because even the comparison can silence other apps.

### New in Playtest 2

[Playtest 2](https://github.com/xxrgo/lazer-input-and-audio/releases/tag/playtest-2) gave each of the 20 original timing options its own checkbox. The **Input + song clock** preset selects 11 of them on Windows.

- **Compare with stock** saves your choices as B when you switch to A. Switch back to B to try the same mix again.
- Windows raw input keeps both mouse button changes when a release and another press arrive in one report.
- The audio panel shows measured values only while it is collecting them.

For missed flicks, try **Match taps to cursor position**. To compare how the cursor looks, try **Draw the latest cursor position** on its own. Keep the map, audio offset and frame cap the same between runs.

### Building from source

With the .NET 10 SDK, run `dotnet build osu.Desktop/osu.Desktop.csproj -c Release`. The [framework](osu-framework/osu.Framework) is included. The [first fork commit](https://github.com/xxrgo/lazer-input-and-audio/commit/a5b90d20b69ea20dbb64e8d363215fe8166bccd7) brings in the unmodified [2026.1222.0 runtime](https://github.com/ppy/osu-framework/tree/5b63f685ccf45aaecb2bbd89d49f702ac2ffe022/osu.Framework). The timing changes start in the next commit.

On Windows, [Pack.ps1](playtest/Pack.ps1) builds the ZIP. The [setup script](playtest/Prepare.cmd) reads the local installation because some [game resources](https://github.com/ppy/osu-resources#licence) have separate distribution terms.

The [Linux and macOS workflow](.github/workflows/playtest.yml) runs manually on the public fork's `master` branch. Leave the draft tag empty to check the builds and read checksums in the run summary. To collect the three archives, save a release draft targeting the same commit, then run the workflow with its tag (for example `playtest-4`). It refuses to replace assets or publish the draft. Check all three jobs before publishing. The workflow uses standard GitHub-hosted runners and stores no Actions artifacts or caches.

<details>
<summary>Original upstream README</summary>

<p align="center">
  <img width="500" alt="osu! logo" src="assets/lazer.png">
</p>

# osu!

[![Build status](https://github.com/ppy/osu/actions/workflows/ci.yml/badge.svg?branch=master&event=push)](https://github.com/ppy/osu/actions/workflows/ci.yml)
[![GitHub release](https://img.shields.io/github/release/ppy/osu.svg)](https://github.com/ppy/osu/releases/latest)
[![CodeFactor](https://www.codefactor.io/repository/github/ppy/osu/badge)](https://www.codefactor.io/repository/github/ppy/osu)
[![dev chat](https://discordapp.com/api/guilds/188630481301012481/widget.png?style=shield)](https://discord.gg/ppy)
[![Crowdin](https://d322cqt584bo4o.cloudfront.net/osu-web/localized.svg)](https://crowdin.com/project/osu-web)

A free-to-win rhythm game. Rhythm is just a *click* away!

This is the future – and final – iteration of the [osu!](https://osu.ppy.sh) game client which marks the beginning of an open era! Currently known by and released under the release codename "*lazer*". As in sharper than cutting-edge.

## Status

This project is under constant development, but we do our best to keep things in a stable state. Players are encouraged to install from a release alongside their stable *osu!* client. This project will continue to evolve until we eventually reach the point where most users prefer it over the previous "osu!stable" release.

A few resources are available as starting points to getting involved and understanding the project:

- Detailed release changelogs are available on the [official osu! site](https://osu.ppy.sh/home/changelog/lazer).
- You can learn more about our approach to [project management](https://github.com/ppy/osu/wiki/Project-management).
- Track our current efforts [towards improving the game](https://github.com/orgs/ppy/projects/7/views/6).

## Running osu!

If you are just looking to give the game a whirl, you can grab the latest release for your platform:

### Latest release:

| [Windows 10+ (x64)](https://github.com/ppy/osu/releases/latest/download/install.exe) | macOS 12+ ([Intel](https://github.com/ppy/osu/releases/latest/download/osu.app.Intel.zip), [Apple Silicon](https://github.com/ppy/osu/releases/latest/download/osu.app.Apple.Silicon.zip)) | [Linux (x64)](https://github.com/ppy/osu/releases/latest/download/osu.AppImage) | [iOS 13.4+](https://osu.ppy.sh/home/testflight) | [Android 7+](https://github.com/ppy/osu/releases/latest/download/sh.ppy.osulazer.apk) |
|--------------------------------------------------------------------------------------|--------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------| ------------- | ------------- | ------------- |

You can also generally download a version for your current device from the [osu! site](https://osu.ppy.sh/home/download).

If your platform is unsupported or not listed above, there is still a chance you can run the release or manually build it by following the instructions below.

**For iOS/iPadOS users**: The iOS testflight link fills up very fast (Apple has a hard limit of 10,000 users). We reset it occasionally. Please do not ask about this. Check back regularly for link resets or follow [peppy](https://twitter.com/ppy) on twitter for announcements. Our goal is to get the game on mobile app stores very soon so we don't have to live with this limitation.

## Developing a custom ruleset

osu! is designed to allow user-created gameplay variations, called "rulesets". Building one of these allows a developer to harness the power of the osu! beatmap library, game engine, and general UX for a new style of gameplay. To get started working on a ruleset, we have some templates available [here](https://github.com/ppy/osu/tree/master/Templates).

You can see some examples of custom rulesets by visiting the [custom ruleset directory](https://github.com/ppy/osu/discussions/13096).

## Developing osu!

### Prerequisites

Please make sure you have the following prerequisites:

- A desktop platform with the correct [.NET SDK](https://dotnet.microsoft.com/download) installed.

When working with the codebase, we recommend using an IDE with intelligent code completion and syntax highlighting, such as the latest version of [Visual Studio](https://visualstudio.microsoft.com/vs/), [JetBrains Rider](https://www.jetbrains.com/rider/), or [Visual Studio Code](https://code.visualstudio.com/) with the [EditorConfig](https://marketplace.visualstudio.com/items?itemName=EditorConfig.EditorConfig) and [C# Dev Kit](https://marketplace.visualstudio.com/items?itemName=ms-dotnettools.csdevkit) plugin installed.

### Downloading the source code

Clone the repository:

```shell
git clone https://github.com/ppy/osu
cd osu
```

To update the source code to the latest commit, run the following command inside the `osu` directory:

```shell
git pull
```

### Building

#### From an IDE

You should load the solution via one of the platform-specific `.slnf` files, rather than the main `.sln`. This will reduce dependencies and hide platforms that you don't care about. Valid `.slnf` files are:

- `osu.Desktop.slnf` (most common)
- `osu.Android.slnf`
- `osu.iOS.slnf`

Run configurations for the recommended IDEs (listed above) are included. You should use the provided Build/Run functionality of your IDE to get things going. When testing or building new components, it's highly encouraged you use the `osu! (Tests)` project/configuration. More information on this is provided [below](#contributing).

To build for mobile platforms, you will likely need to run `sudo dotnet workload restore` if you haven't done so previously. This will install Android/iOS tooling required to complete the build.

#### From CLI

You can also build and run *osu!* from the command-line with a single command:

```shell
dotnet run --project osu.Desktop
```

When running locally to do any kind of performance testing, make sure to add `-c Release` to the build command, as the overhead of running with the default `Debug` configuration can be large (especially when testing with local framework modifications as below).

If the build fails, try to restore NuGet packages with `dotnet restore`.

### Testing with resource/framework modifications

Sometimes it may be necessary to cross-test changes in [osu-resources](https://github.com/ppy/osu-resources) or [osu-framework](https://github.com/ppy/osu-framework). This can be quickly achieved using included commands:

Windows:

```ps
UseLocalFramework.ps1
UseLocalResources.ps1
```

macOS / Linux:

```ps
UseLocalFramework.sh
UseLocalResources.sh
```

Note that these commands assume you have the relevant project(s) checked out in adjacent directories:

```
|- osu            // this repository
|- osu-framework
|- osu-resources
```

### Code analysis

Before committing your code, please run a code formatter. This can be achieved by running `dotnet format` in the command line, or using the `Format code` command in your IDE.

We have adopted some cross-platform, compiler integrated analyzers. They can provide warnings when you are editing, building inside IDE or from command line, as-if they are provided by the compiler itself.

JetBrains ReSharper InspectCode is also used for wider rule sets. You can run it from PowerShell with `.\InspectCode.ps1`. Alternatively, you can install ReSharper or use Rider to get inline support in your IDE of choice.

## Contributing

When it comes to contributing to the project, the two main things you can do to help out are reporting issues and submitting pull requests. Please refer to the [contributing guidelines](CONTRIBUTING.md) to understand how to help in the most effective way possible.

If you wish to help with localisation efforts, head over to [crowdin](https://crowdin.com/project/osu-web).

Our team believes in **human contributions**. Any contribution – be it an issue report or a pull request – which is created by, documented by, or aided by AI/LLM usage will typically be **closed and locked without further discussion**.

## Licence

*osu!*'s code and framework are licensed under the [MIT licence](https://opensource.org/licenses/MIT). Please see [the licence file](LICENCE) for more information. [tl;dr](https://tldrlegal.com/license/mit-license) you can do whatever you want as long as you include the original copyright and license notice in any copy of the software/source.

Please note that this *does not cover* the usage of the "osu!" or "ppy" branding in any software, resources, advertising or promotion, as this is protected by trademark law.

Please also note that game resources are covered by a separate licence. Please see the [ppy/osu-resources](https://github.com/ppy/osu-resources) repository for clarifications.

</details>
