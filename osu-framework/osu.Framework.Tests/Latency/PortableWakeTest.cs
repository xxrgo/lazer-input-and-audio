// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using System.Threading;
using NUnit.Framework;
using osu.Framework.Latency;
using osu.Framework.Platform;
using osu.Framework.Timing;

namespace osu.Framework.Tests.Latency
{
    [TestFixture]
    [NonParallelizable]
    public class PortableWakeTest
    {
        [TestCase(true)]
        [TestCase(false)]
        public void PendingAndMidFrameSignalsInterruptTheCorrectClock(bool audio)
        {
            var previous = LatencyLab.Mode;
            var signal = audio ? SampleTiming.Wake : GameplayTimeline.InputReady;
            var source = new ManualClock();
            var sleep = new FakeSleep(source);
            using var clock = new ThrottledFrameClock(sleep)
            {
                MaximumUpdateHz = 1000,
                IsAudioThread = audio,
                IsGameplayThread = !audio
            };
            clock.ChangeSource(source);
            LatencyLab.Configure(audio ? LatencyMode.ImmediateSamples : LatencyMode.WakeOnInput);
            var play = LatencyLab.BeginPlay();
            try
            {
                signal.Set();
                frame();
                Assert.That(clock.TimeSlept, Is.Zero);
                Assert.That(sleep.Calls, Is.Zero);
                Assert.That(signal.WaitOne(0), Is.False);

                sleep.Notify = signal;
                frame();
                Assert.That(clock.TimeSlept, Is.EqualTo(.5));
                Assert.That(sleep.Calls, Is.EqualTo(1));
                Assert.That(signal.WaitOne(0), Is.False);

                frame();
                Assert.That(clock.TimeSlept, Is.EqualTo(.875));
                Assert.That(sleep.Calls, Is.EqualTo(3));

                sleep.Overshoot = .25;
                frame();
                Assert.That(clock.TimeSlept, Is.EqualTo(.875));
                Assert.That(sleep.Calls, Is.EqualTo(5));
            }
            finally
            {
                LatencyLab.EndPlay(play);
                LatencyLab.Configure(previous);
                signal.Reset();
            }

            void frame()
            {
                source.CurrentTime += .125;
                clock.ProcessFrame();
            }
        }

        [Test]
        public void WakeWhenNativeSleepIsUnavailable()
        {
            var previous = LatencyLab.Mode;
            var source = new ManualClock();
            using var clock = new ThrottledFrameClock(null) { MaximumUpdateHz = 120, IsGameplayThread = true };
            clock.ChangeSource(source);
            LatencyLab.Configure(LatencyMode.WakeOnInput);
            var play = LatencyLab.BeginPlay();
            try
            {
                GameplayTimeline.InputReady.Set();
                source.CurrentTime = 0.125;
                clock.ProcessFrame();
                Assert.That(GameplayTimeline.InputReady.WaitOne(0), Is.False);
                Assert.That(clock.TimeSlept, Is.Zero);
            }
            finally
            {
                LatencyLab.EndPlay(play);
                LatencyLab.Configure(previous);
                GameplayTimeline.InputReady.Reset();
            }
        }

        [Test]
        public void StockSleepIsUnchanged()
        {
            var source = new ManualClock();
            var sleep = new FakeSleep(source);
            using var clock = new ThrottledFrameClock(sleep) { MaximumUpdateHz = 1000 };
            clock.ChangeSource(source);
            source.CurrentTime = 0.125;
            clock.ProcessFrame();
            Assert.That(sleep.Calls, Is.EqualTo(1));
            Assert.That(clock.TimeSlept, Is.EqualTo(0.875));
        }

        private sealed class FakeSleep(ManualClock source) : INativeSleep
        {
            public int Calls;
            public AutoResetEvent? Notify;
            public double Overshoot;

            public bool Sleep(TimeSpan duration)
            {
                Calls++;
                source.CurrentTime += duration.TotalMilliseconds + Overshoot;
                Overshoot = 0;
                Notify?.Set();
                Notify = null;
                return true;
            }

            public void Dispose()
            {
            }
        }
    }
}
