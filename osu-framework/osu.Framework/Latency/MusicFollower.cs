// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;

namespace osu.Framework.Latency
{
    internal struct MusicFollower
    {
        private const double time_constant_ms = 150;
        private const double snap_ms = 40;
        private bool tracking;
        private double position;
        private double? pendingJump;
        private long pendingStamp;

        public void Reset() => this = default;

        public void CoastTo(double prediction) => position = prediction;

        public void ClearPendingJump() => pendingJump = null;

        public double FilterJump(double target, double prediction, double rate, long stamp)
        {
            double error = target - prediction;
            if (Math.Abs(error) <= snap_ms * rate)
            {
                pendingJump = null;
                return target;
            }

            // Reading the same device block twice cannot confirm a jump.
            if (pendingJump != null && stamp != 0 && pendingStamp == stamp)
                return prediction;

            bool confirmed = pendingJump is double previous && Math.Abs(previous - error) <= snap_ms * rate;
            pendingJump = confirmed ? null : error;
            pendingStamp = stamp;
            return confirmed ? target : prediction;
        }

        public double Advance(double target, double elapsedMs, double rate, bool running, bool confirm = true, long stamp = 0)
        {
            if (!tracking || !running || rate <= 0 || elapsedMs < 0)
            {
                tracking = running && rate > 0;
                pendingJump = null;
                return position = target;
            }

            double distance = elapsedMs * rate;
            double prediction = position + distance;
            if (confirm) target = FilterJump(target, prediction, rate, stamp);
            double error = target - prediction;
            if (Math.Abs(error) > snap_ms * rate)
                return position = target;
            double steered = prediction + error * (1 - Math.Exp(-elapsedMs / time_constant_ms));
            return position = Math.Max(steered, prediction - distance * 0.5);
        }
    }
}
