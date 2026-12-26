// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System.IO;
using System.Linq;
using NUnit.Framework;
using osu.Framework.Input;
using osu.Framework.Latency;
using osu.Game.Beatmaps.ControlPoints;
using osu.Game.Replays;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Objects.Types;
using osu.Game.Rulesets.Osu;
using osu.Game.Rulesets.Osu.Beatmaps;
using osu.Game.Rulesets.Osu.Objects;
using osu.Game.Rulesets.Osu.UI;
using osu.Game.Rulesets.UI;
using osu.Game.Scoring.Legacy;
using osu.Game.Tests.Beatmaps;
using osu.Game.Tests.Beatmaps.Formats;
using osu.Game.Tests.Resources;
using osuTK;
using Key = osuTK.Input.Key;

namespace osu.Game.Tests.NonVisual
{
    public partial class LiveJudgementTest
    {
        [TestCase(false, LatencyMode.UncapGameplay, LatencyMode.UncapGameplay)]
        [TestCase(false, LatencyMode.UncapGameplay, LatencyMode.IndependentJudgement)]
        [TestCase(true, LatencyMode.UncapGameplay, LatencyMode.UncapGameplay)]
        [TestCase(true, LatencyMode.UncapGameplay, LatencyMode.IndependentJudgement)]
        [TestCase(true, LatencyMode.EventTime, LatencyMode.IndependentJudgement)]
        [TestCase(true, LatencyMode.IndependentJudgement, LatencyMode.UncapGameplay)]
        [TestCase(false, LatencyMode.IndependentJudgement, LatencyMode.UncapGameplay)]
        [TestCase(true, LatencyMode.EventTime | LatencyMode.ContinuousInput, LatencyMode.UncapGameplay)]
        public void SliderReplayKeepsTheRecordedTickRule(bool disk, LatencyMode recordingMode, LatencyMode playbackMode)
        {
            var slider = new Slider
            {
                StartTime = 1000,
                Position = new Vector2(100, 150),
                Path = new SliderPath(PathType.LINEAR, [Vector2.Zero, new Vector2(225, 0)])
            };
            var map = new OsuBeatmap
            {
                BeatmapInfo = { Ruleset = new OsuRuleset().RulesetInfo },
                HitObjects = [slider]
            };
            map.ControlPointInfo.Add(0, new TimingControlPoint { BeatLength = 100 });
            loadMap(map);
            AddStep("record using the selected profile", () =>
            {
                detach();
                score.Replay = new Replay();
                restoreMode = LatencyLab.Mode;
                Assert.That(LatencyLab.Select(recordingMode), Is.True);
                var play = clock.LiveTimeline = LatencyLab.BeginPlay();
                if (play.Has(LatencyMode.IndependentJudgement))
                    clock.Judgement = new LiveJudgement.Session(drawable, play);
                manual.CurrentTime = 1000;
            });
            AddUntilStep("at head", () => clock.CurrentTime == 1000);
            AddStep("leave the follow area on the first frame after the tick", () =>
            {
                var input = ((DrawableOsuRuleset)drawable).KeyBindingInputManager;
                ((PassThroughInputManager)input).UseParentInput = false;
                var position = drawable.Playfield.GamefieldToScreenSpace;
                move(position(slider.StackedPosition)).Apply(input.CurrentState, input);
                key(Key.Z).Apply(input.CurrentState, input);
                var tickObject = slider.NestedHitObjects.OfType<SliderTick>().First();
                Assert.That(tickObject.StartTime, Is.EqualTo(1100).Within(0.001));
                for (int i = 1; i <= 99; i++)
                {
                    move(position(slider.StackedPositionAt(i / slider.Duration))).Apply(input.CurrentState, input);
                    manual.CurrentTime = 1000 + i;
                    Child.UpdateSubTree();
                }

                input.Recorder!.RecordFrame(true);
                var play = clock.LiveTimeline!;
                play.Clock.Reset();
                play.Clock.Anchor(tick(0), 1000, 1);
                var departure = new CapturedInput(move(position(new Vector2(20, 350))), InputOrigin.Pen, tick(100.125), 1, null);
                play.Apply(departure, input.CurrentState, input);
                manual.CurrentTime = 1100.125;
                Child.UpdateSubTree();
                bool historical = play.Has(LatencyMode.IndependentJudgement) || play.Has(LatencyMode.ContinuousInput);
                Assert.That(results.Single(r => r.HitObject == tickObject).IsHit, Is.EqualTo(historical));
                key(Key.Z, false).Apply(input.CurrentState, input);
                manual.CurrentTime = slider.EndTime + 100;
            });
            AddUntilStep("slider finished", () => processor.HasCompleted.Value);
            AddStep("change settings before playback", () =>
            {
                clock.EndLiveInput();
                Assert.That(LatencyLab.Select(playbackMode), Is.True);
                Assert.That(score.Replay.Frames.Any(f => f.Time == 1100.125), Is.True);
                if (disk)
                {
                    var ruleset = map.BeatmapInfo.Ruleset;
                    score.ScoreInfo = TestResources.CreateTestScoreInfo(ruleset);
                    using var stream = new MemoryStream();
                    new LegacyScoreEncoder(score, new TestBeatmap(ruleset)).Encode(stream, true);
                    stream.Position = 0;
                    score.Replay = new LegacyScoreDecoderTest.TestLegacyScoreDecoder().Parse(stream).Replay;
                    Assert.That(score.Replay.Frames.Any(f => f.Time == 1100.125), Is.True);
                }
                else
                    score.Replay = score.Replay.DeepClone();

                var expectedRule = recordingMode switch
                {
                    LatencyMode.IndependentJudgement => ReplaySliderTracking.Independent,
                    LatencyMode.EventTime | LatencyMode.ContinuousInput => ReplaySliderTracking.Continuous,
                    _ => ReplaySliderTracking.CurrentFrame
                };
                Assert.That(score.Replay.SliderTracking, Is.EqualTo(expectedRule));
            });
            verifyReplay(playbackMode);
        }
    }
}
