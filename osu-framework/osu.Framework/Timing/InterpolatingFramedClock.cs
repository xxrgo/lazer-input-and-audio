// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Diagnostics;
using osu.Framework.Audio.Track;
using osu.Framework.Latency;
using osu.Framework.Utils;

namespace osu.Framework.Timing
{
    /// <summary>
    /// A clock which uses an internal stopwatch to interpolate (smooth out) a source.
    /// </summary>
    public sealed class InterpolatingFramedClock : IFrameBasedClock, ISourceChangeableClock
    {
        /// <summary>
        /// The amount of error that is allowed between the source and interpolated time before the interpolated time is ignored and the source time is used.
        /// Defaults to two 60 fps frames (~33.3 ms).
        /// </summary>
        /// <remarks>
        /// This is internally adjusted for the current playback rate (so that the actual precision is constant regardless of the rate applied).
        /// </remarks>
        public double AllowableErrorMilliseconds { get; set; } = 1000.0 / 60 * 2;

        /// <summary>
        /// Drift recovery half-life in milliseconds. Defaults to 50 ms.
        /// </summary>
        /// <remarks>
        /// The time error decays exponentially toward the source.
        /// Every <see cref="DriftRecoveryHalfLife"/> ms, the remaining error halves.
        ///
        /// An example, starting at 10 ms error with an 50 ms half-life:
        ///
        /// - at 0 ms, error is 10 ms.
        /// - at 50 ms, error is 5 ms.
        /// - at 100 ms, error is 2.5 ms.
        /// - at 150 ms, error is 1.25 ms.
        /// ...
        ///
        /// To an observer, it will look like time has a temporary ramp applied to it:
        ///
        /// - If source is ahead, time will speed up and gradually approach original speed.
        /// - If source is behind, time will slow down and gradually approach original speed.
        ///
        /// Only applies when the error is within <see cref="AllowableErrorMilliseconds"/>.
        /// </remarks>
        public double DriftRecoveryHalfLife { get; set; } = 50;

        /// <summary>
        /// Whether interpolation was applied at the last processed frame.
        /// </summary>
        /// <remarks>
        /// If <see cref="Drift"/> becomes too high (as defined by <see cref="AllowableErrorMilliseconds"/>),
        /// interpolation will be bypassed in order to provide a more correct time value.
        /// </remarks>
        public bool IsInterpolating { get; private set; }

        /// <summary>
        /// The drift in milliseconds between the source and interpolation at the last processed frame.
        /// </summary>
        public double Drift => CurrentTime - framedSourceClock.CurrentTime;

        public double Rate => framedSourceClock.Rate;

        public bool IsRunning { get; private set; }

        public double ElapsedFrameTime { get; private set; }

        public IClock Source { get; private set; }

        private IFrameBasedClock framedSourceClock;

        public double CurrentTime { get; private set; }

        private readonly FramedClock realtimeClock = new FramedClock(new StopwatchClock(true));

        private double currentTime;

        public LatencyMode OutputMode { get; set; }
        public OutputBlock SourceBlock { get; private set; }
        public bool WaitingForOutput { get; private set; }
        private MusicFollower follower;
        private OutputTimeline? lastDevice;
        private LatencyMode lastMode;
        private const LatencyMode gap_mode = LatencyMode.FrameTimeline | LatencyMode.HoldClockOnGap;
        private OutputBlock lastPair;
        private double lastRate;
        private long lastTransport;
        private long ignoreThrough;
        private bool lostPairs;

        public void ResetOutputTracking()
        {
            follower.Reset();
            lastPair = default;
            lostPairs = false;
            WaitingForOutput = false;
            lastRate = 0;
            ignoreThrough = 0;
            SourceBlock = default;
            if ((OutputMode & (LatencyMode.MusicClock | LatencyMode.FrameTimeline | LatencyMode.ConfirmJumps)) != 0)
                IsInterpolating = false;
        }

        public InterpolatingFramedClock(IFrameBasedClock? source = null)
        {
            ChangeSource(source);
            Debug.Assert(Source != null);
            Debug.Assert(framedSourceClock != null);
        }

        public void ChangeSource(IClock? source)
        {
            if (source != null && source == Source)
                return;

            Source = source ?? new StopwatchClock(true);

            // We need a frame-based source to correctly process interpolation.
            // If the provided source is not already a framed clock, encapsulate it in one.
            framedSourceClock = Source as IFrameBasedClock ?? new FramedClock(source);

            IsInterpolating = false;
            ResetOutputTracking();
            currentTime = framedSourceClock.CurrentTime;
        }

        public void ProcessFrame()
        {
            realtimeClock.ProcessFrame();
            framedSourceClock.ProcessFrame();

            var device = OutputTimeline.Device;
            OutputBlock block = default;
            long transport = 0;
            if (device != null && framedSourceClock is DecouplingFramedClock { Source: TrackBass track })
            {
                block = track.MatchedBlock(device, framedSourceClock.CurrentTime);
                if ((OutputMode & gap_mode) == gap_mode)
                {
                    transport = track.TransportChangedAt;
                    if (!track.IsRunning || track.HasCompleted)
                        device = null;
                }
            }
            else if ((OutputMode & gap_mode) == gap_mode)
                device = null;

            long now = device != null && (OutputMode & LatencyMode.FrameTimeline) != 0 ? Stopwatch.GetTimestamp() : 0;
            ProcessOutputFrame(realtimeClock.ElapsedFrameTime, device, block, now, transport);
        }

        // Input is the already framed track position and its exact block, if available.
        internal void ProcessOutputFrame(double elapsedMs, OutputTimeline? device, OutputBlock block, long now, long transport = 0)
        {
            double lastTime = currentTime;
            bool sourceIsRunning = framedSourceClock.IsRunning;

            bool sourceHasElapsed = framedSourceClock.ElapsedFrameTime != 0;
            double target = framedSourceClock.CurrentTime;
            bool forwardPlayback = (OutputMode & gap_mode) == gap_mode && OutputMode == lastMode &&
                                   device != null && device == lastDevice && transport == lastTransport &&
                                   lastRate > 0 && Rate > 0 && target > 0 && sourceIsRunning &&
                                   framedSourceClock.ElapsedFrameTime >= 0 && elapsedMs >= 0;

            try
            {
                if (OutputMode != lastMode)
                {
                    ResetOutputTracking();
                    IsInterpolating = false;
                    lastMode = OutputMode;
                }

                SourceBlock = block;

                if ((OutputMode & (LatencyMode.MusicClock | LatencyMode.FrameTimeline | LatencyMode.ConfirmJumps)) != 0)
                {
                    if ((OutputMode & gap_mode) == gap_mode)
                    {
                        if (handleGap(device, block, now, transport, elapsedMs))
                            return;

                        block = SourceBlock;
                    }
                    else if (device != lastDevice)
                    {
                        lastDevice = device;
                        follower.Reset();
                    }

                    bool confirm = (OutputMode & LatencyMode.ConfirmJumps) != 0;
                    long reading = block.StartTicks != 0 ? block.StartTicks : BitConverter.DoubleToInt64Bits(target);
                    if (device != null && sourceIsRunning && target > 0 && (OutputMode & LatencyMode.FrameTimeline) != 0)
                    {
                        target += block.Adjustment(now, device.QueueEstimate(OutputMode) != null) * Rate;

                        if (lostPairs && block.StartTicks != 0)
                        {
                            // After an underrun the block end can be ahead while its
                            // projected playback time is still behind. Keep the clock
                            // stationary and coasting disabled until playback catches up.
                            if (target <= currentTime && framedSourceClock.ElapsedFrameTime >= 0)
                            {
                                follower.Reset();
                                IsInterpolating = false;
                                return;
                            }

                            lostPairs = false;
                        }
                    }
                    if ((OutputMode & LatencyMode.MusicClock) != 0)
                    {
                        currentTime = follower.Advance(target, elapsedMs, Rate, sourceIsRunning, confirm, reading);
                        IsInterpolating = sourceIsRunning;
                        return;
                    }

                    if (confirm && IsInterpolating && sourceIsRunning && Rate > 0)
                        target = follower.FilterJump(target, currentTime + elapsedMs * Rate, Rate, reading);
                }

                if (!sourceIsRunning)
                {
                    // While the source isn't running, we remain in the current interpolation mode unless there's a seek.
                    // This is to ensure the most consistent playback possible, and avoid fractional differences when stopping/starting the source.
                    if (sourceHasElapsed)
                    {
                        IsInterpolating = false;
                        currentTime = framedSourceClock.CurrentTime;
                    }

                    return;
                }

                if (IsInterpolating)
                {
                    // Apply time increase from interpolation.
                    currentTime += elapsedMs * Rate;

                    // Then check the post-interpolated time.
                    // If we differ from the current time of the source, gradually approach the ground truth.
                    //
                    // The remaining error halves every half-life ms.
                    currentTime = Interpolation.DampContinuously(currentTime, target, DriftRecoveryHalfLife, elapsedMs);

                    bool withinAllowableError = Math.Abs(target - currentTime) <= AllowableErrorMilliseconds * Rate;

                    if (!withinAllowableError)
                    {
                        // if we've exceeded the allowable error, we should use the source clock's time value.
                        IsInterpolating = false;
                        currentTime = target;
                    }
                }
                else
                {
                    currentTime = target;

                    // Of importance, only start interpolating from the next frame.
                    // The first frame after a clock starts may give very incorrect results, ie. due to a seek in the frame before.
                    if (sourceHasElapsed)
                        IsInterpolating = true;
                }

                // seeking backwards should only be allowed if the source is explicitly doing that.
                bool elapsedInOpposingDirection = framedSourceClock.ElapsedFrameTime != 0 && Math.Sign(framedSourceClock.ElapsedFrameTime) != Math.Sign(Rate);
                if (!elapsedInOpposingDirection)
                    currentTime = Rate >= 0 ? Math.Max(lastTime, currentTime) : Math.Min(lastTime, currentTime);
            }
            finally
            {
                // A speed change can reset smoothing while the last raw block is
                // still behind the projected clock. Do not turn that into a seek.
                if (forwardPlayback && currentTime < lastTime)
                {
                    currentTime = lastTime;
                    follower.CoastTo(currentTime);
                }

                WaitingForOutput = forwardPlayback && currentTime == lastTime && elapsedMs > 0;
                IsRunning = sourceIsRunning;
                CurrentTime = currentTime;
                ElapsedFrameTime = currentTime - lastTime;
            }
        }

        private bool handleGap(OutputTimeline? device, OutputBlock block, long now, long transport, double elapsedMs)
        {
            double rate = Rate;
            double target = framedSourceClock.CurrentTime;
            bool eligible = device != null && framedSourceClock.IsRunning && target > 0 && rate > 0 && elapsedMs >= 0;
            double activeRate = eligible ? rate : 0;
            if (device != lastDevice || transport != lastTransport || activeRate != lastRate)
            {
                // Reject blocks mixed before a change of speed or crossing zero.
                long cutoff = device == lastDevice ? ignoreThrough : 0;
                if (device == lastDevice && lastRate > 0 && activeRate != lastRate)
                    cutoff = now;

                ResetOutputTracking();
                lastDevice = device;
                lastTransport = transport;
                lastRate = activeRate;
                ignoreThrough = cutoff;
            }

            SourceBlock = default;
            if (!eligible)
                return false;

            // Adjustment clamps outside two blocks. Don't steer from that clamp or
            // count the same expired stamp as fresh evidence of a discontinuity.
            double age = (now - block.StartTicks) * (1000.0 / Stopwatch.Frequency);
            if (block.StartTicks > Math.Max(transport, ignoreThrough) && block.StartTicks >= lastPair.StartTicks &&
                block.BlockMs > 0 && double.IsFinite(block.BlockMs) && age >= 0 && age <= 2 * block.BlockMs)
            {
                if (lostPairs || lastPair.StartTicks == 0)
                    follower.ClearPendingJump();

                lastPair = SourceBlock = block;
                return false;
            }

            if (lastPair.StartTicks == 0)
            {
                // No measured phase yet. Repeated raw positions cannot establish
                // motion or provide a second reading for jump confirmation.
                return IsInterpolating && framedSourceClock.ElapsedFrameTime == 0 && target <= currentTime;
            }

            // Measure from the last paired block, never from the last poll.
            // A short miss is neither confirmation nor rejection of a pending jump.
            double sincePair = (now - lastPair.StartTicks) * (1000.0 / Stopwatch.Frequency);
            double limit = Math.Clamp(3 * lastPair.BlockMs, 12, 40);
            if (sincePair >= 0 && sincePair <= limit && elapsedMs <= limit)
            {
                // A late recovery block is still behind us. A brief miss cannot
                // establish catch-up from the unprojected end of that block.
                if (lostPairs)
                    return framedSourceClock.ElapsedFrameTime >= 0;

                currentTime += elapsedMs * rate;
                if ((OutputMode & LatencyMode.MusicClock) != 0)
                    follower.CoastTo(currentTime);
                return true;
            }

            // Reacquire on the unprojected source. If it has stalled, wait for
            // it to catch up instead of confirming a jump with repeated reads.
            if (!lostPairs)
            {
                follower.Reset();
                IsInterpolating = false;
                lostPairs = true;
            }

            return target <= currentTime && framedSourceClock.ElapsedFrameTime >= 0;
        }

        double IFrameBasedClock.FramesPerSecond => 0;
    }
}
