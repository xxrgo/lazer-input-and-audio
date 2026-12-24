// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System.Diagnostics;
using NUnit.Framework;
using osu.Framework.Latency;
using osu.Game.Audio;
using osu.Game.Replays;
using osu.Game.Rulesets.Replays;

namespace osu.Game.Tests.Audio
{
    [TestFixture]
    public class SampleScheduleTest
    {
        [TestCase(0.5, 10)]
        [TestCase(1, 20)]
        [TestCase(1.5, 30)]
        [TestCase(2, 40)]
        public void RateAndTimeSpentUpdatingAreAccountedForOnce(double rate, double beatmapDelta)
        {
            var block = new OutputBlock(Stopwatch.Frequency, 5, 10, true);
            long now = block.StartTicks + Stopwatch.Frequency / 500;
            double remaining = SampleSchedule.Remaining(beatmapDelta, rate, block.StartTicks, now, block);
            Assert.That(remaining, Is.EqualTo(18).Within(0.001));
        }

        [Test]
        public void NoLeadOnUnmeasuredStaleOrInvalidClocks()
        {
            long now = Stopwatch.Frequency;
            var block = new OutputBlock(now, 5, 10, true);
            Assert.That(SampleSchedule.Remaining(15, 1, now, now, default), Is.Zero);
            Assert.That(SampleSchedule.Remaining(15, 1, now, now, block with { Ready = false }), Is.Zero);
            Assert.That(SampleSchedule.Remaining(15, 1, now, now, block with { StartTicks = 1 }), Is.Zero);
            Assert.That(SampleSchedule.Remaining(15, 0, now, now, block), Is.Zero);
            Assert.That(SampleSchedule.Remaining(15, -1, now, now, block), Is.Zero);
            Assert.That(SampleSchedule.Remaining(0, 1, now, now, block), Is.Zero);
            Assert.That(SampleSchedule.Remaining(100, 1, now, now, block), Is.Zero);
        }

        [Test]
        public void RateChangesCanOnlyReplaceUnmixedSamples()
        {
            long start = Stopwatch.Frequency;
            var block = new OutputBlock(start, 5, 10, true);
            var device = new OutputTimeline(48000, 2);
            var schedule = new SampleSchedule();
            schedule.Set(device, 100, 1, start + Stopwatch.Frequency / 40);
            Assert.That(schedule.Matches(device, 100, 1, block), Is.True);
            Assert.That(schedule.Matches(device, 100, 1.5, block), Is.False);
            var nextBlock = block with { StartTicks = start + Stopwatch.Frequency / 100 };
            Assert.That(schedule.Matches(device, 100, 1.5, nextBlock), Is.True);
            Assert.That(schedule.Matches(new OutputTimeline(48000, 2), 100, 1, nextBlock), Is.False);
        }

        [Test]
        public void JudgementConsumesOnceAndCancellationAllowsRetry()
        {
            var device = new OutputTimeline(48000, 2);
            var schedule = new SampleSchedule();
            schedule.Set(device, 100, 1, 123);
            Assert.That(schedule.Consume(), Is.True);
            Assert.That(schedule.Consume(), Is.False);
            Assert.That(schedule.Pending, Is.False);
            schedule.Set(device, 100, 1, 456);
            Assert.That(schedule.Pending, Is.True);
            Assert.That(schedule.Consume(), Is.True);
        }

        [Test]
        public void RequiresOneExactFrameOfACompleteReplay()
        {
            var replay = new Replay { Frames = { new ReplayFrame(1), new ReplayFrame(2) } };
            Assert.That(SampleSchedule.FindFrame(replay, 1), Is.Zero);
            Assert.That(SampleSchedule.FindFrame(replay, 2), Is.EqualTo(1));
            Assert.That(SampleSchedule.FindFrame(replay, 1.5), Is.EqualTo(-1));
            replay.Frames.Add(new ReplayFrame(2));
            Assert.That(SampleSchedule.FindFrame(replay, 2), Is.EqualTo(-1));
            replay.HasReceivedAllFrames = false;
            Assert.That(SampleSchedule.FindFrame(replay, 1), Is.EqualTo(-1));
        }
    }
}
