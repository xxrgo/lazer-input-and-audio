// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using System.Diagnostics;
using NUnit.Framework;
using osu.Framework.Latency;
using osu.Framework.Timing;

namespace osu.Framework.Tests.Latency
{
    [TestFixture]
    public class OutputTimeTest
    {
        private static long at(double ms) => (long)Math.Round(ms * Stopwatch.Frequency / 1000);

        [Test]
        public void QueueWarmupRejectsOutlierAndAccountsForFirstFrame()
        {
            var clock = new OutputTimeline(48000, 2, 7680);
            for (int i = 0; i < 128; i++)
                clock.Submit(at(1000 + i * 10), 480 * 8, i < 64 || i == 91 ? 480 * 8 * 4 : 480 * 8);

            var timing = clock.Snapshot;
            Assert.That(timing.Ready, Is.True);
            Assert.That(timing.PaddingMs, Is.EqualTo(10));
            Assert.That(timing.BlockMs, Is.EqualTo(10));
            Assert.That(timing.Adjustment(at(2275), true), Is.EqualTo(-5).Within(.001));
            // The song mixer reports the end of the written block. Five ms after
            // its creation there are still 15 ms before the last frame is heard.
            Assert.That(1000 + timing.Adjustment(at(2275), true) - timing.PaddingMs, Is.EqualTo(985).Within(.001));
        }

        [Test]
        public void CallbackJitterDoesNotMoveTheFrameLine()
        {
            var clock = new OutputTimeline(48000, 2, 7680);
            for (int i = 0; i < 160; i++)
                clock.Submit(at(1000 + i * 10 + (i == 159 ? 3 : 0)), 3840, 3840);

            Assert.That(clock.Snapshot.StartTicks, Is.EqualTo(at(2590)).Within(1));
            clock.Submit(at(2900), 3840, 3840);
            Assert.That(clock.Snapshot.StartTicks, Is.EqualTo(at(2900)).Within(1));
            Assert.That(clock.Snapshot.Ready, Is.False);
        }

        [Test]
        public void DetectionPinningAndSteeringAreIndependent()
        {
            var device = new OutputTimeline(48000, 2, 7680);
            for (int n = 0; n < 8; n++) device.Submit(at(50 + n * 5), 240 * 8, 720 * 8);
            Assert.That(device.DetectedPeriodMs, Is.EqualTo(5));
            Assert.That(device.QueueEstimate(LatencyMode.Stock), Is.Null);
            Assert.That(device.QueueEstimate(LatencyMode.DeviceDelay), Is.Null);
            Assert.That(device.QueueEstimate(LatencyMode.DetectPeriod), Is.EqualTo(5));
            Assert.That(device.WarmupRemaining, Is.EqualTo(56));
            for (int n = 8; n < 128; n++) device.Submit(at(50 + n * 5), 240 * 8, 720 * 8);
            Assert.That(device.QueueEstimate(LatencyMode.DeviceDelay), Is.EqualTo(15));
            Assert.That(device.PlatformOffset(LatencyMode.All), Is.EqualTo(-15));
            Assert.That(device.PlatformOffset(LatencyMode.DeviceDelay), Is.EqualTo(-17.5));
            Assert.That(device.ValidReadings, Is.EqualTo(64));
            device.Submit(at(690), 480 * 8, 480 * 8);
            Assert.That(device.DetectedPeriodMs, Is.EqualTo(5));
            for (int n = 1; n < 8; n++) device.Submit(at(690 + n * 10), 480 * 8, 480 * 8);
            Assert.That(device.DetectedPeriodMs, Is.EqualTo(10));
            Assert.That(device.Snapshot.Ready, Is.False);
            Assert.That(device.QueueEstimate(LatencyMode.All), Is.EqualTo(10));
        }

        [Test]
        public void ExplicitSeekIsNeverTreatedAsAClockGlitch()
        {
            var source = new ManualClock { IsRunning = true, Rate = 1 };
            var clock = new InterpolatingFramedClock(new FramedClock(source)) { OutputMode = LatencyMode.ConfirmJumps };
            clock.ProcessFrame();
            source.CurrentTime = 2;
            clock.ProcessFrame();
            Assert.That(clock.IsInterpolating, Is.True);
            clock.ResetOutputTracking();
            source.CurrentTime = 12345;
            clock.ProcessFrame();
            Assert.That(clock.CurrentTime, Is.EqualTo(12345));
        }

        [Test]
        public void TrackStampCannotCrossIntoANewerBlock()
        {
            var device = new OutputTimeline(48000, 2, 7680);
            int previous = device.MixGeneration;
            device.BeginMix();
            int during = device.MixGeneration;
            device.Submit(at(100), 3840, 3840);
            Assert.That(device.TryMatch(during, out _), Is.False);
            device.EndMix();
            Assert.That(device.TryMatch(previous, out _), Is.False);
            Assert.That(device.TryMatch(device.MixGeneration, out var matched), Is.True);
            Assert.That(matched.StartTicks, Is.EqualTo(at(100)));
        }

        [Test]
        public void JumpNeedsADifferentDeviceBlock()
        {
            var clock = new MusicFollower();
            clock.Advance(0, 0, 1, true);
            Assert.That(clock.Advance(110, 10, 1, true, true, 104), Is.EqualTo(10));
            Assert.That(clock.Advance(110, 2, 1, true, true, 104), Is.EqualTo(12));
            Assert.That(clock.Advance(120, 8, 1, true, true, 105), Is.EqualTo(120));
            Assert.That(clock.Advance(510, 10, 1, true, false), Is.EqualTo(510));
        }

        [Test]
        public void InvalidPaddingNeverOverridesWindowsOffsets()
        {
            var clock = new OutputTimeline(48000, 2, 7680);
            for (int i = 0; i < 200; i++)
                clock.Submit(at(500 + i * 10), 3840, -1);

            Assert.That(clock.Snapshot.Ready, Is.False);
        }

        [Test]
        public void RequestFallbackOnlyForRepeatedGaps()
        {
            var device = new OutputTimeline(48000, 2, 7680);
            device.Submit(at(10), 3840, 3840);
            device.Submit(at(120), 3840, 3840);
            Assert.That(device.RecoveryRequested, Is.False);
            device.Submit(at(180), 3840, 3840);
            Assert.That(device.RecoveryRequested, Is.False);
            device.Submit(at(250), 3840, 3840);
            Assert.That(device.RecoveryRequested, Is.True);
        }

        [Test]
        public void SmallErrorGlidesAndOnlyConfirmedJumpsSnap()
        {
            var clock = new MusicFollower();
            Assert.That(clock.Advance(500, 0, 1, true), Is.EqualTo(500));
            Assert.That(clock.Advance(610, 100, 1, true), Is.EqualTo(604.866).Within(.01));
            Assert.That(clock.Advance(1620, 16, 1, true), Is.EqualTo(620.866).Within(.01));
            Assert.That(clock.Advance(1636, 16, 1, true), Is.EqualTo(1636));
            Assert.That(clock.Advance(10, 1000, 1, false), Is.EqualTo(10));
            Assert.That(clock.Advance(11, 500, 1, true), Is.EqualTo(11));
            clock.Reset();
            Assert.That(clock.Advance(-400, 1, 1.5, true), Is.EqualTo(-400));
            Assert.That(clock.Advance(-385, 10, 1.5, true), Is.EqualTo(-385));
        }
    }
}
