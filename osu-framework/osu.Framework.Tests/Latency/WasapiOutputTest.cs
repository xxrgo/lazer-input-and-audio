// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using ManagedBass;
using ManagedBass.Wasapi;
using NUnit.Framework;
using osu.Framework.Latency;

namespace osu.Framework.Tests.Latency
{
    [TestFixture]
    public class WasapiOutputTest
    {
        private readonly List<WasapiRequest> requests = new List<WasapiRequest>();
        private WasapiOutput output = null!;
        private WasapiEndpoint endpoint;
        private int failures;
        private long now;

        [SetUp]
        public void SetUp()
        {
            requests.Clear();
            failures = 0;
            now = Stopwatch.Frequency;
            endpoint = new WasapiEndpoint(7, "speakers", .003f);
            output = new WasapiOutput(-1, open);
        }

        private OutputTimeline? open(WasapiRequest request)
        {
            requests.Add(request);
            if (failures > 0)
            {
                failures--;
                return null;
            }

            return new OutputTimeline(48000, 2) { Endpoint = endpoint, Mode = request.Mode };
        }

        private void settle(int queueFrames, int periodFrames = 240, bool playing = false)
        {
            for (int i = 0; i < 128; i++)
            {
                now += periodFrames * Stopwatch.Frequency / 48000;
                output.Current!.Submit(now, periodFrames * 8, queueFrames * 8);
            }

            output.Update(now, playing);
        }

        [Test]
        public void BindingReadsNativePeriodUnitsAndModeFlags()
        {
            // BASS_WASAPI_DEVICEINFO starts with two pointers, type and flags,
            // then two single-precision periods in seconds. No native calls.
            var device = new byte[IntPtr.Size * 2 + 24];
            int fields = 2 * IntPtr.Size;
            BitConverter.TryWriteBytes(device.AsSpan(fields + 4), 3); // enabled and default
            BitConverter.TryWriteBytes(device.AsSpan(fields + 8), .003f);
            BitConverter.TryWriteBytes(device.AsSpan(fields + 12), .01f);
            var endpoint = MemoryMarshal.Read<WasapiDeviceInfo>(device);
            Assert.That(endpoint.IsDefault && endpoint.IsEnabled, Is.True);
            Assert.That(endpoint.IsInput || endpoint.IsLoopback, Is.False);
            Assert.That(endpoint.MinimumUpdatePeriod, Is.EqualTo(.003).Within(.000001));
            Assert.That(endpoint.DefaultUpdatePeriod, Is.EqualTo(.01).Within(.000001));

            // BASS_WASAPI_INFO contains eight DWORDs.
            int[] format = [0x10 | 1, 48000, 2, 0, 3840, 0, 0, 0];
            var outputInfo = MemoryMarshal.Read<WasapiInfo>(MemoryMarshal.AsBytes(format.AsSpan()));
            Assert.That(outputInfo.IsExclusive && outputInfo.IsEventDriven, Is.True);
            Assert.That(outputInfo.Frequency, Is.EqualTo(48000));
            Assert.That(outputInfo.Channels, Is.EqualTo(2));
            Assert.That((int)WasapiNotificationType.Fail, Is.EqualTo(0x100));
        }

        [Test]
        public void StockAndShortPeriodNeverTakeExclusiveControl()
        {
            output.Start(LatencyMode.Stock, 1, now);
            settle(480);
            Assert.That(requests[0].Period, Is.EqualTo(float.Epsilon));
            output.Start(LatencyMode.AudioBuffer, 2, now);
            settle(480);
            Assert.That(requests[1].Period, Is.EqualTo(.002f));
            Assert.That(requests, Has.Count.EqualTo(2));
            Assert.That(requests.TrueForAll(r => !r.Exclusive), Is.True);
        }

        [Test]
        public void StockNotificationsRetainSharedSelectionAndMinimumPeriod()
        {
            output.Start(LatencyMode.Stock, 1, now);
            endpoint = new WasapiEndpoint(8, "headphones", .005f);
            output.DeviceChanged(8, true, now);
            output.DeviceChanged(7, false, now);
            Assert.That(requests, Has.Count.EqualTo(2));
            Assert.That(requests[1], Is.EqualTo(new WasapiRequest(-1, OutputMode.Shared, float.Epsilon)));

            output = new WasapiOutput(8, open);
            output.Start(LatencyMode.Stock, 1, now);
            output.DeviceChanged(7, true, now);
            output.DeviceChanged(8, false, now);
            Assert.That(requests, Has.Count.EqualTo(4));
            Assert.That(requests[^1], Is.EqualTo(new WasapiRequest(8, OutputMode.Shared, float.Epsilon)));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void RejectedExclusiveBufferRetriesTheReportedDefaultOnlyOnce(bool succeeds)
        {
            var request = new WasapiRequest(7, OutputMode.Comparing, 0, .003f);
            var buffers = new List<float>();
            bool result = request.TryInitialise(.01f, buffer =>
            {
                buffers.Add(buffer);
                return succeeds && buffer == .01f ? (true, Errors.OK) : (false, (Errors)5001);
            });

            Assert.That(buffers, Is.EqualTo(new[] { .003f, .01f }));
            Assert.That(result, Is.EqualTo(succeeds));
        }

        [TestCase(0f, .01f, 5001)] // shared
        [TestCase(.003f, .01f, 46)] // busy
        [TestCase(.003f, .01f, 5003)] // access denied
        [TestCase(.003f, .003f, 5001)]
        [TestCase(.003f, .002f, 5001)]
        [TestCase(.003f, .1f, 5001)]
        [TestCase(.003f, float.NaN, 5001)]
        public void NoExclusiveRetryForOtherErrorsOrUnsuitablePeriods(float buffer, float defaultPeriod, int error)
        {
            var request = new WasapiRequest(7, OutputMode.Comparing, 0, buffer);
            int attempts = 0;
            bool result = request.TryInitialise(defaultPeriod, _ =>
            {
                attempts++;
                return (false, (Errors)error);
            });

            Assert.That(result, Is.False);
            Assert.That(attempts, Is.EqualTo(1));
        }

        [Test]
        public void MeasureSameEndpointAndReturnToStockLive()
        {
            output.Start(LatencyMode.NegotiateOutput, 1, now);
            settle(480, playing: true);
            Assert.That(requests, Has.Count.EqualTo(1));
            output.Update(now, false);
            Assert.That(requests[1].Device, Is.EqualTo(7));
            Assert.That(requests[1].Period, Is.Zero);
            Assert.That(requests[1].Buffer, Is.EqualTo(.003f));
            Assert.That(output.Current!.Mode, Is.EqualTo(OutputMode.Comparing));
            settle(144, 144);
            Assert.That(output.Current!.Mode, Is.EqualTo(OutputMode.Exclusive));
            Assert.That(output.Current.PlatformOffset(LatencyMode.DeviceDelay | LatencyMode.FrameTimeline), Is.EqualTo(-3));

            output.Start(LatencyMode.Stock, 1, now);
            Assert.That(requests[^1].Device, Is.EqualTo(-1));
            Assert.That(requests[^1].Exclusive, Is.False);
            Assert.That(output.Current!.Mode, Is.EqualTo(OutputMode.Shared));
            Assert.That(output.Current.Snapshot.Ready, Is.False);
        }

        [TestCase(0, OutputMode.SharedUnverified)]
        [TestCase(216, OutputMode.SharedSlower)] // exactly 0.5 ms faster is within the noise margin.
        [TestCase(300, OutputMode.SharedSlower)]
        [TestCase(180, OutputMode.Exclusive)]
        public void OnlyAMeasuredImprovementWins(int exclusiveQueue, OutputMode result)
        {
            output.Start(LatencyMode.NegotiateOutput | LatencyMode.AudioBuffer, 5, now);
            settle(240);
            Assert.That(requests[1].Buffer, Is.EqualTo(.005f));
            settle(exclusiveQueue);
            Assert.That(output.Current!.Mode, Is.EqualTo(result));
            Assert.That(requests[^1].Exclusive, Is.EqualTo(result == OutputMode.Exclusive));
        }

        [Test]
        public void LongerCallbackWaitCanEraseTheQueueAdvantage()
        {
            output.Start(LatencyMode.NegotiateOutput, 1, now);
            settle(240, 144);
            settle(144, 480);
            Assert.That(output.Current!.Mode, Is.EqualTo(OutputMode.SharedSlower));
        }

        [Test]
        public void RefusalDoesNotRepeatUntilAnotherOptIn()
        {
            output.Start(LatencyMode.NegotiateOutput | LatencyMode.AudioBuffer, 2, now);
            failures = 1;
            settle(480);
            Assert.That(output.Current!.Mode, Is.EqualTo(OutputMode.SharedRefused));
            Assert.That(requests[^1].Period, Is.EqualTo(.002f));
            settle(480);
            Assert.That(requests, Has.Count.EqualTo(3));
        }

        [Test]
        public void ExplicitEndpointIgnoresUnrelatedChangesAndFallsBackWhenLost()
        {
            output = new WasapiOutput(7, open);
            output.Start(LatencyMode.NegotiateOutput, 1, now);
            settle(480);
            settle(144);
            output.DeviceChanged(12, true, now);
            output.DeviceChanged(12, false, now);
            Assert.That(requests, Has.Count.EqualTo(2));
            failures = 1;
            endpoint = new WasapiEndpoint(12, "headset", .01f);
            output.DeviceChanged(7, false, now);
            Assert.That(requests[^1].Device, Is.EqualTo(-1));
            Assert.That(output.Current!.Mode, Is.EqualTo(OutputMode.SharedRecovery));
            Assert.That(output.Current.Snapshot.Ready, Is.False);
        }

        [Test]
        public void InterruptedTrialReleasesExclusiveAndFollowsNewDefault()
        {
            output.Start(LatencyMode.NegotiateOutput, 1, now);
            settle(480);
            endpoint = new WasapiEndpoint(8, "headset", .004f);
            output.DeviceChanged(8, true, now);
            Assert.That(output.IsExclusive, Is.False);
            Assert.That(requests[^1].Device, Is.EqualTo(-1));
            Assert.That(output.Current!.Mode, Is.EqualTo(OutputMode.SharedRecovery));
            settle(480);
            Assert.That(requests, Has.Count.EqualTo(3));
        }

        [Test]
        public void UnreadableExclusiveMeasurementExpiresEvenWithCallbacks()
        {
            output.Start(LatencyMode.NegotiateOutput, 1, now);
            settle(480);
            for (int i = 0; i < 9; i++)
                settle(-1);
            Assert.That(output.Current!.Mode, Is.EqualTo(OutputMode.SharedUnverified));
            Assert.That(requests[^1].Exclusive, Is.False);
        }

        [Test]
        public void DenialAndFailedSharedReopenFallBackToDefaultPeriod()
        {
            output.Start(LatencyMode.NegotiateOutput, 1, now);
            failures = 2;
            settle(480);
            Assert.That(requests[1].Exclusive, Is.True);
            Assert.That(requests[2].Exclusive, Is.False);
            Assert.That(requests[3].Period, Is.Zero);
            Assert.That(output.Current!.Mode, Is.EqualTo(OutputMode.SharedRecovery));
            settle(480);
            Assert.That(requests, Has.Count.EqualTo(4));
        }

        [Test]
        public void UnresponsiveSharedFallbackYieldsToBassAndAllowsALaterRetry()
        {
            output.Start(LatencyMode.NegotiateOutput, 1, now);
            output.Update(now += Stopwatch.Frequency * 3, false);
            Assert.That(output.Current!.Mode, Is.EqualTo(OutputMode.SharedRecovery));
            output.Update(now += Stopwatch.Frequency * 3, false);
            Assert.That(output.Current, Is.Null);
            Assert.That(requests, Has.Count.EqualTo(2));
            output.Start(LatencyMode.Stock, 1, now);
            Assert.That(output.Current!.Mode, Is.EqualTo(OutputMode.Shared));
        }

        [Test]
        public void MissingBaselineNeverTakesTheDevice()
        {
            output.Start(LatencyMode.NegotiateOutput, 1, now);
            settle(-1);
            now += Stopwatch.Frequency * 6;
            output.Current!.Submit(now, 1920, -1);
            output.Update(now, false);
            Assert.That(requests, Has.Count.EqualTo(1));
            Assert.That(output.Current!.Mode, Is.EqualTo(OutputMode.SharedUnverified));
        }

        [Test]
        public void NeverCompareAcrossEndpoints()
        {
            output.Start(LatencyMode.NegotiateOutput, 1, now);
            endpoint = new WasapiEndpoint(7, "headphones", .003f);
            settle(480);
            Assert.That(output.Current!.Mode, Is.EqualTo(OutputMode.SharedUnverified));
            Assert.That(requests[^1].Exclusive, Is.False);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void DeadOrUnstableExclusiveRecoversOnce(bool stalled)
        {
            output.Start(LatencyMode.NegotiateOutput, 1, now);
            settle(480);
            settle(144);
            if (stalled)
                now += Stopwatch.Frequency * 6;
            else
            {
                for (int i = 0; i < 3; i++)
                    output.Current!.NoteFault(now);
            }

            output.Update(now, false);
            Assert.That(output.Current!.Mode, Is.EqualTo(OutputMode.SharedRecovery));
            Assert.That(requests[^1].Period, Is.Zero);
            settle(480);
            Assert.That(requests, Has.Count.EqualTo(3));
        }
    }
}
