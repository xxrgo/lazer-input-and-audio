// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using osu.Framework;
using osu.Framework.Input.StateChanges;
using osu.Framework.Latency;
using osu.Framework.Platform;
using osu.Game.Audio;
using osu.Game.Rulesets.Mania;
using osu.Game.Rulesets.Mania.Beatmaps;
using osu.Game.Rulesets.Mania.Objects;
using osu.Game.Rulesets.Osu;
using osu.Game.Rulesets.Osu.Beatmaps;
using osu.Game.Rulesets.Osu.Objects;
using osu.Game.Rulesets.Scoring;
using osuTK;
using Key = osuTK.Input.Key;

namespace osu.Game.Tests.NonVisual
{
    public partial class LiveJudgementTest
    {
        [TestCase(false, true)]
        [TestCase(true, true)]
        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(false, true, true)]
        [TestCase(true, true, true)]
        public void DirectHitsoundAcrossStalledUpdate(bool mania, bool direct, bool scroll = false)
        {
            var samples = new[] { new HitSampleInfo(HitSampleInfo.HIT_CLAP), new HitSampleInfo(HitSampleInfo.HIT_WHISTLE) };
            var position = new Vector2(250, 160);
            if (mania)
                loadMap(new ManiaBeatmap(new StageDefinition(4))
                {
                    BeatmapInfo = { Ruleset = new ManiaRuleset().RulesetInfo },
                    HitObjects = [new Note { Column = 0, StartTime = 1000, Samples = samples }]
                });
            else
                loadMap(new OsuBeatmap
                {
                    BeatmapInfo = { Ruleset = new OsuRuleset().RulesetInfo },
                    HitObjects = [new HitCircle { StartTime = 1000, Position = position, Samples = samples }]
                });

            var history = new TimingHistory();
            connectHost((direct ? LatencyMode.DirectHitsounds : LatencyMode.Stock) | (scroll ? LatencyMode.WakeOnInput : LatencyMode.Stock), history);
            AddStep("wait for a worker hit with Update stopped", () =>
            {
                drawable.NewResult += r =>
                {
                    if (r.IsHit) clock.LiveTimeline?.RecordScore();
                };
                int early = direct && FrameworkEnvironment.StartupExecutionMode != ExecutionMode.SingleThread ? 2 : 0;
                var play = clock.LiveTimeline!;
                play.Clock.Reset();
                play.Clock.Anchor(tick(0), 1000, 1);
                if (!mania)
                    play.Enqueue(move(drawable.Playfield.GamefieldToScreenSpace(position)), InputOrigin.Pen, tick(0));
                var button = mania ? Key.D : Key.Z;
                play.Enqueue(key(button), InputOrigin.Keyboard, tick(1));
                waitForJudgement();
                Assert.That(processor.JudgedHits, Is.Zero);
                Assert.That(playedSamples.Count, Is.EqualTo(early));
                Assert.That(playbackThreads.All(t => t != Environment.CurrentManagedThreadId), Is.True);

                // A new packet can require a second evaluation of the same press.
                if (scroll)
                {
                    GameplayTimeline.InputReady.Reset();
                    play.Enqueue(new MouseScrollRelativeInput { Delta = Vector2.UnitY }, InputOrigin.Mouse, tick(2));
                }
                play.Enqueue(key(button, false), InputOrigin.Keyboard, tick(4));
                if (scroll)
                {
                    Assert.That(GameplayTimeline.InputReady.WaitOne(5000), Is.True);
                    Assert.That(clock.Judgement!.Ready, Is.False);
                }
                else
                    waitForJudgement();
                Assert.That(playedSamples.Count, Is.EqualTo(early));
            });
            AddStep("normal dispatch commits exactly once", () =>
            {
                Assert.That(playedSamples, Is.EquivalentTo(samples.Select(s => s.Name)));
                Assert.That(processor.JudgedHits, Is.EqualTo(1));
                Assert.That(results.Single().Type, Is.EqualTo(mania ? HitResult.Perfect : HitResult.Great));
                var hit = history.SlowestHit;
                Assert.That(hit.Captured, Is.EqualTo(tick(1)));
                Assert.That(hit.Judged, Is.InRange(hit.Captured, hit.Scored));
                Assert.That(hit.Dispatched, Is.InRange(hit.Captured, hit.Scored));
                Assert.That(hit.Mixed, Is.Zero, "Virtual samples have no mixer callback.");
                if (!scroll)
                    Assert.That(hit.Judged, Is.LessThanOrEqualTo(hit.Dispatched));
                if (direct && FrameworkEnvironment.StartupExecutionMode != ExecutionMode.SingleThread)
                    Assert.That(hit.Requested, Is.InRange(hit.Captured, hit.Dispatched));
                else
                    Assert.That(hit.Requested, Is.InRange(hit.Dispatched, hit.Scored));
                manual.CurrentTime = 1100;
            });
            verifyReplay();
        }

        [TestCase(true)]
        [TestCase(false)]
        public void AmbiguousPressOrMissCannotStartEarly(bool shortcut)
        {
            var circle = new HitCircle
            {
                StartTime = 1000,
                Position = new Vector2(250, 160),
                Samples = [new HitSampleInfo(HitSampleInfo.HIT_CLAP)]
            };
            loadMap(new OsuBeatmap
            {
                BeatmapInfo = { Ruleset = new OsuRuleset().RulesetInfo },
                HitObjects = [circle]
            });
            connectHost(LatencyMode.DirectHitsounds | LatencyMode.ReduceGameplayWork);
            AddStep("enqueue modified tap or off-target tap", () =>
            {
                var play = clock.LiveTimeline!;
                play.Clock.Reset();
                play.Clock.Anchor(tick(0), 1000, 1);
                var position = shortcut ? circle.Position : Vector2.Zero;
                play.Enqueue(move(drawable.Playfield.GamefieldToScreenSpace(position)), InputOrigin.Pen, tick(0));
                if (shortcut) play.Enqueue(key(Key.ShiftLeft), InputOrigin.Keyboard, tick(1));
                play.Enqueue(key(Key.Z), InputOrigin.Keyboard, tick(2));
                play.Enqueue(key(Key.Z, false), InputOrigin.Keyboard, tick(3));
                if (shortcut) play.Enqueue(key(Key.ShiftLeft, false), InputOrigin.Keyboard, tick(4));
                waitForJudgement();
                Assert.That(playedSamples, Is.Empty);
            });
            AddStep("only an accepted hit plays", () =>
            {
                Assert.That(playedSamples.Count, Is.EqualTo(shortcut ? 1 : 0));
                Assert.That(playbackThreads.All(t => t == Environment.CurrentManagedThreadId), Is.True);
                manual.CurrentTime = 1300;
            });
            AddAssert("one result", () => results.Count == 1 && results[0].IsHit == shortcut);
            verifyReplay();
        }

        [Test]
        public void StalledRollStartsHeadSamplesOnly()
        {
            var note = new Note { Column = 0, StartTime = 1000, Samples = [new HitSampleInfo(HitSampleInfo.HIT_CLAP)] };
            var hold = new HoldNote
            {
                Column = 1,
                StartTime = 1003,
                Duration = 90,
                NodeSamples = [[new HitSampleInfo(HitSampleInfo.HIT_WHISTLE)], [new HitSampleInfo(HitSampleInfo.HIT_FINISH)]]
            };
            loadMap(new ManiaBeatmap(new StageDefinition(4))
            {
                BeatmapInfo = { Ruleset = new ManiaRuleset().RulesetInfo },
                HitObjects = [note, hold]
            });
            connectHost(LatencyMode.DirectHitsounds | LatencyMode.ImmediateSamples | LatencyMode.PreloadSamples |
                        LatencyMode.ScheduleKeysounds | LatencyMode.ReduceGameplayWork);
            AddStep("two hits, an empty key and a hold release in one stall", () =>
            {
                var play = clock.LiveTimeline!;
                play.Clock.Reset();
                play.Clock.Anchor(tick(0), 1000, 1.5);
                play.Enqueue(key(Key.D), InputOrigin.Keyboard, tick(0));
                play.Enqueue(key(Key.F), InputOrigin.Keyboard, tick(2));
                play.Enqueue(key(Key.D, false), InputOrigin.Keyboard, tick(4));
                play.Enqueue(key(Key.D), InputOrigin.Keyboard, tick(6));
                play.Enqueue(key(Key.D, false), InputOrigin.Keyboard, tick(8));
                play.Enqueue(key(Key.F, false), InputOrigin.Keyboard, tick(62));
                waitForJudgement();
                Assert.That(results, Is.Empty);
                if (DirectHitsound.Supported)
                    Assert.That(playedSamples, Is.EqualTo(new[] { HitSampleInfo.HIT_CLAP, HitSampleInfo.HIT_WHISTLE }));
                else
                    Assert.That(playedSamples, Is.Empty);
            });
            AddStep("catch up", () => manual.CurrentTime = 1300);
            AddStep("one voice per layer and one grade per result", () =>
            {
                Assert.That(playedSamples, Is.EquivalentTo(new[]
                {
                    HitSampleInfo.HIT_CLAP, HitSampleInfo.HIT_CLAP, HitSampleInfo.HIT_WHISTLE, HitSampleInfo.HIT_FINISH
                }));
                Assert.That(processor.JudgedHits, Is.EqualTo(5));
                Assert.That(results.Select(r => r.HitObject), Is.Unique);
            });
            verifyReplay();
        }

        private void waitForJudgement()
        {
            Assert.That(SpinWait.SpinUntil(() => clock.Judgement!.Ready, 5000), Is.True);
        }
    }
}
