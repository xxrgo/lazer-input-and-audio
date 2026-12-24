// Licensed under the MIT Licence. See LICENCE at the repository root.

using NUnit.Framework;
using osu.Framework.Latency;

namespace osu.Framework.Tests.Latency
{
    [TestFixture]
    public class FrameDeadlineTest
    {
        [Test]
        public void SmallOverrunDoesNotMoveTheNextSlot()
        {
            var limiter = new FrameDeadline();
            Assert.That(limiter.WaitMilliseconds(0, 1, 4), Is.EqualTo(3));
            Assert.That(limiter.WaitMilliseconds(4, 9, 4), Is.Zero);
            Assert.That(limiter.WaitMilliseconds(9, 10, 4), Is.EqualTo(2));
            Assert.That(limiter.WaitMilliseconds(12, 20, 4), Is.Zero);
            Assert.That(limiter.WaitMilliseconds(20, 21, 4), Is.EqualTo(3));
        }

        [Test]
        public void TimerMarginHasACapAndDecaysAfterASpike()
        {
            var margin = new TimerMargin();
            margin.Observe(3);
            Assert.That(margin.ForPeriod(1), Is.EqualTo(.2));
            Assert.That(margin.ForPeriod(20), Is.EqualTo(1));
            for (int i = 0; i < 250; i++) margin.Observe(0);
            Assert.That(margin.ForPeriod(1), Is.EqualTo(.1));
        }

        [Test]
        public void DoNotAccumulateDebtAcrossMissedSlots()
        {
            var limiter = new FrameDeadline();
            Assert.That(limiter.WaitMilliseconds(0, 1, 4), Is.EqualTo(3));
            Assert.That(limiter.WaitMilliseconds(4.2, 5, 4), Is.EqualTo(3));
            Assert.That(limiter.WaitMilliseconds(8, 21, 4), Is.Zero);
            Assert.That(limiter.WaitMilliseconds(21, 22, 4), Is.EqualTo(3));
            Assert.That(limiter.WaitMilliseconds(25, 26, 2), Is.EqualTo(1));
        }
    }
}
