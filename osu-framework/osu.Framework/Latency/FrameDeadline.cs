// Licensed under the MIT Licence. See LICENCE at the repository root.

namespace osu.Framework.Latency
{
    /// <summary>
    /// Keep the grid for a small overrun. A whole skipped slot starts a new phase.
    /// </summary>
    internal struct FrameDeadline
    {
        private double next;
        private double interval;

        public double WaitMilliseconds(double previous, double now, double period)
        {
            if (interval != period || next < previous - period || next > now + period)
            {
                interval = period;
                next = previous + period;
            }

            double remaining = next - now;
            if (remaining <= -period)
            {
                next = now + period;
                return 0;
            }

            next += period;
            return System.Math.Max(0, remaining);
        }
    }

    internal struct TimerMargin
    {
        private double overshoot;

        // Bound CPU use at high frame caps even if the OS has a large hiccup.
        public double ForPeriod(double period)
            => System.Math.Min(period * .2, System.Math.Clamp(overshoot + .05, .1, 1));

        public void Observe(double lateMs) => overshoot = System.Math.Max(lateMs, overshoot * .98);
    }
}
