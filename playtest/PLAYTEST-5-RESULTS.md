# Playtest 5 vs 4

Spinners allocated about half as much memory in Playtest 5. One reason is that osu!’s input manager now allocates 40 bytes per cursor move, down from 80. It still handles every move.

| Scene | Build 4 (bytes/s) | Build 5 (bytes/s) | Change |
|---|---:|---:|---:|
| Argon spinner | 1,105,564 | 531,272 | −51.9% |
| Default spinner | 1,175,872 | 602,448 | −48.8% |
| Circle replay | 2,044,464 | 1,154,048 | −43.6% |
| Dense circles | 778,400 | 744,404 | −4.4% |
| Mania chords and holds | 510,196 | 502,664 | −1.5% |

I measured the update thread at 8,000 simulated updates/s. Saving 52% on allocations doesn’t mean 52% more FPS.

In mania, the median update still took about 60 µs, but p99 went from 130 to 187 µs. That slowdown showed up in all four pairs. I haven’t pinned down why.

**Replay fix.** With uncapped gameplay on its own, a tap 49.5 ms late at OD5 could earn a 300 in osu! and replay as a 100 because the file rounded it to 50 ms. Playtest 5 keeps the 300. The same fix covers mania’s 19.5 ms boundary. Hit windows stayed the same.

**Try it blind.** Pick a map in Solo, then open [Settings → Input and audio → Start a blind test](../PLAYTEST.md#blind-test). You’ll play the same section twice per round. After five rounds you can see which setup you picked each time.

<details>
<summary>Test setup, hitsounds and song timing</summary>

I ran the [gameplay tests](../osu.Game.Tests/NonVisual/GameplayAllocationTest.cs) on Windows x64 with a dummy renderer and silent audio. The table shows the median of four runs per build. The paired runs used an early Playtest 5 build. The release ZIP passed a separate check of all 15 gameplay cases, with matching judgement counts, scores, combos and hitsound counts.

With direct hitsounds on, both builds requested sound before Update resumed on all 256 taps in the 8 ms stall test. All 200 saved clock comparisons and 13,000 simulated sync results matched between builds. These tests didn’t measure the time from a physical keypress to hearing a sound.

[Full tables and test notes](https://github.com/xxrgo/lazer-input-and-audio/blob/playtest-5/playtest/PLAYTEST-5-RESULTS.md) · [Stock lazer vs Playtest 4](https://gist.github.com/xxrgo/f669c250d67b14e2f28860ce3e243bb4)

</details>

Thanks to rszyma for the [game](https://github.com/rszyma/osu/tree/bf742cce731b8e428f654c173d521b80946b140b) and [framework](https://github.com/rszyma/osu-framework/tree/d9b7a211682ff97ba50ec509add6bd39167a1f9a) experiments.
