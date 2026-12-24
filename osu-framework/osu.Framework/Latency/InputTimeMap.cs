// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using System.Diagnostics;
using System.Threading;

namespace osu.Framework.Latency
{
    /// <summary>
    /// Maps the monotonic capture clock to the already offset-adjusted ruleset clock.
    /// Update publishes anchors. Both judgement and dispatch read the segment at capture.
    /// </summary>
    public sealed class InputTimeMap
    {
        private readonly record struct Segment(long Ticks, double MapTime, double Rate);
        private readonly Segment[] history = new Segment[256];
        private readonly Lock gate = new Lock();
        private int head;
        private int count;

        public bool Ready => count != 0;

        public void Reset()
        {
            lock (gate)
                count = head = 0;
        }

        public void Anchor(long ticks, double mapTime, double rate)
        {
            if (!double.IsFinite(mapTime) || !double.IsFinite(rate))
                return;

            using var scope = gate.EnterScope();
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
            using var scope = gate.EnterScope();
            int i = head;
            for (int n = 1; n < count && ticks < history[i].Ticks; n++)
                i = (i + history.Length - 1) % history.Length;

            ref readonly var anchor = ref history[i];
            return anchor.MapTime + (ticks - anchor.Ticks) * (1000.0 / Stopwatch.Frequency) * anchor.Rate;
        }

        // An older segment can still be judged during dispatch, but should not
        // produce an irreversible early sound after a transport change.
        internal bool IsCurrent(long ticks, double mapped)
        {
            using var scope = gate.EnterScope();
            ref readonly var anchor = ref history[head];
            return count != 0 && ticks >= anchor.Ticks && anchor.Rate > 0 &&
                   mapped == anchor.MapTime + (ticks - anchor.Ticks) * (1000.0 / Stopwatch.Frequency) * anchor.Rate;
        }
    }
}
