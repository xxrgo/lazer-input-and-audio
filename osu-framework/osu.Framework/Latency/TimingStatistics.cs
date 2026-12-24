// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using System.Diagnostics;
using System.Threading;
using osu.Framework.Statistics;

namespace osu.Framework.Latency
{
    // Opt-in diagnostic values for the existing statistics overlay. No event logs.
    // Producers only append numbers. Sort a snapshot when the overlay requests it.
    public sealed class TimingStatistics
    {
        public static readonly bool Enabled = Environment.GetEnvironmentVariable("OSU_TEST_TIMING_STATS") == "1";

        private readonly Distribution buttons = new Distribution("Button to dispatch");
        private readonly Distribution cursor = new Distribution("Cursor age at submission");
        private readonly Distribution mix = new Distribution("Button to first mix");
        private readonly Distribution intervals = new Distribution("Frame intervals");
        private readonly Distribution drift = new Distribution("Clock minus playback estimate");

        private long previousFrame;
        private long drawnSample;
        private long previousSample;

        internal TimingStatistics()
        {
        }

        internal void Button(long ticks) => buttons.Add(elapsed(ticks, Stopwatch.GetTimestamp()));
        internal void FirstMix(long ticks) => mix.Add(elapsed(ticks, Stopwatch.GetTimestamp()));
        public void ClockDifference(double milliseconds) => drift.Add(milliseconds);
        public void DrawCursor(long ticks) => drawnSample = ticks;

        internal void SubmitFrame(long now)
        {
            if (previousFrame > 0)
                intervals.Add(elapsed(previousFrame, now));
            previousFrame = now;
            if (drawnSample > previousSample)
            {
                cursor.Add(elapsed(drawnSample, now));
                previousSample = drawnSample;
            }
        }

        private static double elapsed(long start, long end) => (end - start) * (1000d / Stopwatch.Frequency);

        internal sealed class Distribution
        {
            private readonly double[] samples = new double[4096];
            private int count;
            private long lastRead;
            private string text = "—";

            internal Distribution(string name)
            {
                GlobalStatistics.Get<Distribution>("Timing (median / p99)", name).Value = this;
            }

            public void Add(double ms)
            {
                if (!double.IsFinite(ms)) return;
                int index = count;
                Volatile.Write(ref samples[index % samples.Length], ms);
                Volatile.Write(ref count, index + 1);
            }

            public override string ToString()
            {
                long now = Stopwatch.GetTimestamp();
                if (now - lastRead < Stopwatch.Frequency / 2) return text;
                int n = Math.Min(Volatile.Read(ref count), samples.Length);
                if (n == 0) return text;
                lastRead = now;
                double[] copy = samples.AsSpan(0, n).ToArray();
                Array.Sort(copy);
                double median = (copy[(n - 1) / 2] + copy[n / 2]) / 2;
                double p99 = copy[(int)Math.Ceiling(n * 0.99) - 1];
                return text = FormattableString.Invariant($"{median:0.00} / {p99:0.00} ms");
            }
        }
    }
}
