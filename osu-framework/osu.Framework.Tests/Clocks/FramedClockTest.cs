// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using NUnit.Framework;
using osu.Framework.Timing;

namespace osu.Framework.Tests.Clocks
{
    [TestFixture]
    public class FramedClockTest
    {
        [TestCase(1000)]
        [TestCase(1001)]
        [TestCase(1440)]
        [TestCase(5000)]
        public void SteadyFramesHaveNegligibleJitter(int hz)
        {
            var source = new ManualClock();
            var clock = new FramedClock(source);
            double peak = 0;

            for (int i = 1; i <= 10 * hz; i++)
            {
                source.CurrentTime = i * 1000d / hz;
                clock.ProcessFrame();
                peak = Math.Max(peak, clock.Jitter);
            }

            Assert.That(double.IsFinite(peak), Is.True);
            Assert.That(peak, Is.LessThan(1e-8));
        }

        [Test]
        public void FractionalFramesAndLongUpdatesDoNotIntroduceClockDrift()
        {
            var source = new ManualClock { IsRunning = true, Rate = 1 };
            var framed = new FramedClock(source);
            var clock = new InterpolatingFramedClock(framed);
            double largestError = 0;

            // Sample both clocks at the same instant, even when the test process is preempted.
            for (int i = 1; i <= 80000; ++i)
            {
                double elapsed = i % 2000 == 0 ? 40 : 0.125;
                source.CurrentTime += elapsed;
                framed.ProcessFrame();
                clock.ProcessOutputFrame(elapsed, null, default, 0);
                largestError = Math.Max(largestError, Math.Abs(clock.CurrentTime - source.CurrentTime));
            }

            Assert.That(largestError, Is.LessThan(1e-8));
            Assert.That(double.IsFinite(framed.Jitter), Is.True);
        }

        [Test]
        public void AlternatingSubMillisecondFramesKeepTheirJitter()
        {
            var source = new ManualClock();
            var clock = new FramedClock(source);

            for (int i = 0; i < 2000; i++)
            {
                source.CurrentTime += i % 2 == 0 ? 0.125 : 0.375;
                clock.ProcessFrame();
            }

            Assert.That(clock.Jitter, Is.EqualTo(0.125).Within(1e-8));
        }
    }
}
