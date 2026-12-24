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
        private long lastDispatchTicks;
        private double lastDispatchTime;

        public bool Ready => count != 0;

        public void Reset()
        {
            lock (gate)
            {
                count = head = 0;
                lastDispatchTicks = 0;
            }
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

        public double At(long ticks) => At(ticks, false);

        internal double At(long ticks, bool dispatch)
        {
            using var scope = gate.EnterScope();
            int i = head;
            for (int n = 1; n < count && ticks < history[i].Ticks; n++)
                i = (i + history.Length - 1) % history.Length;

            ref readonly var anchor = ref history[i];
            double time = anchor.MapTime + (ticks - anchor.Ticks) * (1000.0 / Stopwatch.Frequency) * anchor.Rate;

            // The last tap can be ahead of a newly held audio clock. Replay
            // recording cannot go backwards for a later tap. Worker reads see
            // the same floor without advancing it. Older packets keep their time.
            if (lastDispatchTicks > 0 && ticks >= lastDispatchTicks)
                time = Math.Max(time, lastDispatchTime);
            if (dispatch && ticks >= lastDispatchTicks)
            {
                lastDispatchTicks = ticks;
                lastDispatchTime = time;
            }
            return time;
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
