// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using System.Diagnostics;
using NUnit.Framework;
using osu.Framework.Latency;
using osu.Framework.Timing;

namespace osu.Framework.Tests.Latency
{
    [TestFixture(false)]
    [TestFixture(true)]
    public class ClockGapTest
    {
        private readonly bool smooth;

        public ClockGapTest(bool smooth) => this.smooth = smooth;

        private readonly ManualClock track = new ManualClock();
        private InterpolatingFramedClock clock = null!;
        private OutputTimeline device = null!;
        private double previous;

        private static long ticks(double ms) => (long)Math.Round(ms * Stopwatch.Frequency / 1000);

        [SetUp]
        public void SetUp()
        {
            track.IsRunning = true;
            track.CurrentTime = 0;
            track.Rate = 1;
            previous = 100;
            device = new OutputTimeline(48000, 2);
            clock = new InterpolatingFramedClock(new FramedClock(track))
            {
                OutputMode = LatencyMode.FrameTimeline | LatencyMode.HoldClockOnGap | LatencyMode.ConfirmJumps |
                             (smooth ? LatencyMode.MusicClock : LatencyMode.Stock)
            };
        }

        private double frame(double now, double raw, double? start = null, long transport = 0)
        {
            track.CurrentTime = raw;
            ((FramedClock)clock.Source).ProcessFrame();
            var block = start.HasValue ? new OutputBlock(ticks(start.Value), 10, 0, false) : default;
            clock.ProcessOutputFrame(now - previous, device, block, ticks(now), transport);
            previous = now;
            return clock.CurrentTime;
        }

        [Test]
        public void MissingPairsSkipOnlyTheCorrection()
        {
            Assert.That(frame(100, 105, 100), Is.EqualTo(100));
            Assert.That(frame(108, 105, 100), Is.EqualTo(108).Within(.0001));
            Assert.That(frame(110, 115), Is.EqualTo(110).Within(.0001));
            Assert.That(frame(114, 115), Is.EqualTo(114).Within(.0001));
            Assert.That(clock.SourceBlock, Is.EqualTo(default(OutputBlock)));
            Assert.That(frame(116, 115, 110), Is.EqualTo(116).Within(.0001));
            Assert.That(clock.SourceBlock.StartTicks, Is.EqualTo(ticks(110)));
            Assert.That(frame(120, 127, 120), Is.GreaterThan(120));
        }

        [Test]
        public void QueueDelayIsStillAppliedOutsideTheClock()
        {
            clock.OutputMode |= LatencyMode.DetectPeriod;
            for (int i = 0; i < 8; i++)
                device.Submit(ticks(20 + 10 * i), 3840, 3840);

            track.Rate = 1.5;
            Assert.That(frame(100, 115, 100), Is.EqualTo(100));
            Assert.That(frame(104, 115), Is.EqualTo(106));
            Assert.That(frame(110, 130, 110), Is.EqualTo(115));
            Assert.That(device.PlatformOffset(clock.OutputMode), Is.EqualTo(-10));
        }

        [Test]
        public void MissingPairsCannotConfirmOrCancelJump()
        {
            frame(100, 105, 100);
            Assert.That(frame(110, 515, 110), Is.EqualTo(110));
            Assert.That(frame(114, 515), Is.EqualTo(114));
            Assert.That(frame(116, 515, 110), Is.EqualTo(116));
            Assert.That(frame(119, 125), Is.EqualTo(119));
            Assert.That(frame(120, 525, 120), Is.EqualTo(520));
        }

        [TestCase(null)]
        [TestCase(100d)]
        public void LossCannotKeepAStalledTrackAdvancing(double? start)
        {
            frame(100, 105, 100);
            frame(110, 105, start);
            Assert.That(frame(122, 105, start), Is.EqualTo(122).Within(.0001));
            Assert.That(clock.SourceBlock, Is.EqualTo(default(OutputBlock)));
            double stopped = frame(150, 105, start);
            Assert.That(clock.WaitingForOutput, Is.True);
            Assert.That(stopped, Is.InRange(122 - .0001, 130d));
            Assert.That(frame(500, 105, start), Is.EqualTo(stopped));
            Assert.That(frame(510, 515, 510), Is.EqualTo(510));
            Assert.That(clock.WaitingForOutput, Is.False);
        }

        [Test]
        public void DispatchFloorOnlyAppliesToLaterPacketsInTheSamePlay()
        {
            var map = new InputTimeMap();
            map.Anchor(ticks(100), 1000, 1);
            Assert.That(map.At(ticks(109), true), Is.EqualTo(1009));
            map.Anchor(ticks(110), 1000, 0);
            Assert.That(map.At(ticks(115)), Is.EqualTo(1009));
            Assert.That(map.At(ticks(105), true), Is.EqualTo(1005));
            Assert.That(map.At(ticks(116), true), Is.EqualTo(1009));
            map.Anchor(ticks(120), 1010, 1);
            Assert.That(map.At(ticks(122)), Is.EqualTo(1012));
            map.Reset();
            map.Anchor(ticks(130), 150, 1);
            Assert.That(map.At(ticks(131), true), Is.EqualTo(151));
        }

        [Test]
        public void ChangingPositiveRatesCannotRewindAStalePosition()
        {
            frame(100, 105, 100);
            double before = frame(108, 105, 100);
            for (int i = 1; i <= 6; i++)
            {
                track.Rate = i < 4 ? 1 + .01 * i : 1 - .01 * i;
                Assert.That(frame(108 + i, 105, 100), Is.GreaterThanOrEqualTo(before));
                Assert.That(clock.ElapsedFrameTime, Is.GreaterThanOrEqualTo(0));
                before = clock.CurrentTime;
            }

            Assert.That(frame(120, 125, 120), Is.GreaterThanOrEqualTo(before));
            track.Rate = 1.5;
            Assert.That(frame(122, 50, transport: ticks(121)), Is.EqualTo(50));
        }

        [Test]
        public void UnmatchedStartupAndRateChangeRequireANewPair()
        {
            Assert.That(frame(100, 105), Is.EqualTo(105));
            frame(110, 115, 110);
            track.Rate = 2;
            Assert.That(frame(114, 123, 110), Is.EqualTo(123));
            Assert.That(clock.SourceBlock, Is.EqualTo(default(OutputBlock)));
            Assert.That(frame(120, 130, 120), Is.GreaterThan(123));
            device = new OutputTimeline(48000, 2);
            Assert.That(frame(122, 140), Is.EqualTo(140));
        }

        [Test]
        public void PauseSeekAndZeroInvalidatePrediction()
        {
            frame(100, 105, 100);
            track.IsRunning = false;
            Assert.That(frame(104, 107), Is.EqualTo(107));
            track.IsRunning = true;
            Assert.That(frame(108, 115), Is.EqualTo(115));
            frame(110, 115, 110);
            clock.ResetOutputTracking();
            Assert.That(frame(114, 1000), Is.EqualTo(1000));
            frame(120, 1011, 120);
            Assert.That(frame(122, 200, 120, ticks(121)), Is.EqualTo(200));
            Assert.That(frame(124, 0, transport: ticks(121)), Is.Zero);
            Assert.That(frame(126, 5, transport: ticks(121)), Is.EqualTo(5));
        }

        [Test]
        public void StartupNeedsMotionBeforeCoasting()
        {
            Assert.That(frame(100, 105), Is.EqualTo(105));
            Assert.That(frame(110, 105), Is.EqualTo(105));
            Assert.That(frame(500, 105), Is.EqualTo(105));
        }

        [Test]
        public void FutureAndOutOfOrderBlocksAreNotObservations()
        {
            clock.OutputMode &= ~LatencyMode.ConfirmJumps;
            frame(100, 105, 100);
            Assert.That(frame(104, 110, 108), Is.EqualTo(104));
            Assert.That(clock.SourceBlock, Is.EqualTo(default(OutputBlock)));
            Assert.That(frame(108, 110, 95), Is.EqualTo(108));
            Assert.That(clock.SourceBlock, Is.EqualTo(default(OutputBlock)));
            Assert.That(frame(110, 515, 110), Is.EqualTo(510));
        }

        [Test]
        public void LateRecoveryWaitsForProjectedTimeBeforeResuming()
        {
            frame(100, 105, 100);
            frame(122, 105);
            Assert.That(frame(150, 105), Is.EqualTo(122));
            Assert.That(frame(160, 115, 160), Is.EqualTo(122));
            Assert.That(clock.ElapsedFrameTime, Is.Zero);
            Assert.That(clock.SourceBlock.StartTicks, Is.EqualTo(ticks(160)));
            Assert.That(frame(164, 115), Is.EqualTo(122));
            Assert.That(frame(170, 125, 170), Is.EqualTo(122));
            Assert.That(frame(172, 125), Is.EqualTo(122));
            Assert.That(frame(174, 125, 170), Is.EqualTo(124).Within(.0001));
            Assert.That(frame(178, 125), Is.EqualTo(128).Within(.0001));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void LateRecoveryAllowsBackwardChanges(bool explicitReset)
        {
            frame(100, 105, 100);
            frame(122, 105);
            frame(150, 105);
            frame(160, 115, 160);
            Assert.That(frame(500, 115, 500), Is.EqualTo(122));
            if (explicitReset)
                clock.ResetOutputTracking();

            Assert.That(frame(510, 65, 510), Is.EqualTo(60));
        }

        [Test]
        public void SustainedLossReacquiresMovingSource()
        {
            frame(100, 105, 100);
            frame(110, 115);
            Assert.That(frame(131, 139), Is.EqualTo(139));
            Assert.That(frame(141, 149), Is.EqualTo(149));
            Assert.That(frame(151, 156, 150), Is.InRange(158d, 159d));
        }

        [Test]
        public void DisabledFlagPreservesSteppedCorrection()
        {
            clock.OutputMode &= ~LatencyMode.HoldClockOnGap;
            frame(100, 105, 100);
            Assert.That(frame(110, 115), Is.GreaterThan(110));
        }

        [Test]
        public void HoldRequiresSampleCountTiming()
        {
            clock.OutputMode &= ~LatencyMode.FrameTimeline;
            Assert.That(frame(100, 105, 100), Is.EqualTo(105));
            Assert.That(frame(110, 120), Is.GreaterThan(115));
        }
    }
}
