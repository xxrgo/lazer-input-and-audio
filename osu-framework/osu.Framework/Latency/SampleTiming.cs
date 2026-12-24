// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using System.Diagnostics;
using System.Threading;

namespace osu.Framework.Latency
{
    public static class SampleTiming
    {
        // Only the game update thread sets this and only for an already-known map sound.
        [ThreadStatic]
        private static long target;

        internal static long Target => target;
        internal static readonly AutoResetEvent Wake = new AutoResetEvent(false);

        public static bool CanSchedule => LatencyLab.Has(LatencyMode.ScheduledSamples) && OutputTimeline.Device?.Snapshot.Ready == true;

        public static void Schedule(double remainingMs, Action play)
        {
            long previous = target;
            target = Stopwatch.GetTimestamp() + (long)Math.Round(remainingMs * Stopwatch.Frequency / 1000);
            try
            {
                play();
            }
            finally
            {
                target = previous;
            }
        }

        internal static double DelayMs(long deadline, OutputBlock last)
        {
            if (deadline == 0 || !last.Ready) return 0;
            // The next block begins after the last written block plus the padding
            // ahead of its first frame. Express the remaining interval in mixer frames.
            double afterStart = (deadline - last.StartTicks) * (1000.0 / Stopwatch.Frequency);
            return Math.Max(0, afterStart - last.BlockMs - last.PaddingMs);
        }
    }
}
