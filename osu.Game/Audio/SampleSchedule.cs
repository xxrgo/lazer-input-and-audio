// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Diagnostics;
using osu.Framework.Latency;
using osu.Game.Replays;

namespace osu.Game.Audio
{
    internal struct SampleSchedule
    {
        internal const double MAX_LEAD = 80;

        private OutputTimeline? output;
        private double start;
        private double rate;
        private long deadline;

        internal readonly bool Pending => output != null;

        internal void Set(OutputTimeline device, double time, double speed, long target)
        {
            output = device;
            start = time;
            rate = speed;
            deadline = target;
        }

        internal bool Consume()
        {
            if (!Pending)
                return false;

            this = default;
            return true;
        }

        // A change inside the already submitted audio (or the block being written)
        // cannot be undone. Starting a replacement there could produce a double hit.
        internal readonly bool Matches(OutputTimeline device, double time, double speed, OutputBlock block)
            => output == device && start == time &&
               (rate == speed || (deadline - block.StartTicks) * (1000.0 / Stopwatch.Frequency) <= block.PaddingMs + 2 * block.BlockMs);

        // Keep the speculative interval short. The mixer subtracts the padding and
        // the last written block, so don't subtract those again here.
        internal static double Remaining(double delta, double rate, long sampledAt, long now, OutputBlock block)
        {
            if (!block.Ready || block.StartTicks <= 0 || rate <= 0 || block.BlockMs <= 0 ||
                (now - block.StartTicks) * (1000.0 / Stopwatch.Frequency) > Math.Max(40, block.BlockMs * 4))
                return 0;

            double elapsed = sampledAt > 0 ? Math.Max(0, now - sampledAt) * (1000.0 / Stopwatch.Frequency) : 0;
            double remaining = delta / rate - elapsed;
            double lead = Math.Clamp(block.PaddingMs + block.BlockMs * 2 + 4, 8, MAX_LEAD);
            return remaining > 0 && remaining <= lead ? remaining : 0;
        }

        internal static int FindFrame(Replay replay, double time)
        {
            if (!replay.HasReceivedAllFrames)
                return -1;

            var frames = replay.Frames;
            int low = 0;
            int high = frames.Count;

            while (low < high)
            {
                int mid = low + (high - low) / 2;
                if (frames[mid].Time < time)
                    low = mid + 1;
                else
                    high = mid;
            }

            if (low == frames.Count || frames[low].Time != time || (low + 1 < frames.Count && frames[low + 1].Time == time))
                return -1;

            return low;
        }
    }
}
