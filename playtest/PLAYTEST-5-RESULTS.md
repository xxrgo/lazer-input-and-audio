# Playtest 5 compared with Playtest 4

At 8,000 simulated updates per second, the spinner scenes allocated about half as much on the update thread, and circle replay allocated 44% less. Mania chords and holds saved 1.5%. **Update times were mixed.** Some high-rate cases had slower p99s. Four hits that changed grade after saving and replaying on Playtest 4 kept their original grades on Playtest 5.

These checks used Windows x64 Release builds, generated maps, silent samples and a headless renderer. They exclude the physical delay from a tap to sound or pixels.

## Where the allocations went

Each number is **bytes allocated per simulated second on the update thread**. Each cell reads Playtest 4 → Playtest 5. The last column shows the change at the highest simulated rate.

| Scene | 1,000 updates/s | 4,000 updates/s | 8,000 updates/s | Change at 8,000 |
|---|---:|---:|---:|---:|
| Default spinner | 337,260 → 265,908 | 693,504 → 407,248 | 1,175,872 → 602,448 | -48.8% |
| Argon spinner | 323,004 → 252,604 | 658,396 → 371,272 | 1,105,564 → 531,272 | -51.9% |
| Circle replay | 874,258 → 743,008 | 1,376,532 → 919,168 | 2,044,464 → 1,154,048 | -43.6% |
| Dense circles | 794,176 → 760,180 | 795,046 → 752,096 | 778,400 → 744,404 | -4.4% |
| Mania chords and holds | 510,996 → 503,432 | 509,560 → 502,100 | 510,196 → 502,664 | -1.5% |

In the spinner test, one changed pointer position was sent every update. Passing that position through the osu! ruleset input manager went from **80 to 40 bytes per move**. At 8,000 positions/s that saves 320,000 B/s at that stage alone. Event creation before dispatch, OS input, rendering and mixing are outside this figure. Both builds kept every changed position.

Other savings come from reusing unchanged replay actions and ordered lists of active objects, finding the next keysound without sorting every nested object, and skipping repeated formatting of identical spinner speeds and accuracy percentages.

Across four paired runs, all 60 comparisons allocated fewer bytes on Playtest 5. Judgement counts, scores, combo and normal sample starts matched in all 15 cases. These checks do not establish a general FPS increase or a drop in GC pause duration.

## Replay accuracy

With only uncapped gameplay selected, a recorded hit at the exact edge of a top-grade window could round out of that window in the saved file. These are deliberately selected OD5 examples, two hits per ruleset. Each replay was decoded from the score format and played in a fresh ruleset.

| Timing relative to the note | Live grade | Playtest 4 replay | Playtest 5 replay |
|---|---|---|---|
| osu! at −49.5 and +49.5 ms | Great | Ok at ±50 ms | Great at ±49.5 ms |
| Mania at −19.5 and +19.5 ms | Perfect | Great at ±20 ms | Perfect at ±19.5 ms |

The optional replay extension stores signed microsecond remainders. A compatible build reads them when uncapped gameplay or event-time judgement is selected. The integer body is still available to older readers.

Four more tests caught a problem in the first candidate. Taps just **0.0001 ms outside** the top-grade window rounded onto the boundary and received a higher grade in playback. The revised encoder reserves exact whole and half milliseconds for original timestamps on those boundaries. All ten checks now preserve the live grade, including the four edge hits, four just outside and two more 0.0004 ms late in osu! and mania. A separate check covered 20,001 timestamps, including negative lead-in times. Other timestamps can move by up to one microsecond, so exact agreement at every fractional map time is still unproven. No hit window changed. These tests cannot establish how often the issue occurs in normal play.

**Slider replay after switching profiles.** In the first preview, leaving the follow area 0.125 ms after a tick could produce a live miss and a replay hit if independent judgement was enabled before playback. The saved precision flag had been doing two jobs. New local osu! replays store the slider tracking rule separately from timestamp precision. The [profile-switch checks](../osu.Game.Tests/NonVisual/LiveJudgementTest.SliderReplay.cs) exercise both directions, including an in-memory clone and saved score data. Old fractional replays without a tracking marker retain the earlier fallback. Older builds cannot interpret the new marker.

## Tap and hitsound checks

The table shows time from **synthetic enqueue to the first virtual sample request**, in milliseconds. Each pair reads Playtest 4 → Playtest 5. The producer aimed at 16 phases of a nominal update interval. The game still had to receive the tap, apply the correct grade and replay it. Each setting and target rate covers 2,048 measured taps per build, split equally between osu! and mania. The four configurations at two rates give 16,384 paced taps per build.

| Settings, added in order | 240/s median | 240/s p99 | 1,000/s median | 1,000/s p99 |
|---|---:|---:|---:|---:|
| All switches off | 2.369 → 2.380 | 5.619 → 6.646 | 0.629 → 0.622 | 2.182 → 2.046 |
| Event timing and order | 2.347 → 2.331 | 6.252 → 6.160 | 0.645 → 0.629 | 1.976 → 1.961 |
| + Separate judgement | 2.420 → 2.336 | 6.431 → 7.588 | 0.651 → 0.643 | 3.006 → 2.591 |
| + Direct hitsounds | 0.023 → 0.024 | 0.320 → 0.257 | 0.015 → 0.017 | 0.297 → 0.359 |

The worker can request a sound before the score is applied. The score still commits on Update. To keep these distinct, here are the score timings from the same taps.

| Settings, added in order | 240/s median | 240/s p99 | 1,000/s median | 1,000/s p99 |
|---|---:|---:|---:|---:|
| All switches off | 2.382 → 2.388 | 5.625 → 6.662 | 0.633 → 0.628 | 2.195 → 2.050 |
| Event timing and order | 2.367 → 2.343 | 6.257 → 6.168 | 0.650 → 0.634 | 1.988 → 1.965 |
| + Separate judgement | 2.431 → 2.351 | 6.438 → 7.595 | 0.660 → 0.651 | 3.009 → 2.619 |
| + Direct hitsounds | 2.369 → 2.345 | 6.032 → 5.149 | 0.637 → 0.654 | 2.972 → 2.037 |

Actual session update rates ranged from 239.2 to 240.9/s at the 240 target and from 996.9 to 1017.9/s at the 1,000 target. Across the paced cases the slowest sample request was 44.58 ms in Playtest 4 and 33.91 ms in Playtest 5. The slowest score application was 44.60 and 33.92 ms respectively. The results vary with scheduling. The existing direct sound path is present in both builds.

**Separate stall test.** Each build also received 5,120 main taps across 0, 1, 4, 8 and 16 ms requested delays, plus 128 modifier controls. With an 8 ms requested pause on Update, direct hitsounds requested audio before Update resumed on 256/256 taps in Playtest 4 and 256/256 in Playtest 5. With separate judgement alone, the corresponding figures were 0/256 and 0/256. Holding Shift prevented early requests on the control taps. Across both modes, each tested press scored once and requested one sample.

**Pilot failure.** One Playtest 4 mania input was graded Great at +26.1574 ms. The initial harness required Perfect. That requirement was wrong for a tap outside the 19.5 ms window, and the pilot did not record the producer's lateness. We restarted both builds with a shared harness that records wake-up error and checks the grade against the captured time and the object's own windows. All measured taps in the new runs happened to earn the top grade. The timing summaries include slow samples and outliers. In-memory replays had to match all live grades, scores, accuracy and highest combo.

## Song timing

All 200 saved-trace comparisons and 13,000 simulated clock result rows matched exactly between the builds. With the song-clock preset and gap handling, median p99 absolute sync error was 0.143 ms at 240 updates/s and 0.142 ms at 1,000 in the matched simulation. Median p99 clock jitter on the primary archived windows was 0.165 and 0.048 ms. The change to the frame jitter display fixes a numerical issue in the statistics counter. The underlying song timing results stayed the same.

## How to check a hitch

Enable [Record frame timings](../PLAYTEST.md#check-a-hitch-after-playing) and return to the same settings after the play. It retains the three longest CPU frame intervals and the slowest capture-to-score result among the most recent 256 scored inputs. Update can overlap drawing. First mix is a software callback, and swap completion alone cannot tell us when an image appeared. GC pause time covers the entire process over the play. Missing measurements stay unknown.

If the draw thread times out waiting for an update, the report counts that attempt and includes its measured wait in the next completed frame. A pause resets the pending wait so it cannot inflate the first frame after resuming.

**Cost of the frame markers.** With the RC4 Windows package, the median time per simulated frame was 0.6 ns with the markers off and 104.1 ns (0.000104 ms) with them on. Neither loop allocated on the measured thread after warm-up. The [marker test](../osu-framework/osu.Framework.Tests/Latency/TimingHistoryTest.cs) ran in three fresh processes. Each alternated 200 pairs of 1,000-frame batches after 20 warm-up pairs. The numbers are the medians of the three process medians. This isolates the update and submission markers. The test excludes input, mixing and drawing.

## Test method and variability

The comparison used [Playtest 4 source](https://github.com/xxrgo/lazer-input-and-audio/tree/50844a5af5f6e88ce97d6bec19f813000fb0f15f) and the local candidate, compiled in Release on Windows x64 with .NET 10. The headless test process used multithreaded execution with four logical processors reported to .NET. Each build ran first in two of the four pairs. One run overlapped a foreground application starting. It was set aside before review and repeated. The original is retained in the local evidence kit. Tap scenarios rotated settings between processes. The allocation workloads used stock timing and a manual map clock at 1×.

The four paired runs used the first candidate, before the final replay rounding, slider tracking metadata and draw-buffer timeout fixes. The corrected package was checked separately. The paired timing figures therefore describe the first candidate. Neither the paired runs nor the clock checks exercised drawing.

The [gameplay fixture](../osu.Game.Tests/NonVisual/GameplayAllocationTest.cs) counts allocations in 2 seconds of map time, from 2,000 ms inclusive through 4,000 ms exclusive. That is 2,000, 8,000 or 16,000 updates per run. The measured region covers the gameplay subtree and direct input dispatch, including replay processing when active. Prebuilding inputs, rendering and audio mixing are outside it. Wall time includes measurement overhead and preemption. A 1,000/s target gives the loop a 1 ms budget, while the 8,000/s simulation gives it 0.125 ms. An update can take longer than that simulated interval. The following table gives the median of each run's median and p99 in microseconds. Each pair is Playtest 4 → Playtest 5. Compare builds within rows. Rates use different update counts and may experience different JIT warm-up.

| Scene | Simulated updates/s | Median µs | p99 µs | Pairs with lower p99 |
|---|---:|---:|---:|---:|
| Default spinner | 1,000 | 45.525 → 48.700 | 149.950 → 152.000 | 0/4 |
| Default spinner | 4,000 | 20.800 → 19.350 | 90.800 → 51.000 | 3/4 |
| Default spinner | 8,000 | 9.250 → 10.150 | 30.100 → 28.900 | 1/4 |
| Argon spinner | 1,000 | 15.300 → 20.800 | 83.450 → 150.700 | 1/4 |
| Argon spinner | 4,000 | 21.500 → 20.400 | 46.900 → 39.600 | 3/4 |
| Argon spinner | 8,000 | 21.300 → 20.450 | 49.350 → 43.650 | 3/4 |
| Circle replay | 1,000 | 191.725 → 174.950 | 523.150 → 521.300 | 2/4 |
| Circle replay | 4,000 | 179.025 → 170.475 | 395.050 → 522.000 | 1/4 |
| Circle replay | 8,000 | 184.950 → 167.550 | 383.250 → 539.150 | 1/4 |
| Dense circles | 1,000 | 249.500 → 220.550 | 807.650 → 706.800 | 3/4 |
| Dense circles | 4,000 | 197.925 → 184.950 | 430.200 → 499.150 | 1/4 |
| Dense circles | 8,000 | 179.275 → 161.750 | 402.900 → 481.800 | 2/4 |
| Mania chords and holds | 1,000 | 71.650 → 68.650 | 261.450 → 254.200 | 3/4 |
| Mania chords and holds | 4,000 | 61.550 → 58.850 | 176.100 → 186.650 | 2/4 |
| Mania chords and holds | 8,000 | 60.400 → 59.950 | 130.400 → 186.900 | 0/4 |

Playtest 4 had a maximum measured update of 52.766 ms in Dense circles at 8,000 simulated updates/s. The process reported GC pauses in 28 of 60 measured intervals. The largest interval total was 54.551 ms.

Playtest 5 had a maximum measured update of 32.341 ms in Circle replay at 8,000 simulated updates/s. The process reported GC pauses in 4 of 60 measured intervals. The largest interval total was 17.656 ms.

Pauses include work on other threads in the test process. This measurement cannot attribute a particular slow update to garbage collection. Tap percentiles pool the measured samples within each mode and target rate. p99 uses the nearest rank. Session maxima and slower results are retained.

### Follow-up timing checks

Mania’s 8,000/s p99 was higher in all four main pairs, from 130.4 to 186.9 µs in the aggregate. In two additional pairs with .NET tiered compilation disabled the median p99 increased from 221.1 to 241.1 µs, with the direction changing between runs. Two pairs running mania alone also gave higher p99s on the candidate.

To test whether object sorting and keysound lookup caused the difference, an isolated copy of the candidate switched between old and new lookup paths inside a single process. Across six pairs after warm-up, the median p99 moved from 188.6 to 189.7 µs. Allocations were lower with the changes in all six pairs. The larger gap between the full builds remains unexplained. This warrants a real gameplay check before any claim of smoother updates.

### Replay fix verification (RC2)

The corrected Release desktop build completed without warnings. The framework run passed 356 checks. Two wall-clock tests had intermittent failures earlier on both Playtest 4 and the candidate. Their original tolerances remain in place. The selected multithreaded game suite passed 237 checks with one pre-existing pause test skipped. Separate runs passed 100 single-threaded checks, 205 osu! ruleset checks and 352 mania ruleset checks. Counts overlap.

The corrected Windows ZIP passed setup checks using synthetic dependency files. With the exact libraries from that ZIP, the headless tests passed 57 game checks, 57 framework checks, 18 allocation workloads and 24 tap scenarios. Each of the 5,376 measured taps requested one sound. The 32 modifier controls made zero early requests. All eight slider profile cases and ten timing boundary cases passed.

In the separate package run, all 15 gameplay cases matched the earlier judgement counts, scores, combo and normal sample starts. All 15 allocated less than their Playtest 4 medians. At 8,000 simulated updates/s the reductions were 48.8% for Default spinner, 51.9% for Argon spinner, 43.5% for circle replay, 4.0% for dense circles and 1.1% for mania. This single repeat checks the corrected package. It stays separate from the four paired runs above.

Linux and both Mac architectures were cross-built and their dependencies and native architectures checked. Windows bsdtar extracted all 22 files in each of the three archives with matching bytes. Linux setup passed under WSL after Python extraction. This WSL environment’s GNU tar also rejected small control archives with nested paths. Native Mac signing, visible gameplay and physical latency remain unverified.

### Blind test verification (RC3)

The optional [blind test](../PLAYTEST.md#blind-test) compares personal preferences over five pairs. It uses the regular osu! or mania player and keeps the audio device settings fixed. The automated checks cover the order and the handling of votes. They provide no evidence about which setup people actually prefer.

The Release build completed without warnings. The framework passed 356 checks. Selected game runs passed 193 checks in multithreaded mode and 117 in single-threaded mode. They include a regression for a judgement arriving before the replay recorder’s first update. The original latency certifier also passed its checks. The [screen tests](../osu.Game.Tests/NonVisual/BlindTestScreenTest.cs) exercise both rulesets through the full sample duration with a virtual clock. The separate five-round test seeks ahead in each play and verifies the final reveal against the actual assignments.

The exact Windows ZIP libraries passed 56 targeted checks, including three [desktop profile checks](../osu.Game.Tests/NonVisual/LatencyProfilesTest.cs) that exercise all 18 shared switches through save, reload, A/B and blind testing. Those checks simulate Windows, macOS and Linux feature availability on a Windows host. Test counts overlap.

All 18 allocation workloads also passed with the packaged libraries. Judgement counts, score, combo and sample starts matched the earlier run in all 15 gameplay cases. In this single package check, at 8,000 simulated updates per second the reductions against the earlier Playtest 4 medians were 48.8% for Default spinner, 52.0% for Argon spinner, 43.6% for circle replay, 4.4% for dense circles and just 0.1% for mania. Treat the mania difference as negligible.

The four archives kept the same dependency lists as RC2. Windows and Linux setup checks used synthetic dependencies. Linux used Python extraction under WSL. Both macOS builds were cross-compiled. Native Mac signing, real-device input, audible feedback and displayed latency remain unverified. The earlier paired benchmark figures above have not been recalculated for this build.

### Cross-platform timing report (RC4)

The recorder measures the age of an update when the game submits a frame. It leaves the renderer and frame limiter on their Playtest 4 paths. The Release build passed with zero warnings. All 316 framework checks passed, along with 196 selected game checks and 120 single-threaded checks. The test count changed because the renderer experiment and its tests were removed.

The exact Windows package libraries passed 40 framework checks, 56 game checks and 18 allocation workloads. Counts overlap. All 15 gameplay cases matched the earlier judgement counts, scores, combos and sample starts. The original paired comparisons above remain separate from this run.

The Windows, Linux and two macOS archives kept their RC3 dependency lists. Setup passed on Windows and under WSL using synthetic dependencies and Python extraction for Linux. The Mac builds were cross-compiled. Native macOS signing and gameplay on real devices remain unverified.

Thanks to rszyma for the [game](https://github.com/rszyma/osu/tree/bf742cce731b8e428f654c173d521b80946b140b) and [framework](https://github.com/rszyma/osu-framework/tree/d9b7a211682ff97ba50ec509add6bd39167a1f9a) performance experiments that informed this work. The [earlier upstream comparison](https://gist.github.com/xxrgo/f669c250d67b14e2f28860ce3e243bb4) uses a different baseline.
