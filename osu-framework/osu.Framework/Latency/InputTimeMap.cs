// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using System.Diagnostics;

namespace osu.Framework.Latency
{
    /// <summary>
    /// Maps the monotonic capture clock to the already offset-adjusted ruleset clock.
    /// The update thread owns the history. An input drained late keeps its original segment.
    /// </summary>
    public sealed class InputTimeMap
    {
        private readonly record struct Segment(long Ticks, double MapTime, double Rate);
        private readonly Segment[] history = new Segment[256];
        private int head;
        private int count;

        public bool Ready => count != 0;

        public void Reset() => count = head = 0;

        public void Anchor(long ticks, double mapTime, double rate)
        {
            if (!double.IsFinite(mapTime) || !double.IsFinite(rate))
                return;

            if (count > 0 && history[head].Ticks == ticks)
            {
                history[head] = new Segment(ticks, mapTime, rate);
                return;
            }

            head = (head + 1) % history.Length;
            history[head] = new Segment(ticks, mapTime, rate);
            count = Math.Min(history.Length, count + 1);
        }

        public double At(long ticks)
        {
            int i = head;
            for (int n = 1; n < count && ticks < history[i].Ticks; n++)
                i = (i + history.Length - 1) % history.Length;

            ref readonly var anchor = ref history[i];
            return anchor.MapTime + (ticks - anchor.Ticks) * (1000.0 / Stopwatch.Frequency) * anchor.Rate;
        }
    }
}
