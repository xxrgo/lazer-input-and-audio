// Licensed under the MIT Licence. See LICENCE at the repository root.

using System.Diagnostics;
using NUnit.Framework;
using osu.Framework.Latency;
using osu.Framework.Statistics;

namespace osu.Framework.Tests.Latency
{
    [TestFixture]
    [NonParallelizable]
    public class TimingStatisticsTest
    {
        private const string stats = "Timing (median / p99)";

        [TearDown]
        public void Clear() => GlobalStatistics.Clear(stats);

        [Test]
        public void SubmissionAgeCountsEachMotionSampleOnce()
        {
            var probe = new TimingStatistics();
            long tick = Stopwatch.Frequency / 1000;
            probe.DrawCursor(100 * tick);
            probe.SubmitFrame(101 * tick);
            probe.DrawCursor(100 * tick);
            probe.SubmitFrame(250 * tick);
            probe.DrawCursor(300 * tick);
            probe.SubmitFrame(303 * tick);
            Assert.That(GlobalStatistics.Get<TimingStatistics.Distribution>(stats, "Cursor age at submission").DisplayValue,
                Is.EqualTo("2.00 / 3.00 ms"));
        }

        [Test]
        public void TailDelayIsVisibleSeparatelyFromTypicalDelay()
        {
            var readings = new TimingStatistics.Distribution("Fixture");
            for (int i = 1; i <= 100; i++)
                readings.Add(i);
            Assert.That(readings.ToString(), Is.EqualTo("50.50 / 99.00 ms"));
        }
    }
}
