// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Diagnostics;
using System.Threading;
using osu.Framework.Latency;
using osu.Framework.Platform;
using osu.Framework.Platform.Linux.Native;
using osu.Framework.Platform.Windows.Native;

namespace osu.Framework.Timing
{
    /// <summary>
    /// A FrameClock which will limit the number of frames processed by adding Thread.Sleep calls on each ProcessFrame.
    /// </summary>
    public class ThrottledFrameClock : FramedClock, IDisposable
    {
        /// <summary>
        /// The target number of updates per second. Only used when <see cref="Throttling"/> is <c>true</c>.
        /// </summary>
        /// <remarks>
        /// A value of 0 is treated the same as "unlimited" or <see cref="double.MaxValue"/>.
        /// </remarks>
        public double MaximumUpdateHz = 1000.0;

        /// <summary>
        /// Whether throttling should be enabled. Defaults to <c>true</c>.
        /// </summary>
        public bool Throttling = true;

        /// <summary>
        /// The time spent in a Thread.Sleep state during the last frame.
        /// </summary>
        public double TimeSlept { get; private set; }

        private readonly INativeSleep? nativeSleep;

        internal ThrottledFrameClock()
        {
            if (RuntimeInfo.OS == RuntimeInfo.Platform.Windows)
                nativeSleep = new WindowsNativeSleep();
            else if (RuntimeInfo.IsUnix && UnixNativeSleep.Available)
                nativeSleep = new UnixNativeSleep();
        }

        internal ThrottledFrameClock(INativeSleep? nativeSleep)
        {
            this.nativeSleep = nativeSleep;
        }

        public override void ProcessFrame()
        {
            Debug.Assert(MaximumUpdateHz >= 0);

            base.ProcessFrame();

            if (Throttling && MaximumUpdateHz > 0 && MaximumUpdateHz < double.MaxValue)
                throttle();
            else
            {
                if (MaximumUpdateHz == double.MaxValue)
                {
                    // A previous deadline or overrun must not carry through an uncapped interval.
                    deadline = default;
                    accumulatedSleepError = 0;
                }

                TimeSlept = 0;
            }

            Debug.Assert(TimeSlept <= ElapsedFrameTime);
        }

        private double accumulatedSleepError;

        internal bool IsPresentationThread;
        internal bool IsGameplayThread;
        internal bool IsAudioThread;
        private FrameDeadline deadline;
        private TimerMargin timerMargin;

        private void throttle()
        {
            if (IsAudioThread && (LatencyLab.Has(LatencyMode.ImmediateSamples) ||
                                  (DirectHitsound.Supported && LatencyLab.Current?.Has(LatencyMode.DirectHitsounds | LatencyMode.IndependentJudgement) == true)))
            {
                // Do not add early wakes for hitsounds to the next sleep.
                TimeSlept = sleepAndUpdateCurrent(1000d / MaximumUpdateHz - ElapsedFrameTime, SampleTiming.Wake);
                return;
            }

            var play = LatencyLab.Current;
            if (play != null && (IsPresentationThread || IsGameplayThread))
            {
                double hz = IsGameplayThread && play.Has(LatencyMode.IndependentUpdate) ? Math.Max(1000, MaximumUpdateHz) : MaximumUpdateHz;
                if (IsGameplayThread && play.Has(LatencyMode.WakeOnInput))
                {
                    // An early wake starts a new update interval. Never charge the
                    // unslept time to the next frame or to the render limiter.
                    accumulatedSleepError = 0;
                    deadline = default;
                    TimeSlept = sleepAndUpdateCurrent(1000d / hz - ElapsedFrameTime, GameplayTimeline.InputReady);
                    return;
                }

                bool precise = IsPresentationThread && play.Has(LatencyMode.PreciseFrameWait) && nativeSleep is WindowsNativeSleep or UnixNativeSleep;
                if (play.Has(LatencyMode.FramePacing) || hz != MaximumUpdateHz || precise)
                {
                    accumulatedSleepError = 0;
                    double period = 1000d / hz;
                    double wait = deadline.WaitMilliseconds(LastFrameTime, CurrentTime, period);
                    TimeSlept = precise && wait > 0 ? waitUntilFrame(wait, period) : sleepAndUpdateCurrent(wait);
                    return;
                }
            }

            deadline = default;
            double excessFrameTime = 1000d / MaximumUpdateHz - ElapsedFrameTime;

            TimeSlept = sleepAndUpdateCurrent(Math.Max(0, excessFrameTime + accumulatedSleepError));

            accumulatedSleepError += excessFrameTime - TimeSlept;

            // Never allow the sleep error to become too negative and induce too many catch-up frames
            accumulatedSleepError = Math.Max(-1000 / 30.0, accumulatedSleepError);
        }

        private double waitUntilFrame(double wait, double period)
        {
            double before = CurrentTime;
            long start = Stopwatch.GetTimestamp();
            long target = start + (long)(wait * Stopwatch.Frequency / 1000);
            double sleep = wait - timerMargin.ForPeriod(period);
            if (sleep > 0)
            {
                sleepAndUpdateCurrent(sleep);
                timerMargin.Observe(Stopwatch.GetElapsedTime(start).TotalMilliseconds - sleep);
            }

            while (Stopwatch.GetTimestamp() < target)
                Thread.SpinWait(4);

            return (CurrentTime = SourceTime) - before;
        }

        private double sleepAndUpdateCurrent(double milliseconds, AutoResetEvent? wake = null)
        {
            // By returning here, in cases where the game is not keeping up, we don't yield.
            // Not 100% sure if we want to do this, but let's give it a try.
            if (milliseconds <= 0)
                return 0;

            double before = CurrentTime;

            TimeSpan timeSpan = TimeSpan.FromMilliseconds(milliseconds);

            if (wake != null && nativeSleep is WindowsNativeSleep windows)
            {
                if (!windows.Sleep(timeSpan, wake))
                    wake.WaitOne(timeSpan);
            }
            else if (wake != null)
                waitForSignal(milliseconds, wake);
            else if (nativeSleep?.Sleep(timeSpan) != true)
                Thread.Sleep(timeSpan);

            return (CurrentTime = SourceTime) - before;
        }

        private void waitForSignal(double milliseconds, AutoResetEvent wake)
        {
            // Managed waits use whole milliseconds. Keep those interruptible, then
            // use at most two short native sleeps to cover the fractional part.
            if (nativeSleep == null)
            {
                wake.WaitOne((int)Math.Ceiling(milliseconds));
                return;
            }

            int whole = (int)milliseconds;
            if (wake.WaitOne(whole)) return;

            double tail = milliseconds - whole;
            while (tail > 0)
            {
                // Include time already spent waiting so an oversleep shortens the tail.
                double remaining = Math.Min(tail, milliseconds - (SourceTime - CurrentTime));
                if (remaining <= 0) return;

                double slice = Math.Min(remaining, 0.5);
                if (!nativeSleep.Sleep(TimeSpan.FromMilliseconds(slice)))
                {
                    wake.WaitOne(1);
                    return;
                }

                tail = remaining - slice;
                if (tail > 0 && wake.WaitOne(0)) return;
            }
        }

        public void Dispose()
        {
            nativeSleep?.Dispose();
        }
    }
}
