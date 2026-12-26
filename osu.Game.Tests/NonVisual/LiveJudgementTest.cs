// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using osu.Framework.Allocation;
using osu.Framework.Audio.Sample;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Input;
using osu.Framework.Input.Bindings;
using osu.Framework.Input.StateChanges;
using osu.Framework.Latency;
using osu.Framework.Testing;
using osu.Framework.Timing;
using osu.Game.Audio;
using osu.Game.Beatmaps;
using osu.Game.Beatmaps.ControlPoints;
using osu.Game.Rulesets.Judgements;
using osu.Game.Rulesets.Mania;
using osu.Game.Rulesets.Mania.Beatmaps;
using osu.Game.Rulesets.Mania.Judgements;
using osu.Game.Rulesets.Mania.Mods;
using osu.Game.Rulesets.Mania.Objects;
using osu.Game.Rulesets.Mania.Objects.Drawables;
using osu.Game.Rulesets.Mania.Replays;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Objects.Types;
using osu.Game.Rulesets.Osu;
using osu.Game.Rulesets.Osu.Beatmaps;
using osu.Game.Rulesets.Osu.Mods;
using osu.Game.Rulesets.Osu.Objects;
using osu.Game.Rulesets.Osu.Replays;
using osu.Game.Rulesets.Osu.UI;
using osu.Game.Rulesets.Scoring;
using osu.Game.Rulesets.UI;
using osu.Game.Scoring;
using osu.Game.Scoring.Legacy;
using osu.Game.Skinning;
using osu.Game.Tests.Beatmaps;
using osu.Game.Tests.Beatmaps.Formats;
using osu.Game.Tests.Resources;
using osu.Game.Tests.Visual;
using osuTK;
using Key = osuTK.Input.Key;

namespace osu.Game.Tests.NonVisual
{
    // NUnit uses a temporary TestRunHeadlessGameHost, dummy renderer and no-sound
    // device. Pause the scene between capture and dispatch, never the worker.
    [HeadlessTest]
    [NonParallelizable]
    public partial class LiveJudgementTest : OsuTestScene
    {
        private DrawableRuleset drawable = null!;
        private FrameStabilityContainer clock = null!;
        private ManualClock manual = null!;
        private IBeatmap beatmap = null!;
        private ScoreProcessor processor = null!;
        private Score score = null!;
        private readonly List<JudgementResult> results = [];
        private int reverts;
        private LatencyMode? restoreMode;
        private readonly ConcurrentQueue<string> playedSamples = new ConcurrentQueue<string>();
        private readonly ConcurrentQueue<int> playbackThreads = new ConcurrentQueue<int>();

        [Resolved]
        private ISkinSource skin { get; set; } = null!;

        private sealed class CountingSkin(ISkin source, ConcurrentQueue<string> starts, ConcurrentQueue<int> threads) : SkinTransformer(source)
        {
            public override ISample GetSample(ISampleInfo sampleInfo) =>
                sampleInfo is HitSampleInfo hit
                    ? new SampleVirtual
                    {
                        OnPlay = _ =>
                        {
                            threads.Enqueue(Environment.CurrentManagedThreadId);
                            starts.Enqueue(hit.Name);
                        }
                    }
                    : new SampleVirtual();
        }

        private static long tick(double ms) => Stopwatch.Frequency + (long)Math.Round(ms * Stopwatch.Frequency / 1000);

        private void loadMap(IBeatmap map, params Mod[] mods)
        {
            AddStep("load generated map", () =>
            {
                beatmap = map;
                results.Clear();
                reverts = 0;
                playedSamples.Clear();
                playbackThreads.Clear();
                Ruleset.Value = map.BeatmapInfo.Ruleset;
                var ruleset = Ruleset.Value.CreateInstance();
                foreach (var obj in map.HitObjects)
                    obj.ApplyDefaults(map.ControlPointInfo, map.Difficulty);

                drawable = ruleset.CreateDrawableRulesetWith(map, mods);
                processor = ruleset.CreateScoreProcessor();
                processor.ApplyBeatmap(map);
                drawable.NewResult += processor.ApplyResult;
                drawable.NewResult += results.Add;
                drawable.RevertResult += processor.RevertResult;
                drawable.RevertResult += _ => reverts++;
                manual = new ManualClock { CurrentTime = 900, Rate = 1, IsRunning = true };
                Child = new Container
                {
                    Clock = new FramedClock(manual),
                    RelativeSizeAxes = Axes.Both,
                    Children = [processor, new SkinProvidingContainer(new CountingSkin(skin, playedSamples, playbackThreads)) { Child = drawable }]
                };
            });
            AddUntilStep("objects active", () => drawable.Playfield.AllHitObjects.Any() && drawable.FrameStableClock.CurrentTime == 900);
            AddStep("attach recording and worker", () =>
            {
                drawable.SetRecordTarget(score = new Score());
                clock = (FrameStabilityContainer)drawable.FrameStableClock;
                var play = clock.LiveTimeline = new GameplayTimeline(LatencyMode.IndependentJudgement, Vector2.Zero, new Vector2(10000));
                clock.Judgement = new LiveJudgement.Session(drawable, play);
            });
        }

        [TearDownSteps]
        public void Cleanup()
        {
            AddStep("detach live session", () =>
            {
                if (clock == null) return;
                detach();
            });
        }

        private void detach()
        {
            clock.EndLiveInput();
            if (restoreMode is { } mode)
            {
                LatencyLab.Select(mode);
                restoreMode = null;
            }
        }

        private void verifyReplay(LatencyMode replayMode = LatencyMode.IndependentJudgement)
        {
            var replay = new List<JudgementResult>();
            var expected = new Dictionary<HitObject, HitResult>();
            (long total, double accuracy, int combo, int peak) liveScore = default;
            (long, double, int, int) currentScore() => (processor.TotalScore.Value, processor.Accuracy.Value, processor.Combo.Value, processor.HighestCombo.Value);
            AddStep("play the recording in a fresh ruleset", () =>
            {
                detach();
                liveScore = currentScore();
                foreach (var result in results)
                    expected.Add(result.HitObject, result.Type);
                var ruleset = Ruleset.Value.CreateInstance();
                drawable = ruleset.CreateDrawableRulesetWith(beatmap);
                processor = ruleset.CreateScoreProcessor();
                processor.ApplyBeatmap(beatmap);
                drawable.NewResult += processor.ApplyResult;
                drawable.NewResult += replay.Add;
                manual = new ManualClock { CurrentTime = 900, Rate = 1, IsRunning = true };
                Child = new Container { RelativeSizeAxes = Axes.Both, Clock = new FramedClock(manual), Children = [processor, drawable] };
                var previous = LatencyLab.Mode;
                try
                {
                    Assert.That(LatencyLab.Select(replayMode), Is.True);
                    drawable.SetReplayScore(score);
                }
                finally
                {
                    LatencyLab.Select(previous);
                }
            });
            AddStep("advance replay", () => manual.CurrentTime = 2000);
            AddUntilStep("replay caught up", () => drawable.FrameStableClock.CurrentTime >= 1800);
            AddStep("same object grades without live judgement", () =>
            {
                Assert.That(((FrameStabilityContainer)drawable.FrameStableClock).IsJudgingLive, Is.False);
                Assert.That(replay, Has.Count.EqualTo(expected.Count));
                Assert.That(replay.Select(r => r.HitObject), Is.Unique);
                foreach (var result in replay)
                    Assert.That(result.Type, Is.EqualTo(expected[result.HitObject]), result.HitObject.ToString());
                Assert.That(currentScore(), Is.EqualTo(liveScore));
                Assert.That(replay.Select(r => r.HitObject), Is.EqualTo(results.Select(r => r.HitObject)));
            });
        }

        private void batch(InputManager input, double rate, params (double ms, IInput input)[] events)
        {
            // This synthetic stream owns the pressed keys across test steps.
            // Don't reconcile them with the empty headless parent each update.
            ((PassThroughInputManager)input).UseParentInput = false;
            var play = clock.LiveTimeline!;
            var session = clock.Judgement!;
            play.Clock.Reset();
            play.Clock.Anchor(tick(0), 1000, rate);
            foreach (var packet in events)
                play.Enqueue(packet.input, packet.input is KeyboardKeyInput ? InputOrigin.Keyboard : InputOrigin.Pen, tick(packet.ms));

            int count = processor.JudgedHits;
            Assert.That(SpinWait.SpinUntil(() => session.Ready, 5000), Is.True, "No independent answer while Update was stopped");
            Assert.That(processor.JudgedHits, Is.EqualTo(count), "Only Update should commit to score");
            foreach (var packet in play.Drain())
                play.Apply(packet, input.CurrentState, input);
        }

        private void connectHost(LatencyMode options = LatencyMode.Stock, TimingHistory? history = null)
        {
            AddStep("connect host to isolated play", () =>
            {
                detach();
                restoreMode = LatencyLab.Mode;
                Assert.That(LatencyLab.Select(LatencyMode.IndependentJudgement | options), Is.True);
                var play = clock.LiveTimeline = LatencyLab.BeginPlay(history);
                // The headless host has no physical window to supply cursor bounds.
                play.SetBounds(Vector2.Zero, Vector2.Zero, new Vector2(10000));
                clock.Judgement = new LiveJudgement.Session(drawable, play);
            });
        }

        [Test]
        public void HostDeliversTheJudgedFlickThroughNormalInputManagers()
        {
            var circle = new HitCircle { StartTime = 1000, Position = new Vector2(230, 150) };
            loadMap(new OsuBeatmap
            {
                BeatmapInfo = { Ruleset = new OsuRuleset().RulesetInfo },
                HitObjects = [circle]
            });
            connectHost();
            AddStep("capture motion and key edges", () =>
            {
                var play = clock.LiveTimeline!;
                play.Clock.Reset();
                play.Clock.Anchor(tick(0), 1000, 1);
                var pos = drawable.Playfield.GamefieldToScreenSpace(circle.StackedPosition);
                play.Enqueue(move(pos), InputOrigin.Pen, tick(0));
                play.Enqueue(key(Key.Z), InputOrigin.Keyboard, tick(0));
                play.Enqueue(move(pos + new Vector2(200)), InputOrigin.Pen, tick(1));
                play.Enqueue(key(Key.Z, false), InputOrigin.Keyboard, tick(2));
                Assert.That(SpinWait.SpinUntil(() => clock.Judgement!.Ready, 5000), Is.True);
                Assert.That(results, Is.Empty);
            });
            AddStep("host dispatched and recorded once", () =>
            {
                Assert.That(clock.Judgement!.Consumed, Is.EqualTo(1));
                Assert.That(results.Single().Type, Is.EqualTo(HitResult.Great));
                Assert.That(results.Single().RawTime, Is.EqualTo(1000));
                // A focus change or a break can give up the reader immediately.
                detach();
                manual.CurrentTime = 1100;
            });
            AddAssert("closing the reader did not undo the hit", () => processor.JudgedHits == 1 && reverts == 0);
            verifyReplay();
        }

        [Test]
        public void RealRewindCanUndoAndRejudge()
        {
            var circle = new HitCircle { StartTime = 1000, Position = new Vector2(250, 190) };
            loadMap(new OsuBeatmap
            {
                BeatmapInfo = { Ruleset = new OsuRuleset().RulesetInfo },
                HitObjects = [circle]
            });

            void tap()
            {
                var input = ((DrawableOsuRuleset)drawable).KeyBindingInputManager;
                var pos = drawable.Playfield.GamefieldToScreenSpace(circle.StackedPosition);
                batch(input, 1, (-1, move(pos)), (0, key(Key.Z)), (2, key(Key.Z, false)));
                manual.CurrentTime = 1100;
            }

            AddStep("hit", tap);
            AddUntilStep("caught up", () => clock.CurrentTime == 1100 && processor.JudgedHits == 1);
            AddStep("rewind across the hit", () => manual.CurrentTime = 900);
            AddUntilStep("reverted exactly once", () => clock.CurrentTime == 900 && processor.JudgedHits == 0 && reverts == 1);
            AddStep("resume", () => manual.CurrentTime = 950);
            AddUntilStep("new forward snapshot", () => clock.CurrentTime == 950 && clock.IsJudgingLive);
            AddStep("hit again", tap);
            AddAssert("one score", () => processor.JudgedHits == 1 && reverts == 1 && clock.Judgement!.Consumed == 2);
        }

        [Test]
        public void ReplacedAnchorRejectsAnObsoleteGrade()
        {
            var circle = new HitCircle { StartTime = 1000, Position = new Vector2(250, 190) };
            loadMap(new OsuBeatmap
            {
                BeatmapInfo = { Ruleset = new OsuRuleset().RulesetInfo },
                HitObjects = [circle]
            });
            AddStep("re-anchor after the worker finishes", () =>
            {
                var play = clock.LiveTimeline!;
                var input = ((DrawableOsuRuleset)drawable).KeyBindingInputManager;
                play.Clock.Reset();
                play.Clock.Anchor(tick(0), 1000, 1);
                play.Enqueue(move(drawable.Playfield.GamefieldToScreenSpace(circle.StackedPosition)), InputOrigin.Pen, tick(0));
                play.Enqueue(key(Key.X), InputOrigin.Keyboard, tick(0));
                Assert.That(SpinWait.SpinUntil(() => clock.Judgement!.Ready, 5000), Is.True);
                play.Clock.Anchor(tick(0), 1075, 1);
                foreach (var packet in play.Drain())
                    play.Apply(packet, input.CurrentState, input);

                Assert.That(clock.Judgement!.Consumed, Is.Zero);
                Assert.That(results.Single().Type, Is.EqualTo(HitResult.Ok));
                Assert.That(results.Single().RawTime, Is.EqualTo(1075));
                manual.CurrentTime = 1100;
            });
            AddAssert("no second application", () => processor.JudgedHits == 1 && reverts == 0);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void CustomJudgementModsKeepTheDrawablePath(bool mania)
        {
            if (mania)
            {
                loadMap(new ManiaBeatmap(new StageDefinition(4))
                {
                    BeatmapInfo = { Ruleset = new ManiaRuleset().RulesetInfo },
                    HitObjects = [new Note { StartTime = 1000 }]
                }, new ManiaModNoRelease());
            }
            else
            {
                loadMap(new OsuBeatmap
                {
                    BeatmapInfo = { Ruleset = new OsuRuleset().RulesetInfo },
                    HitObjects = [new HitCircle { StartTime = 1000, Position = new Vector2(200) }]
                }, new OsuModClassic());
            }

            AddStep("ordinary input still scores", () =>
            {
                Assert.That(clock.IsJudgingLive, Is.False);
                var play = clock.LiveTimeline!;
                play.Clock.Reset();
                play.Clock.Anchor(tick(0), 1000, 1);
                InputManager input = mania ? drawable.ChildrenOfType<ManiaInputManager>().First() : ((DrawableOsuRuleset)drawable).KeyBindingInputManager;
                if (!mania)
                    play.Enqueue(move(drawable.Playfield.GamefieldToScreenSpace(new Vector2(200))), InputOrigin.Pen, tick(0));
                play.Enqueue(key(mania ? Key.D : Key.Z), InputOrigin.Keyboard, tick(0));
                foreach (var packet in play.Drain())
                    play.Apply(packet, input.CurrentState, input);
                Assert.That(clock.Judgement!.Consumed, Is.Zero);
                Assert.That(results.Single().IsHit, Is.True);
                manual.CurrentTime = 1000;
            });
            AddAssert("fallback result survives catch-up", () => reverts == 0 && processor.JudgedHits == 1);
        }

        [Test]
        public void FlickAndNotelock()
        {
            var first = new HitCircle { StartTime = 1000, Position = new Vector2(140, 160) };
            var second = new HitCircle { StartTime = 1060, Position = new Vector2(330, 260) };
            loadMap(new OsuBeatmap
            {
                BeatmapInfo = { Ruleset = new OsuRuleset().RulesetInfo },
                HitObjects = [first, second]
            });

            AddStep("tap blocked circle then flick and hit both", () =>
            {
                var input = ((DrawableOsuRuleset)drawable).KeyBindingInputManager;
                Vector2 a = drawable.Playfield.GamefieldToScreenSpace(first.StackedPosition);
                Vector2 b = drawable.Playfield.GamefieldToScreenSpace(second.StackedPosition);
                batch(input, 1, (-19, move(b)), (-18, key(Key.X)), (-17, key(Key.X, false)),
                    (0, move(a)), (0, key(Key.Z)), (1, move(b)), (2, key(Key.Z, false)),
                    (60, key(Key.X)), (61, move(a)), (62, key(Key.X, false)));
                Assert.That(clock.Judgement!.Consumed, Is.EqualTo(3));
                Assert.That(results.Select(r => r.HitObject), Is.EqualTo(new[] { first, second }));
                Assert.That(results.Select(r => r.Type), Is.All.EqualTo(HitResult.Great));
                Assert.That(results.Select(r => r.RawTime), Is.EqualTo(new double[] { 1000, 1060 }).Within(.001));
                manual.CurrentTime = 1100;
            });

            AddStep("verify single score and replay", () =>
            {
                Assert.That(reverts, Is.Zero);
                Assert.That(processor.JudgedHits, Is.EqualTo(2));
                var frames = score.Replay.Frames.Cast<OsuReplayFrame>().ToArray();
                Assert.That(frames.Any(f => f.Time == 1000 && f.Actions.Contains(OsuAction.LeftButton) && (f.Position - first.StackedPosition).Length < 0.01), Is.True);
                Assert.That(frames.Last().Actions, Is.Empty);
            });
            verifyReplay();
        }

        [TestCase(false)]
        [TestCase(true)]
        public void UnpredictedHitCannotLeaveTheNextCircleLocked(bool beforeDrain)
        {
            var first = new HitCircle { StartTime = 1040, Position = new Vector2(120, 160) };
            var second = new HitCircle { StartTime = 1050, Position = new Vector2(330, 160) };
            var third = new HitCircle { StartTime = 1160, Position = new Vector2(230, 240) };
            loadMap(new OsuBeatmap
            {
                BeatmapInfo = { Ruleset = new OsuRuleset().RulesetInfo },
                HitObjects = [first, second, third]
            });
            AddStep("approach the circles", () => manual.CurrentTime = 1000);
            AddStep("accept a hit outside the captured cursor stream", () =>
            {
                var input = ((DrawableOsuRuleset)drawable).KeyBindingInputManager;
                input.UseParentInput = false;
                var position = drawable.Playfield.GamefieldToScreenSpace;
                // Only the binding path sees this initial cursor update. The worker
                // expects no first hit, and therefore predicts a shake on the second.
                move(position(first.StackedPosition)).Apply(input.CurrentState, input);
                if (beforeDrain)
                {
                    var play = clock.LiveTimeline!;
                    play.Clock.Reset();
                    play.Clock.Anchor(tick(0), 1000, 1);
                    play.Enqueue(move(position(second.StackedPosition)), InputOrigin.Pen, tick(2));
                    play.Enqueue(key(Key.X), InputOrigin.Keyboard, tick(10));
                    play.Enqueue(key(Key.X, false), InputOrigin.Keyboard, tick(11));
                    Assert.That(SpinWait.SpinUntil(() => clock.Judgement!.Ready, 5000), Is.True);
                    // The host services ordinary input handlers before the merged queue.
                    key(Key.Z).Apply(input.CurrentState, input);
                    key(Key.Z, false).Apply(input.CurrentState, input);
                    foreach (var packet in play.Drain())
                        play.Apply(packet, input.CurrentState, input);
                }
                else
                {
                    batch(input, 1, (0, key(Key.Z)), (1, key(Key.Z, false)), (2, move(position(second.StackedPosition))),
                        (10, key(Key.X)), (11, key(Key.X, false)));
                }

                Assert.That(results.Select(r => r.HitObject), Is.EqualTo(new[] { first, second }));
                Assert.That(results.Select(r => r.Type), Is.All.EqualTo(HitResult.Great));
                Assert.That(clock.Judgement!.Consumed, Is.Zero);
                manual.CurrentTime = 1100;
            });
            AddStep("next snapshot resumes independent judgement", () =>
            {
                var input = ((DrawableOsuRuleset)drawable).KeyBindingInputManager;
                var pos = drawable.Playfield.GamefieldToScreenSpace(third.StackedPosition);
                batch(input, 1, (159, move(pos)), (160, key(Key.Z)), (161, key(Key.Z, false)));
                Assert.That(clock.Judgement!.Consumed, Is.EqualTo(1));
                Assert.That(results.Single(r => r.HitObject == third).Type, Is.EqualTo(HitResult.Great));
                manual.CurrentTime = 1200;
            });
            verifyReplay();
        }

        [Test]
        public void ExpectedNotelockMissKeepsTheNextDecision()
        {
            var first = new HitCircle { StartTime = 1000, Position = new Vector2(120, 160) };
            var second = new HitCircle { StartTime = 1040, Position = new Vector2(230, 160) };
            var third = new HitCircle { StartTime = 1080, Position = new Vector2(340, 160) };
            loadMap(new OsuBeatmap
            {
                BeatmapInfo = { Ruleset = new OsuRuleset().RulesetInfo },
                HitObjects = [first, second, third]
            });
            AddStep("second hit forces the first to miss", () =>
            {
                var input = ((DrawableOsuRuleset)drawable).KeyBindingInputManager;
                var position = drawable.Playfield.GamefieldToScreenSpace;
                batch(input, 1, (9, move(position(second.StackedPosition))), (10, key(Key.Z)), (11, key(Key.Z, false)),
                    (49, move(position(third.StackedPosition))), (50, key(Key.X)), (51, key(Key.X, false)));
                Assert.That(results.Single(r => r.HitObject == first).Type, Is.EqualTo(HitResult.Miss));
                Assert.That(clock.Judgement!.Consumed, Is.EqualTo(2));
                manual.CurrentTime = 1150;
            });
            verifyReplay();
        }

        [TestCase(0, false)]
        [TestCase(1, false)]
        [TestCase(0, true)]
        [TestCase(1, true)]
        public void HeldSongClockKeepsTheNextManiaGradeInTheReplay(double nextRate, bool singleBatch)
        {
            var first = new Note { Column = 0, StartTime = 985 };
            var second = new Note { Column = 1, StartTime = 986 };
            loadMap(new ManiaBeatmap(new StageDefinition(4))
            {
                BeatmapInfo = { Ruleset = new ManiaRuleset().RulesetInfo },
                HitObjects = [first, second]
            });
            connectHost(LatencyMode.FrameTimeline | LatencyMode.HoldClockOnGap);
            AddStep("stall between adjacent columns", () =>
            {
                var input = drawable.ChildrenOfType<ManiaInputManager>().First();
                input.UseParentInput = false;
                var play = clock.LiveTimeline!;
                play.Clock.Reset();
                play.Clock.Anchor(tick(0), 1000, 1);
                play.Enqueue(key(Key.D), InputOrigin.Keyboard, tick(9));
                if (!singleBatch)
                {
                    waitForJudgement();
                    foreach (var packet in play.Drain())
                        play.Apply(packet, input.CurrentState, input);
                    clock.Judgement!.Refresh(true);
                }
                play.Clock.Anchor(tick(10), 1000, nextRate);
                play.Enqueue(key(Key.F), InputOrigin.Keyboard, tick(11));
                play.Enqueue(key(Key.F, false), InputOrigin.Keyboard, tick(12));
                play.Enqueue(key(Key.D, false), InputOrigin.Keyboard, tick(13));
                waitForJudgement();
                foreach (var packet in play.Drain())
                    play.Apply(packet, input.CurrentState, input);
                Assert.That(results.Single(r => r.HitObject == first).RawTime, Is.EqualTo(1009));
                Assert.That(results.Single(r => r.HitObject == second).RawTime, Is.EqualTo(1009));
                Assert.That(clock.Judgement!.Consumed, Is.EqualTo(2));
                manual.CurrentTime = 1150;
            });
            verifyReplay();
        }

        [TestCase(false, -1)]
        [TestCase(false, 1)]
        [TestCase(true, -1)]
        [TestCase(true, 1)]
        [TestCase(false, -1, 0.0001)]
        [TestCase(false, 1, 0.0001)]
        [TestCase(false, 1, 0.0004)]
        [TestCase(true, -1, 0.0001)]
        [TestCase(true, 1, 0.0001)]
        [TestCase(true, 1, 0.0004)]
        public void UncappedFrameAtHitWindowEdgeSurvivesReplay(bool mania, int direction, double outside = 0)
        {
            IBeatmap map = mania
                ? new ManiaBeatmap(new StageDefinition(4))
                {
                    BeatmapInfo = { Ruleset = new ManiaRuleset().RulesetInfo },
                    HitObjects = [new Note { StartTime = 1000, Column = 0 }]
                }
                : new OsuBeatmap
                {
                    BeatmapInfo = { Ruleset = new OsuRuleset().RulesetInfo },
                    HitObjects = [new HitCircle { StartTime = 1000, Position = new Vector2(200) }]
                };
            loadMap(map);

            // At OD5 the two outermost top-grade instants round out of the window in the integer body.
            double edge = 1000 + direction * ((mania ? 19.5 : 49.5) + outside);
            AddStep("uncap without event-time judgement", () =>
            {
                detach();
                restoreMode = LatencyLab.Mode;
                Assert.That(LatencyLab.Select(LatencyMode.UncapGameplay), Is.True);
                clock.LiveTimeline = LatencyLab.BeginPlay();
                Assert.That(clock.UsesLiveInputTime, Is.False);
                manual.CurrentTime = edge - 0.125;
            });
            AddUntilStep("frame before the edge", () => clock.CurrentTime == edge - 0.125);
            AddStep("advance one 8 kHz frame", () => manual.CurrentTime = edge);
            AddUntilStep("at the edge", () => clock.CurrentTime == edge);
            AddStep("hit and round-trip through the score file", () =>
            {
                InputManager input = mania ? drawable.ChildrenOfType<ManiaInputManager>().First() : ((DrawableOsuRuleset)drawable).KeyBindingInputManager;
                if (!mania)
                    move(drawable.Playfield.GamefieldToScreenSpace(new Vector2(200))).Apply(input.CurrentState, input);

                var button = mania ? Key.D : Key.Z;
                key(button).Apply(input.CurrentState, input);
                key(button, false).Apply(input.CurrentState, input);
                Assert.That(results.Single().RawTime, Is.EqualTo(edge));
                var expected = outside == 0
                    ? (mania ? HitResult.Perfect : HitResult.Great)
                    : (mania ? HitResult.Great : HitResult.Ok);
                Assert.That(results.Single().Type, Is.EqualTo(expected));

                var ruleset = map.BeatmapInfo.Ruleset;
                score.ScoreInfo = TestResources.CreateTestScoreInfo(ruleset);
                using var stream = new MemoryStream();
                new LegacyScoreEncoder(score, new TestBeatmap(ruleset)).Encode(stream, true);
                using var originalBody = new MemoryStream(stream.ToArray());
                var legacy = new LegacyScoreDecoderTest.TestLegacyScoreDecoder { RestoreInputTime = false }.Parse(originalBody).Replay;
                Assert.That(legacy.Frames.Any(f => f.Time == Math.Round(edge)), Is.True);
                Assert.That(legacy.Frames.Any(f => f.Time == edge), Is.False);
                stream.Position = 0;
                score.Replay = new LegacyScoreDecoderTest.TestLegacyScoreDecoder().Parse(stream).Replay;
                double recorded = score.Replay.Frames.First(f => f is OsuReplayFrame { Actions.Count: > 0 } or ManiaReplayFrame { Actions.Count: > 0 }).Time;
                Assert.That(recorded, Is.EqualTo(edge).Within(outside == 0 ? 0 : 0.001));
            });
            verifyReplay(LatencyMode.UncapGameplay);
        }

        [TestCase(1)]
        [TestCase(1.5)]
        public void RollAndHold(double rate)
        {
            var hold = new HoldNote { Column = 0, StartTime = 1000, Duration = 90 * rate };
            var note = new Note { Column = 1, StartTime = 1000 + 3 * rate };
            loadMap(new ManiaBeatmap(new StageDefinition(4))
            {
                BeatmapInfo = { Ruleset = new ManiaRuleset().RulesetInfo },
                HitObjects = [hold, note]
            });

            AddStep("press and release before the next frame", () =>
            {
                var input = drawable.ChildrenOfType<ManiaInputManager>().First();
                batch(input, rate, (0, key(Key.D)), (3, key(Key.F)), (6, key(Key.F, false)), (90, key(Key.D, false)));
                Assert.That(clock.Judgement!.Consumed, Is.EqualTo(3));
                Assert.That(results.Single(r => r.HitObject == hold.Head).Type, Is.EqualTo(HitResult.Perfect));
                Assert.That(results.Single(r => r.HitObject == hold.Tail).Type, Is.EqualTo(HitResult.Perfect));
                Assert.That(results.Single(r => r.HitObject == hold).RawTime, Is.EqualTo(hold.EndTime).Within(.001));
                Assert.That(results.Single(r => r.HitObject == note).RawTime, Is.EqualTo(1000 + 3 * rate).Within(.001));
                manual.CurrentTime = 1200;
            });

            AddStep("score survived catch-up and replay kept roll", () =>
            {
                Assert.That(reverts, Is.Zero);
                Assert.That(processor.JudgedHits, Is.EqualTo(5));
                Assert.That(results.Select(r => r.HitObject), Is.Unique);
                var parent = (HoldNoteJudgementResult)results.Single(r => r.HitObject == hold);
                Assert.That(parent.RawTime, Is.EqualTo(results.Single(r => r.HitObject == hold.Tail).RawTime));
                Assert.That(parent.DroppedHoldAfter(hold.EndTime - 1), Is.True);
                Assert.That(score.Replay.PreserveInputTime, Is.True);
                var frames = score.Replay.Frames.Cast<ManiaReplayFrame>().ToArray();
                Assert.That(frames.First(f => f.Actions.Count == 2).Time - frames.First(f => f.Actions.Count == 1).Time, Is.EqualTo(3 * rate).Within(.001));
                Assert.That(frames.Last().Actions, Is.Empty);
            });
            verifyReplay();
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ExpiredCircleCannotStealTheNextTap(bool stalled)
        {
            var first = new HitCircle { StartTime = 1000, Position = new Vector2(230, 150) };
            var second = new HitCircle { StartTime = 1250, Position = first.Position };
            loadMap(new OsuBeatmap
            {
                BeatmapInfo = { Ruleset = new OsuRuleset().RulesetInfo },
                HitObjects = [first, second]
            });

            if (!stalled)
            {
                AddStep("let first circle expire", () => manual.CurrentTime = 1240);
                AddUntilStep("one miss", () => processor.JudgedHits == 1);
            }

            AddStep("tap the second circle", () =>
            {
                var input = ((DrawableOsuRuleset)drawable).KeyBindingInputManager;
                Vector2 pos = drawable.Playfield.GamefieldToScreenSpace(second.StackedPosition);
                batch(input, 1, (249, move(pos)), (250, key(Key.Z)), (251, key(Key.Z, false)));
                Assert.That(results.Select(r => r.Type), Is.EqualTo(new[] { HitResult.Miss, HitResult.Great }));
                Assert.That(clock.Judgement!.Consumed, Is.EqualTo(1));
                manual.CurrentTime = 1300;
            });
            AddAssert("no double or reversion", () => processor.JudgedHits == 2 && reverts == 0);
            verifyReplay();
        }

        [TestCase(false)]
        [TestCase(true)]
        public void BrokenHoldCapsRelease(bool stalled)
        {
            var hold = new HoldNote { Column = 0, StartTime = 1000, Duration = 400 };
            loadMap(new ManiaBeatmap(new StageDefinition(4))
            {
                BeatmapInfo = { Ruleset = new ManiaRuleset().RulesetInfo },
                HitObjects = [hold]
            });

            if (!stalled)
            {
                AddStep("start hold", () =>
                {
                    batch(drawable.ChildrenOfType<ManiaInputManager>().First(), 1, (0, key(Key.D)));
                    manual.CurrentTime = 1010;
                });
            }

            AddStep("drop, re-grab and release on time", () =>
            {
                var input = drawable.ChildrenOfType<ManiaInputManager>().First();
                if (stalled)
                    batch(input, 1, (0, key(Key.D)), (20, key(Key.D, false)), (280, key(Key.D)), (400, key(Key.D, false)));
                else
                {
                    Assert.That(clock.Judgement!.Consumed, Is.EqualTo(1));
                    Assert.That(input.CurrentState.Keyboard.Keys.IsPressed(Key.D), Is.True);
                    Assert.That(drawable.ChildrenOfType<DrawableHoldNote>().Single().IsHolding.Value, Is.True);
                    batch(input, 1, (20, key(Key.D, false)), (280, key(Key.D)), (400, key(Key.D, false)));
                }

                Assert.That(results.Single(r => r.HitObject == hold.Body).IsHit, Is.False);
                Assert.That(results.Single(r => r.HitObject == hold.Tail).Type, Is.EqualTo(HitResult.Meh));
                Assert.That(clock.Judgement!.Consumed, Is.EqualTo(3));
                manual.CurrentTime = 1450;
            });
            AddAssert("hold finalised once", () => processor.JudgedHits == 4 && reverts == 0);
            verifyReplay();
        }

        [Test]
        public void RewindingAHoldRestoresOnlyTheStateBeforeTheRelease()
        {
            var hold = new HoldNote { Column = 0, StartTime = 1000, Duration = 90 };
            loadMap(new ManiaBeatmap(new StageDefinition(4))
            {
                BeatmapInfo = { Ruleset = new ManiaRuleset().RulesetInfo },
                HitObjects = [hold]
            });

            AddStep("complete the hold during a stall", () =>
            {
                batch(drawable.ChildrenOfType<ManiaInputManager>().First(), 1, (0, key(Key.D)), (90, key(Key.D, false)));
                manual.CurrentTime = 1100;
            });
            AddUntilStep("hold finalised", () => clock.CurrentTime == 1100 && processor.JudgedHits == 4);
            AddStep("rewind over release", () => manual.CurrentTime = 1040);
            AddUntilStep("only head remains", () => clock.CurrentTime == 1040 && processor.JudgedHits == 1);
            AddStep("check held state and rewind over press", () =>
            {
                var obj = drawable.ChildrenOfType<DrawableHoldNote>().Single();
                Assert.That(obj.IsHolding.Value, Is.True);
                Assert.That(obj.Result.DroppedHoldAfter(hold.StartTime), Is.False);
                manual.CurrentTime = 950;
            });
            AddUntilStep("rewound through press", () => clock.CurrentTime == 950 && processor.JudgedHits == 0);
            AddAssert("released before head", () => !drawable.ChildrenOfType<DrawableHoldNote>().Single().IsHolding.Value && reverts == 4);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void LiveManiaSamplesStartOnceAcrossCatchUp(bool immediate)
        {
            var note = new Note { Column = 0, StartTime = 1000, Samples = [new HitSampleInfo(HitSampleInfo.HIT_CLAP)] };
            var hold = new HoldNote
            {
                Column = 1,
                StartTime = 1010,
                Duration = 90,
                NodeSamples = [[new HitSampleInfo(HitSampleInfo.HIT_WHISTLE)], [new HitSampleInfo(HitSampleInfo.HIT_FINISH)]]
            };
            loadMap(new ManiaBeatmap(new StageDefinition(4))
            {
                BeatmapInfo = { Ruleset = new ManiaRuleset().RulesetInfo },
                HitObjects = [note, hold]
            });
            connectHost(LatencyMode.PreloadSamples | LatencyMode.ScheduleKeysounds | (immediate ? LatencyMode.ImmediateSamples : LatencyMode.Stock));
            AddStep("hit then empty tap, hold and release", () =>
            {
                batch(drawable.ChildrenOfType<ManiaInputManager>().First(), 1, (0, key(Key.D)), (1, key(Key.D, false)),
                    (5, key(Key.D)), (6, key(Key.D, false)), (10, key(Key.F)), (100, key(Key.F, false)));
                Assert.That(playedSamples.Count(s => s == HitSampleInfo.HIT_CLAP), Is.EqualTo(immediate ? 2 : 1));
                Assert.That(playedSamples.Count(s => s == HitSampleInfo.HIT_WHISTLE), Is.EqualTo(1));
                Assert.That(playedSamples.Count(s => s == HitSampleInfo.HIT_FINISH), Is.EqualTo(1));
                manual.CurrentTime = 1200;
            });
            AddStep("only the empty tap may have been queued", () =>
            {
                Assert.That(playedSamples, Is.EquivalentTo(new[]
                {
                    HitSampleInfo.HIT_CLAP, HitSampleInfo.HIT_CLAP, HitSampleInfo.HIT_WHISTLE, HitSampleInfo.HIT_FINISH
                }));
                Assert.That(processor.JudgedHits, Is.EqualTo(5));
                Assert.That(reverts, Is.Zero);
            });
        }

        [Test]
        public void HoldReleaseRespectsABreakAfterCapture()
        {
            var hold = new HoldNote { Column = 0, StartTime = 1000, Duration = 250 };
            loadMap(new ManiaBeatmap(new StageDefinition(4))
            {
                BeatmapInfo = { Ruleset = new ManiaRuleset().RulesetInfo },
                HitObjects = [hold]
            });
            AddStep("start hold", () =>
            {
                batch(drawable.ChildrenOfType<ManiaInputManager>().First(), 1, (0, key(Key.D)));
                manual.CurrentTime = 1020;
            });
            AddStep("change body state after grading the release", () =>
            {
                var input = drawable.ChildrenOfType<ManiaInputManager>().First();
                var play = clock.LiveTimeline!;
                play.Clock.Reset();
                play.Clock.Anchor(tick(0), 1000, 1);
                play.Enqueue(key(Key.D, false), InputOrigin.Keyboard, tick(250));
                Assert.That(SpinWait.SpinUntil(() => clock.Judgement!.Ready, 5000), Is.True);
                drawable.ChildrenOfType<DrawableHoldNote>().Single().Body.MissForcefully();
                foreach (var packet in play.Drain())
                    play.Apply(packet, input.CurrentState, input);
                Assert.That(clock.Judgement!.Consumed, Is.EqualTo(2));
                Assert.That(results.Single(r => r.HitObject == hold.Tail).Type, Is.EqualTo(HitResult.Meh));
                manual.CurrentTime = 1300;
            });
        }

        [TestCase(-55, false)]
        [TestCase(-35, true)]
        [TestCase(-20, true)]
        [TestCase(10, true)]
        public void SliderTailKeepsItsLenience(double releaseOffset, bool hit)
        {
            var slider = new Slider
            {
                StartTime = 1000,
                Position = new Vector2(230, 150),
                Path = new SliderPath(PathType.LINEAR, [Vector2.Zero, new Vector2(25, 0)]),
                NodeSamples = [[], [new HitSampleInfo(HitSampleInfo.HIT_FINISH)]]
            };
            var map = new OsuBeatmap
            {
                BeatmapInfo = { Ruleset = new OsuRuleset().RulesetInfo },
                HitObjects = [slider]
            };
            map.ControlPointInfo.Add(0, new TimingControlPoint { BeatLength = 600 });
            loadMap(map);
            AddStep("press, hold still and release in one batch", () =>
            {
                var input = ((DrawableOsuRuleset)drawable).KeyBindingInputManager;
                Vector2 pos = drawable.Playfield.GamefieldToScreenSpace(slider.StackedPosition);
                batch(input, 1, (-1, move(pos)), (0, key(Key.Z)), (slider.Duration + releaseOffset, key(Key.Z, false)));
                Assert.That(clock.Judgement!.Consumed, Is.EqualTo(1));
                manual.CurrentTime = slider.EndTime + 80;
            });
            AddStep("verify tail and score", () =>
            {
                Assert.That(results.Single(r => r.HitObject == slider.HeadCircle).Type, Is.EqualTo(HitResult.Great));
                Assert.That(results.Single(r => r.HitObject == slider.TailCircle).IsHit, Is.EqualTo(hit));
                Assert.That(playedSamples.Count(s => s == HitSampleInfo.HIT_FINISH), Is.EqualTo(hit ? 1 : 0));
                Assert.That(results.Select(r => r.HitObject), Is.Unique);
                Assert.That(reverts, Is.Zero);
            });
            verifyReplay();
        }

        [TestCase(false)]
        [TestCase(true)]
        public void SliderBallMovesBetweenInputs(bool follow)
        {
            var slider = new Slider
            {
                StartTime = 1000,
                Position = new Vector2(100, 150),
                Path = new SliderPath(PathType.LINEAR, [Vector2.Zero, new Vector2(250, 0)])
            };
            var map = new OsuBeatmap
            {
                BeatmapInfo = { Ruleset = new OsuRuleset().RulesetInfo },
                HitObjects = [slider]
            };
            map.ControlPointInfo.Add(0, new TimingControlPoint { BeatLength = 200 });
            loadMap(map);
            AddStep("hold across a moving tick", () =>
            {
                var input = ((DrawableOsuRuleset)drawable).KeyBindingInputManager;
                var position = drawable.Playfield.GamefieldToScreenSpace;
                var events = new List<(double, IInput)> { (-1, move(position(slider.StackedPosition))), (0, key(Key.Z)) };
                if (follow)
                {
                    for (int i = 1; i <= 10; i++)
                        events.Add((slider.Duration * i / 10, move(position(slider.StackedPositionAt(i / 10d)))));
                }
                events.Add((slider.Duration + 5, key(Key.Z, false)));
                batch(input, 1, events.ToArray());
                manual.CurrentTime = slider.EndTime + 80;
            });
            AddStep("judge only tracked checkpoints", () =>
            {
                var ticks = results.Where(r => r.HitObject is SliderTick).ToList();
                Assert.That(ticks, Is.Not.Empty);
                Assert.That(ticks.All(r => r.IsHit == follow), Is.True);
                Assert.That(results.Single(r => r.HitObject == slider.TailCircle).IsHit, Is.EqualTo(follow));
                Assert.That(results.Select(r => r.HitObject), Is.Unique);
            });
            verifyReplay();
        }

        [TestCase(false)]
        [TestCase(true)]
        public void FinishSliderBeforeNextStroke(bool track)
        {
            var slider = new Slider
            {
                StartTime = 1000,
                Position = new Vector2(100, 150),
                Path = new SliderPath(PathType.LINEAR, [Vector2.Zero, new Vector2(120, 0)])
            };
            var circle = new HitCircle { StartTime = 1170, Position = new Vector2(380, 220) };
            var map = new OsuBeatmap
            {
                BeatmapInfo = { Ruleset = new OsuRuleset().RulesetInfo },
                Difficulty = { SliderMultiplier = 1, SliderTickRate = 1 },
                HitObjects = [slider, circle]
            };
            map.ControlPointInfo.Add(0, new TimingControlPoint { BeatLength = 100 });
            loadMap(map);
            AddStep("slider and next circle in one batch", () =>
            {
                var input = ((DrawableOsuRuleset)drawable).KeyBindingInputManager;
                var position = drawable.Playfield.GamefieldToScreenSpace;
                var path = new List<(double, IInput)> { (-1, move(position(slider.StackedPosition))), (0, key(Key.Z)) };
                if (track)
                {
                    for (int i = 1; i <= 6; i++)
                        path.Add((20 * i, move(position(slider.StackedPositionAt(i / 6d)))));
                }
                path.AddRange([(125, key(Key.Z, false)), (161, move(position(circle.StackedPosition))), (170, key(Key.X)), (171, key(Key.X, false))]);
                batch(input, 1, path.ToArray());
                manual.CurrentTime = 1300;
            });
            AddAssert("every component judged", () => results.Count == 5);
            verifyReplay();
        }

        [TestCase(false)]
        [TestCase(true)]
        public void NextColumnNoteAfterHold(bool hitHead)
        {
            var hold = new HoldNote { Column = 0, StartTime = 1000, Duration = 200 };
            var note = new Note { Column = 0, StartTime = 1203 };
            loadMap(new ManiaBeatmap(new StageDefinition(4))
            {
                BeatmapInfo = { Ruleset = new ManiaRuleset().RulesetInfo },
                HitObjects = [hold, note]
            });
            AddStep("roll into the next note in the same column", () =>
            {
                var input = drawable.ChildrenOfType<ManiaInputManager>().First();
                if (hitHead)
                    batch(input, 1, (0, key(Key.D)), (200, key(Key.D, false)), (203, key(Key.D)), (208, key(Key.D, false)));
                else
                    batch(input, 1, (203, key(Key.D)), (208, key(Key.D, false)));
                manual.CurrentTime = 1500;
            });
            AddStep("prior hold finished before note", () =>
            {
                Assert.That(results.Single(r => r.HitObject == note).Type, Is.EqualTo(HitResult.Perfect));
                Assert.That(results.Single(r => r.HitObject == hold.Head).IsHit, Is.EqualTo(hitHead));
            });
            verifyReplay();
        }

        [Test]
        public void OverdueShortSliderWaitsForAMissedHead()
        {
            var slider = new Slider
            {
                StartTime = 1000,
                Position = new Vector2(100, 150),
                Path = new SliderPath(PathType.LINEAR, [Vector2.Zero, new Vector2(30, 0)]),
                SliderVelocityMultiplier = 10
            };
            var circle = new HitCircle { StartTime = 1250, Position = new Vector2(320, 200) };
            var map = new OsuBeatmap
            {
                BeatmapInfo = { Ruleset = new OsuRuleset().RulesetInfo },
                Difficulty = { SliderMultiplier = 1 },
                HitObjects = [slider, circle]
            };
            map.ControlPointInfo.Add(0, new TimingControlPoint { BeatLength = 250 });
            loadMap(map);
            AddStep("skip slider and hit next circle", () =>
            {
                var input = ((DrawableOsuRuleset)drawable).KeyBindingInputManager;
                var pos = drawable.Playfield.GamefieldToScreenSpace(circle.StackedPosition);
                batch(input, 1, (249, move(pos)), (250, key(Key.Z)), (251, key(Key.Z, false)));
                manual.CurrentTime = 1350;
            });
            AddAssert("automatic slider before next hit", () => results.Count == 4 && results.Last().HitObject == circle);
            verifyReplay();
        }

        [TestCase(30, 0, true)]
        [TestCase(30, 0, false)]
        [TestCase(40, 1, true)]
        [TestCase(80, 10, true)]
        public void ShortSliderKeepsNestedOrderAndEndTime(float length, int repeats, bool hitHead)
        {
            var slider = new Slider
            {
                StartTime = 1000,
                Position = new Vector2(100, 150),
                Path = new SliderPath(PathType.LINEAR, [Vector2.Zero, new Vector2(length, 0)]),
                SliderVelocityMultiplier = 10,
                RepeatCount = repeats
            };
            var map = new OsuBeatmap
            {
                BeatmapInfo = { Ruleset = new OsuRuleset().RulesetInfo },
                Difficulty = { SliderMultiplier = 1, CircleSize = 5 },
                HitObjects = [slider]
            };
            map.ControlPointInfo.Add(0, new TimingControlPoint { BeatLength = 250 });
            loadMap(map);
            AddStep("cross all spans in a single batch", () =>
            {
                var input = ((DrawableOsuRuleset)drawable).KeyBindingInputManager;
                Vector2 pos = drawable.Playfield.GamefieldToScreenSpace(slider.StackedPosition + new Vector2(hitHead ? 10 : 50, 0));
                batch(input, 1, (-11, move(pos)), (-10, key(Key.Z)), (300, key(Key.Z, false)));
                manual.CurrentTime = 1400;
            });
            AddStep("check nested order and final judgement", () =>
            {
                Assert.That(results, Has.Count.EqualTo(3 + repeats));
                Assert.That(results.First().HitObject, Is.SameAs(slider.HeadCircle));
                Assert.That(results.First().IsHit, Is.EqualTo(hitHead));
                Assert.That(results[^2].HitObject, Is.SameAs(slider.TailCircle));
                Assert.That(results.Last().HitObject, Is.SameAs(slider));
                Assert.That(results.Last().TimeAbsolute, Is.EqualTo(slider.EndTime));
                if (hitHead) Assert.That(results.All(r => r.IsHit), Is.True);
            });
            verifyReplay();
        }

        private static MousePositionAbsoluteInput move(Vector2 pos) => new MousePositionAbsoluteInput { Position = pos };
        private static KeyboardKeyInput key(Key key, bool pressed = true) => new KeyboardKeyInput(key, pressed);
    }

    [TestFixture]
    public class LiveJudgementBindingTest
    {
        private sealed class Probe(IEnumerable<IKeyBinding> mappings, IEnumerable<InputKey> pressed, bool mouseDisabled)
            : LiveJudgement<OsuAction>(mappings, pressed, mouseDisabled)
        {
            private readonly HitCircle circle = new HitCircle();

            protected override void Reset()
            {
            }

            protected override Decision Judge(GameplayButton button, OsuAction action)
            {
                Assert.That(action, Is.EqualTo(OsuAction.LeftButton));
                return new Decision(circle, button.Time, button.Pressed ? HitResult.Great : HitResult.Meh);
            }
        }

        [TestCase(true)]
        [TestCase(false)]
        public void RemappedKeysRepeatsAndSecondBinding(bool mouseDisabled)
        {
            LiveJudgement snapshot = new Probe(
            [
                new KeyBinding(InputKey.Q, OsuAction.LeftButton),
                new KeyBinding(InputKey.MouseLeft, OsuAction.LeftButton),
                new KeyBinding(new KeyCombination([InputKey.LShift, InputKey.X]), OsuAction.RightButton)
            ], [InputKey.Q], mouseDisabled);
            GameplayButton[] inputs =
            [
                new(InputKey.Q, true, default, 0, 1),
                new(InputKey.MouseLeft, true, default, 1, 2),
                new(InputKey.Q, false, default, 2, 3),
                new(InputKey.X, true, default, 3, 4),
                new(InputKey.MouseLeft, false, default, 4, 5),
                new(InputKey.Z, true, default, 5, 6),
                new(InputKey.Q, true, default, 6, 7)
            ];
            var answers = new LiveJudgement.Decision?[inputs.Length];
            snapshot.Judge(inputs, answers);
            var accepted = answers.OfType<LiveJudgement.Decision>().ToArray();
            Assert.That(accepted.Select(d => d.Time), Is.EqualTo(new double[] { mouseDisabled ? 2 : 4, 6 }));
            Assert.That(accepted.Select(d => d.Result), Is.EqualTo(new[] { HitResult.Meh, HitResult.Great }));
        }
    }
}
