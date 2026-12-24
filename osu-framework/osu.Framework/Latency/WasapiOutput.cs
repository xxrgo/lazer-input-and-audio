// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using System.Diagnostics;
using ManagedBass;

namespace osu.Framework.Latency
{
    internal readonly record struct WasapiEndpoint(int Device, string? Id, float MinimumPeriod);

    internal readonly record struct WasapiRequest(int Device, OutputMode Mode, float Period, float Buffer = 0)
    {
        public bool Exclusive => Buffer > 0;

        public bool TryInitialise(float defaultPeriod, Func<float, (bool Success, Errors Error)> initialise)
        {
            var first = initialise(Buffer);
            if (first.Success)
                return true;

            // BASS_ERROR_WASAPI_BUFFER is missing from this version of ManagedBass.
            // Some endpoints reject their advertised minimum. Try the device default
            // once, within LatencyLab's 20 ms limit, then leave recovery to shared mode.
            const Errors invalid_buffer = (Errors)5001;
            return Exclusive && first.Error == invalid_buffer && defaultPeriod > Buffer && defaultPeriod <= .020f &&
                   initialise(defaultPeriod).Success;
        }
    }

    /// <summary>
    /// Runs on the audio thread. Each open replaces the previous stream and starts a fresh
    /// timeline. Let normal playback supply both measurements without waiting on a callback.
    /// </summary>
    internal sealed class WasapiOutput(int device, Func<WasapiRequest, OutputTimeline?> open)
    {
        public OutputTimeline? Current { get; private set; }
        public bool IsExclusive => sharedQueueMs > 0;

        private bool followingDefault;
        private float sharedPeriod;
        private double sharedQueueMs;
        private double sharedBlockMs;
        private long openedAt;
        private bool monitor;

        public void Start(LatencyMode options, float requestedPeriodMs, long now)
        {
            bool asioFallback = (options & LatencyMode.AsioOutput) != 0;
            bool compare = !asioFallback && (options & LatencyMode.NegotiateOutput) != 0;
            bool shortPeriod = (options & LatencyMode.AudioBuffer) != 0;
            monitor = compare || shortPeriod || asioFallback;

            // With zero buffer, BASSWASAPI rounds the shared period up to the supported
            // engine granularity. Keep the framework's minimum request for stock.
            float period = shortPeriod ? requestedPeriodMs / 1000f : float.Epsilon;

            // A missing ASIO DLL or driver need not interrupt a working shared
            // stream. Cancel a pending comparison before it can take exclusive control.
            if (asioFallback && !IsExclusive && Current != null && sharedPeriod == period)
            {
                openedAt = now; // Stock playback may have been running without measurements.
                if (Current.Mode != OutputMode.SharedRecovery)
                    Current.Mode = OutputMode.Shared;
                return;
            }

            sharedPeriod = period;
            startShared(compare ? OutputMode.Comparing : OutputMode.Shared, now);
        }

        public void DeviceChanged(int index, bool defaultChanged, long now)
        {
            if (Current == null || (defaultChanged ? !followingDefault : Current.Endpoint.Device != index))
                return;

            startShared(monitor ? OutputMode.SharedRecovery : OutputMode.Shared, now);
        }

        private void startShared(OutputMode mode, long now)
        {
            openedAt = now;
            sharedQueueMs = 0;
            followingDefault = device == -1;
            Current = mode == OutputMode.SharedRecovery ? null : open(new WasapiRequest(device, mode, sharedPeriod));
            if (Current != null)
                return;

            // A failed init, mixer creation or start must all get the same fallback.
            Current = open(new WasapiRequest(device, OutputMode.SharedRecovery, 0));
            if (Current == null && !followingDefault)
            {
                followingDefault = true;
                Current = open(new WasapiRequest(-1, OutputMode.SharedRecovery, 0));
            }
        }

        public void Update(long now, bool playing)
        {
            if (!monitor || Current is not { } output)
                return;

            var block = output.Snapshot;
            if (output.RecoveryRequested || now - Math.Max(openedAt, block.StartTicks) > 2 * Stopwatch.Frequency)
            {
                // If even default-period WASAPI has stalled, let the audio thread
                // resume ordinary BASS playback instead of endlessly reopening it.
                if (output.Mode == OutputMode.SharedRecovery)
                    Current = null;
                else
                    startShared(OutputMode.SharedRecovery, now);
                return;
            }

            // A sustained period change or gap invalidates the pinned queue.
            if (output.Mode == OutputMode.Exclusive && !block.Ready)
            {
                output.Mode = OutputMode.Comparing;
                openedAt = now;
            }

            if (output.Mode != OutputMode.Comparing)
                return;

            if (!block.Ready || output.DetectedPeriodMs is not double periodMs)
            {
                if (now - openedAt < 5 * Stopwatch.Frequency)
                    return;
                unverified(output, now);
                return;
            }

            // BASS_DATA_AVAILABLE is read before writing this block and can include
            // driver delay. Compare first-frame latency directly, never add the device
            // buffer or another engine period. A zero reading cannot establish a win.
            var endpoint = output.Endpoint;
            if (block.PaddingMs <= 0 || string.IsNullOrEmpty(endpoint.Id) || endpoint.Device < 0)
            {
                unverified(output, now);
                return;
            }

            if (IsExclusive)
            {
                const double margin_ms = 0.5;
                // A new hit can just miss a callback. Reject a longer callback interval
                // if the extra wait could consume the entire improvement.
                double extraWait = Math.Max(0, periodMs - sharedBlockMs);
                if (block.PaddingMs + margin_ms + extraWait < sharedQueueMs)
                    output.Mode = OutputMode.Exclusive;
                else
                    startShared(OutputMode.SharedSlower, now);
                return;
            }

            if (playing)
                return;

            if (!float.IsFinite(endpoint.MinimumPeriod) || endpoint.MinimumPeriod <= 0)
            {
                output.Mode = OutputMode.SharedUnverified;
                return;
            }

            // Event-driven exclusive uses Buffer for each of its two alternating
            // buffers and ignores Period. Pin even a default request to this endpoint.
            float buffer = Math.Max(endpoint.MinimumPeriod, sharedPeriod);
            openedAt = now;
            sharedQueueMs = block.PaddingMs;
            sharedBlockMs = periodMs;
            Current = open(new WasapiRequest(endpoint.Device, OutputMode.Comparing, 0, buffer));
            if (Current == null)
                startShared(OutputMode.SharedRefused, now);
            else if (Current.Endpoint.Id != endpoint.Id || Current.Endpoint.Device != endpoint.Device)
                startShared(OutputMode.SharedUnverified, now);
        }

        private void unverified(OutputTimeline output, long now)
        {
            if (IsExclusive)
                startShared(OutputMode.SharedUnverified, now);
            else
                output.Mode = OutputMode.SharedUnverified;
        }
    }
}
