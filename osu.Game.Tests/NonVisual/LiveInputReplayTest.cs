// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using System.IO;
using NUnit.Framework;
using osu.Framework.Latency;
using osu.Game.Replays;
using osu.Game.Rulesets.Mania;
using osu.Game.Rulesets.Mania.Replays;
using osu.Game.Rulesets.Osu;
using osu.Game.Rulesets.Osu.Replays;
using osu.Game.Rulesets.UI;
using osu.Game.Scoring;
using osu.Game.Scoring.Legacy;
using osu.Game.Tests.Beatmaps;
using osu.Game.Tests.Beatmaps.Formats;
using osu.Game.Tests.Resources;
using osuTK;

namespace osu.Game.Tests.NonVisual
{
    [TestFixture]
    public class LiveInputReplayTest
    {
        [Test]
        [NonParallelizable]
        public void OnlyUnmarkedFractionalReplaysUseTheLegacyProfileFallback()
        {
            using var clock = new FrameStabilityContainer();
            var saved = LatencyLab.Mode;
            try
            {
                var replay = new Replay { PreserveInputTime = true };
                LatencyLab.Configure(LatencyMode.IndependentJudgement);
                clock.SetReplayTiming(replay);
                Assert.That(clock.ReplayUsesInputTime, Is.True);
                replay.SliderTracking = ReplaySliderTracking.CurrentFrame;
                clock.SetReplayTiming(replay);
                Assert.That(clock.ReplayUsesInputTime, Is.False);

                LatencyLab.Configure(LatencyMode.Stock);
                replay.SliderTracking = ReplaySliderTracking.Continuous;
                clock.SetReplayTiming(replay);
                Assert.That(clock.ReplayUsesContinuousInput, Is.True);
                clock.SetReplayTiming(null);
                Assert.That(clock.ReplayUsesContinuousInput, Is.False);
                replay.SliderTracking = ReplaySliderTracking.Independent;
                replay.PreserveInputTime = false;
                clock.SetReplayTiming(replay);
                Assert.That(clock.ReplayUsesInputTime, Is.False);
            }
            finally
            {
                LatencyLab.Configure(saved);
            }
        }

        [TestCase(true, true, 4.5)]
        [TestCase(false, true, 5)]
        [TestCase(true, false, 5)]
        public void LegacyBodyPreservesTheStockReading(bool record, bool restore, double gap)
        {
            var ruleset = new OsuRuleset().RulesetInfo;
            var score = new Score { ScoreInfo = TestResources.CreateTestScoreInfo(ruleset) };
            score.Replay.PreserveInputTime = record;
            score.Replay.Frames.Add(new OsuReplayFrame(1000.25, new Vector2(30, 40), OsuAction.LeftButton));
            score.Replay.Frames.Add(new OsuReplayFrame(1004.75, new Vector2(130, 40)));
            var beatmap = new TestBeatmap(ruleset);
            using var buffer = new MemoryStream();
            new LegacyScoreEncoder(score, beatmap).Encode(buffer, true);
            buffer.Position = 0;

            var decoder = new LegacyScoreDecoderTest.TestLegacyScoreDecoder { RestoreInputTime = restore };
            var replay = decoder.Parse(buffer).Replay;
            Assert.That(replay.PreserveInputTime, Is.EqualTo(record && restore));
            Assert.That(replay.SliderTracking, Is.Null, "Older recordings do not contain a slider rule.");
            Assert.That(replay.Frames.Count, Is.EqualTo(2));
            Assert.That(replay.Frames[1].Time - replay.Frames[0].Time, Is.EqualTo(gap).Within(.001));
            Assert.That(((OsuReplayFrame)replay.Frames[0]).Actions, Does.Contain(OsuAction.LeftButton));
            Assert.That(((OsuReplayFrame)replay.Frames[0]).Position, Is.EqualTo(new Vector2(30, 40)));
        }

        [Test]
        public void ManiaSubMillisecondPressesAndReleasesSurviveDiskFormat()
        {
            var ruleset = new ManiaRuleset().RulesetInfo;
            var score = new Score { ScoreInfo = TestResources.CreateTestScoreInfo(ruleset) };
            score.Replay.PreserveInputTime = true;
            score.Replay.Frames.Add(new ManiaReplayFrame(1000.125, ManiaAction.Key1));
            score.Replay.Frames.Add(new ManiaReplayFrame(1000.375, ManiaAction.Key1, ManiaAction.Key2));
            score.Replay.Frames.Add(new ManiaReplayFrame(1004.875, ManiaAction.Key2));
            using var stream = new MemoryStream();
            new LegacyScoreEncoder(score, new TestBeatmap(ruleset)).Encode(stream, true);
            stream.Position = 0;
            var decoder = new LegacyScoreDecoderTest.TestLegacyScoreDecoder { RestoreInputTime = true };
            var replay = decoder.Parse(stream).Replay;
            Assert.That(replay.Frames[1].Time - replay.Frames[0].Time, Is.EqualTo(0.25));
            Assert.That(replay.Frames[2].Time - replay.Frames[1].Time, Is.EqualTo(4.5));
            Assert.That(((ManiaReplayFrame)replay.Frames[2]).Actions, Is.EqualTo(new[] { ManiaAction.Key2 }));
        }

        [Test]
        public void QuantisationKeepsBothSidesOfWholeAndHalfMillisecondEdges()
        {
            var source = new Replay { PreserveInputTime = true };
            var body = new Replay();
            // Include negative lead-in times and both directions of round-to-even ties.
            for (int i = -10000; i <= 10000; i++)
            {
                double time = i / 10000d;
                source.Frames.Add(new ManiaReplayFrame(time));
                body.Frames.Add(new ManiaReplayFrame(Math.Round(time)));
            }

            Assert.That(ReplayFractions.Restore(body, ReplayFractions.Encode(source)), Is.True);
            double maxError = 0;
            for (int i = 0; i < body.Frames.Count; i++)
            {
                double time = source.Frames[i].Time;
                double restored = body.Frames[i].Time;
                maxError = Math.Max(maxError, Math.Abs(time - restored));
                double nearestEdge = Math.Round(time * 2) / 2;
                if (Math.Sign(restored - nearestEdge) != Math.Sign(time - nearestEdge))
                    Assert.Fail($"Replaying {time} as {restored} crossed {nearestEdge}.");
            }

            Assert.That(maxError, Is.LessThan(0.001));
        }

        [Test]
        public void BadMetadataNeverPartiallyChangesAReplay()
        {
            var replay = new Replay { Frames = [new OsuReplayFrame(2, Vector2.Zero), new OsuReplayFrame(2, Vector2.Zero)] };
            foreach (var value in new[] { "invalid!", Convert.ToBase64String(new byte[] { 100, 0, 0, 0 }),
                                         Convert.ToBase64String(new byte[] { 10, 0, 255, 127 }), "AAMA" })
            {
                Assert.That(ReplayFractions.Restore(replay, value), Is.False);
                Assert.That(replay.Frames[0].Time, Is.EqualTo(2));
                Assert.That(replay.PreserveInputTime, Is.False);
            }
        }
    }
}
