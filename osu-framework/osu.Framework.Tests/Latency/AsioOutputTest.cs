// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using ManagedBass;
using ManagedBass.Mix;
using NUnit.Framework;
using osu.Framework.Audio.Mixing.Bass;
using osu.Framework.Latency;
using osu.Framework.Tests.Audio;

namespace osu.Framework.Tests.Latency
{
    [TestFixture]
    public class AsioOutputTest
    {
        [TestCase(0x01040100u, false)]
        [TestCase(0x01040200u, false)]
        [TestCase(0x01040300u, true)]
        [TestCase(0x01040301u, true)]
        [TestCase(0x01050000u, false)]
        public void RequiresCompatibleThreadedTeardown(uint version, bool expected) =>
            Assert.That(BassAsioDriver.SupportsVersion(version), Is.EqualTo(expected));

        [Test]
        public void DriverInfoUsesFixedAnsiNameEvenWithUnicodeDeviceNames()
        {
            int[] fields = [0, 0, 0, 0, 0, 0, 0, 0, 123, 4, 2, 64, 1024, 128, -1, 1];
            var info = MemoryMarshal.Read<AsioInfo>(MemoryMarshal.AsBytes(fields.AsSpan()));
            Assert.That(Marshal.SizeOf<AsioInfo>(), Is.EqualTo(64));
            Assert.That(info.Outputs, Is.EqualTo(2));
            Assert.That(info.Minimum, Is.EqualTo(64));
            Assert.That(info.Maximum, Is.EqualTo(1024));
            Assert.That(info.Preferred, Is.EqualTo(128));
            Assert.That(info.Granularity, Is.EqualTo(-1));
        }

        [TestCase(0, -1, -1)]
        [TestCase(64, -1, 64)]
        [TestCase(128, 0, 128)]
        [TestCase(160, 32, 160)]
        [TestCase(192, -1, 0)]
        [TestCase(129, 32, 0)]
        [TestCase(256, 0, 0)]
        [TestCase(32, -1, 0)]
        [TestCase(2048, -1, 0)]
        [TestCase(-1, -1, 0)]
        public void OnlyDriverSupportedLengthsReachStart(int requested, int granularity, int expected)
        {
            var driver = new FakeDriver();
            driver.Info.Granularity = granularity;
            using var output = driver.CreateOutput();
            Assert.That(open(output, frames: requested), Is.EqualTo(expected != 0));
            Assert.That(driver.StartFrames, Is.EqualTo(expected));
        }

        [Test]
        public void DriverDefaultCanBeNonPowerOfTwo()
        {
            var driver = new FakeDriver { Info = new AsioInfo { Outputs = 12, Minimum = 48, Preferred = 48, Maximum = 2048, Granularity = -1 } };
            using var output = driver.CreateOutput();
            Assert.That(open(output), Is.True);
            Assert.That(driver.StartFrames, Is.EqualTo(-1));
            Assert.That(driver.Render(48), Is.EqualTo(48 * 8));
            Assert.That(output.BufferSizes, Does.Contain(48));
            Assert.That(output.BufferSizes, Does.Not.Contain(96));
        }

        [Test]
        public void UnsupportedRequestStillOffersSupportedAlternatives()
        {
            var driver = new FakeDriver();
            using var output = driver.CreateOutput();
            Assert.That(open(output, frames: 192), Is.False);
            Assert.That(output.BufferSizes, Is.EqualTo(new[] { 64, 128, 256, 512, 1024 }));
            Assert.That(driver.StartFrames, Is.Zero);
        }

        [Test]
        public void SteppedChoicesIncludeUnusualDriverLengthsAndAValidRequest()
        {
            var driver = new FakeDriver();
            driver.Info = new AsioInfo { Outputs = 2, Minimum = 40, Preferred = 88, Maximum = 232, Granularity = 24 };
            using var output = driver.CreateOutput();
            Assert.That(open(output, frames: 184), Is.True);
            Assert.That(output.BufferSizes, Is.EqualTo(new[] { 40, 64, 88, 184, 232 }));
        }

        [Test]
        public void FixedDriverOffersOnlyItsPreferredSize()
        {
            var driver = new FakeDriver();
            driver.Info.Granularity = 0;
            using var output = driver.CreateOutput();
            Assert.That(open(output), Is.True);
            Assert.That(output.BufferSizes, Is.EqualTo(new[] { 128 }));
        }

        [Test]
        [NonParallelizable]
        public void PickerSnapshotsRemainStableUntilTheNextDriverAttempt()
        {
            var driver = new FakeDriver();
            using var output = driver.CreateOutput();
            Assert.That(open(output), Is.True);
            try
            {
                AsioSettings.SetDevices(driver.Devices, output.BufferSizes);
                var sizes = AsioSettings.BufferSizes;
                Assert.That(sizes, Is.Not.Empty);
                driver.Render();
                Assert.That(AsioSettings.BufferSizes, Is.SameAs(sizes));

                var nextDriver = new FakeDriver();
                using var missing = nextDriver.CreateOutput();
                Assert.That(open(missing, "Missing"), Is.False);
                AsioSettings.SetDevices(nextDriver.Devices, missing.BufferSizes);
                Assert.That(AsioSettings.BufferSizes, Is.Empty);
                Assert.That(sizes, Is.Not.Empty);
            }
            finally
            {
                AsioSettings.ClearDevices();
            }

            Assert.That(AsioSettings.DeviceNames, Is.Empty);
            Assert.That(AsioSettings.BufferSizes, Is.Empty);
        }

        [Test]
        public void FirstAvailableUsesTheActualDeviceAndPostStartLatencyOnce()
        {
            var driver = new FakeDriver();
            using var output = driver.CreateOutput();
            Assert.That(open(output), Is.True);
            Assert.That(driver.Selection, Is.EqualTo(-1));
            Assert.That(output.Status, Does.Contain("Interface"));
            Assert.That(driver.Render(), Is.EqualTo(128 * 8));
            Assert.That(output.Timeline.Mode, Is.EqualTo(OutputMode.Asio));
            Assert.That(output.Timeline.Frequency, Is.EqualTo(48000));
            Assert.That(output.Timeline.Snapshot.PaddingMs, Is.EqualTo(5));
            Assert.That(output.Timeline.PlatformOffset(LatencyMode.DeviceDelay | LatencyMode.FrameTimeline), Is.EqualTo(-5));
        }

        [Test]
        public void AsioOnlyUsesReportedDelayWithoutAWasapiOffset()
        {
            var driver = new FakeDriver();
            using var output = driver.CreateOutput();
            Assert.That(open(output), Is.True);
            for (int i = 0; i < 8; i++)
                driver.Render();

            const LatencyMode requested = LatencyMode.AsioOutput;
            const double block = 128.0 / 48;
            Assert.That(output.Timeline.QueueEstimate(requested), Is.EqualTo(5));
            Assert.That(output.Timeline.PlatformOffset(requested), Is.EqualTo(-5 - block * 0.5).Within(.0001));
            Assert.That(output.Timeline.PlatformOffset(requested | LatencyMode.DetectPeriod), Is.EqualTo(-5 - block * 0.5).Within(.0001));
            Assert.That(output.Timeline.PlatformOffset(requested | LatencyMode.FrameTimeline), Is.EqualTo(-5));
            Assert.That(output.Timeline.PlatformOffset(requested | LatencyMode.DeviceDelay | LatencyMode.FrameTimeline), Is.EqualTo(-5));
            Assert.That(new OutputTimeline(48000, 2).PlatformOffset(requested), Is.Null);
        }

        [TestCase(44100, 12, 48)]
        [TestCase(48000, 12, 48)]
        [TestCase(48000, 12, 64)]
        [TestCase(96000, 8, 96)]
        [TestCase(192000, 6, 192)]
        public void BabyfaceLayoutUsesSelectedPairAndDriverDelay(int rate, int channels, int frames)
        {
            var driver = new FakeDriver { Rate = rate, Latency = frames + 32 };
            driver.Info = new AsioInfo { Outputs = channels, Minimum = frames, Preferred = frames, Maximum = frames };
            using var output = driver.CreateOutput();
            Assert.That(output.TryStart(new AsioRequest("Interface", 0, 0, 1), hz => hz == rate ? 42 : 0, () => true), Is.True);
            Assert.That(output.OutputPairCount, Is.EqualTo(channels / 2));
            Assert.That(driver.FirstChannel, Is.EqualTo(2));
            Assert.That(output.Status, Does.Contain("Out 3/4"));
            Assert.That(output.BufferSizes, Is.EqualTo(new[] { frames }));
            Assert.That(driver.Render(frames), Is.EqualTo(frames * 8));
            Assert.That(output.Timeline.Snapshot.BlockMs, Is.EqualTo(frames * 1000.0 / rate).Within(.00001));
            Assert.That(output.Timeline.PlatformOffset(LatencyMode.AsioOutput | LatencyMode.FrameTimeline),
                Is.EqualTo(-driver.Latency * 1000.0 / rate).Within(.00001));
            Assert.That(driver.RenderFrom(0, frames), Is.Zero);
            Assert.That(output.RecoveryRequested(Stopwatch.GetTimestamp()), Is.True);
        }

        [TestCase(2, 1)]
        [TestCase(3, 1)]
        [TestCase(6, 5)]
        [TestCase(12, -1)]
        [TestCase(12, int.MaxValue)]
        public void MissingOutputPairNeverStartsTheFirstPairInstead(int outputs, int pair)
        {
            var driver = new FakeDriver();
            driver.Info.Outputs = outputs;
            using var output = driver.CreateOutput();
            Assert.That(output.TryStart(new AsioRequest("Interface", 0, 0, pair), _ => 42, () => true), Is.False);
            Assert.That(output.OutputPairCount, Is.EqualTo(outputs / 2));
            Assert.That(driver.FirstChannel, Is.EqualTo(-1));
            Assert.That(driver.StartFrames, Is.Zero);
        }

        [TestCase(128, 0, 48000)]
        [TestCase(48, 1, 48000)]
        [TestCase(48, 1, 44100)]
        [TestCase(64, 1, 44100)]
        [NonParallelizable]
        public void FirstCallbackPullsTheLiveVoiceAlongsidePreparedMusic(int frames, int pair, int rate)
        {
            using var noSound = new BassTestComponents();
            noSound.RunOnAudioThread(() =>
            {
                const int bytesPerFrame = 2 * sizeof(short);
                int outputBytes = frames * 2 * sizeof(float);
                const BassFlags flags = BassFlags.Decode | BassFlags.MixerNonStop;
                int mixer = BassMix.CreateMixerStream(48000, 2, flags | BassFlags.Float);
                int music = BassMix.CreateMixerStream(rate, 2, flags | BassFlags.MixerPositionEx);
                int samples = BassMix.CreateMixerStream(rate, 2, flags);
                int voice = Bass.CreateStream(rate, 2, BassFlags.Decode, StreamProcedureType.Push);
                var buffer = Marshal.AllocHGlobal(outputBytes);
                try
                {
                    using var queue = PreparedMusic.Create(music, mixer, rate);
                    Assert.That(queue!.Fill(30), Is.True);
                    int prepared = queue.QueuedBytes;
                    Assert.That(prepared, Is.GreaterThan(frames * bytesPerFrame));
                    Assert.That(BassMix.MixerAddChannel(mixer, samples, BassFlags.MixerChanNoRampin), Is.True);
                    var driver = new FakeDriver();
                    driver.Info = new AsioInfo { Outputs = 12, Minimum = 48, Preferred = frames, Maximum = 2048, Granularity = 16 };
                    using var output = new AsioOutput(driver, (handle, data, length) => Bass.ChannelGetData(handle, data, length));
                    Assert.That(output.TryStart(new AsioRequest("Interface", frames, 0, pair), _ => mixer, () => true), Is.True);
                    Assert.That(driver.FirstChannel, Is.EqualTo(pair * 2));

                    var silence = new byte[frames * bytesPerFrame * 4];
                    Assert.That(Bass.StreamPutData(voice, silence, silence.Length), Is.EqualTo(silence.Length));
                    Assert.That(BassMix.MixerAddChannel(samples, voice, BassFlags.MixerChanNoRampin), Is.True);
                    Assert.That(driver.Render(frames, buffer), Is.EqualTo(outputBytes));
                    long consumed = BassMix.ChannelGetPosition(voice);
                    Assert.That(consumed, Is.GreaterThan(0));
                    Assert.That(prepared - queue.QueuedBytes, Is.EqualTo(consumed).Within(bytesPerFrame));
                    if (rate == 48000)
                        Assert.That(consumed, Is.EqualTo(frames * bytesPerFrame).Within(bytesPerFrame));
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                    Bass.StreamFree(voice);
                    Bass.StreamFree(samples);
                    Bass.StreamFree(music);
                    Bass.StreamFree(mixer);
                }
            });
        }

        [NonParallelizable]
        [TestCase(4096, 48000)]
        [TestCase(8192, 44100)]
        public void LargeDriverBlockCannotDrainPreparedMusic(int frames, int driverRate)
        {
            using var noSound = new BassTestComponents();
            noSound.RunOnAudioThread(() =>
            {
                const int rate = 44100;
                const BassFlags flags = BassFlags.Decode | BassFlags.MixerNonStop;
                int mixer = BassMix.CreateMixerStream(driverRate, 2, flags | BassFlags.Float);
                int music = BassMix.CreateMixerStream(rate, 2, flags | BassFlags.MixerPositionEx);
                int bytes = frames * 2 * sizeof(float);
                nint buffer = Marshal.AllocHGlobal(bytes);
                try
                {
                    using var queue = PreparedMusic.Create(music, mixer, rate);
                    var driver = new FakeDriver { Rate = driverRate, Latency = frames + 32 };
                    driver.Info = new AsioInfo { Outputs = 4, Minimum = frames, Preferred = frames, Maximum = frames };
                    using var output = new AsioOutput(driver, (handle, data, length) => Bass.ChannelGetData(handle, data, length));
                    Assert.That(output.TryStart(new AsioRequest("Interface", 0, 0, 1), _ => mixer, () => true), Is.True);
                    for (int i = 0; i < 3; i++)
                    {
                        Assert.That(queue!.FillForOutput(output.Timeline), Is.True);
                        int before = queue.QueuedBytes;
                        Assert.That(driver.Render(frames, buffer), Is.EqualTo(bytes));
                        Assert.That(queue.QueuedBytes, Is.Positive, "A nonstop mixer can hide an underrun by padding with silence");
                        Assert.That(before, Is.GreaterThan(queue.QueuedBytes));
                    }
                    queue!.Clear();
                    Assert.That(queue.QueuedBytes, Is.Zero);
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                    Bass.StreamFree(music);
                    Bass.StreamFree(mixer);
                }
            });
        }

        [Test]
        public void NamedDriverMustStillMatchAfterInitialisation()
        {
            var driver = new FakeDriver();
            using var output = driver.CreateOutput();
            Assert.That(output.TryStart(new AsioRequest("Missing", 0, 0), _ => 42, () => true,
                () => Assert.Fail("Released shared audio for an absent driver")), Is.False);
            Assert.That(driver.Selection, Is.Null);
            Assert.That(open(output, "Other"), Is.False);
            Assert.That(driver.Selection, Is.Zero);
            Assert.That(driver.StartFrames, Is.Zero);
        }

        [TestCase(1, 48000, 240)]
        [TestCase(2, double.NaN, 240)]
        [TestCase(2, 0, 240)]
        [TestCase(2, 48000, -1)]
        [TestCase(2, 48000, 0)]
        [TestCase(2, 48000, 24001)]
        public void InvalidFormatOrLatencyReleasesTheDriver(int channels, double rate, int latency)
        {
            var driver = new FakeDriver { Rate = rate, Latency = latency };
            driver.Info.Outputs = channels;
            using (var output = driver.CreateOutput())
            {
                Assert.That(open(output), Is.False);
                Assert.That(output.BufferSizes, Is.Empty);
            }
            Assert.That(driver.Disposed, Is.True);
        }

        [Test]
        public void PlaybackCanCancelTheAttemptBeforeStart()
        {
            var driver = new FakeDriver();
            using var output = driver.CreateOutput();
            Assert.That(output.TryStart(new AsioRequest("Interface", 0, 0), _ => 42, () => driver.Selection == null), Is.False);
            Assert.That(driver.StartFrames, Is.Zero);
        }

        [Test]
        public void StartupCallbackIsSilentAndAChangedBlockRequestsRecovery()
        {
            var driver = new FakeDriver();
            using var output = driver.CreateOutput();
            Assert.That(open(output), Is.True);
            Assert.That(driver.StartupResult, Is.Zero);
            Assert.That(driver.Render(256), Is.Zero);
            Assert.That(output.RecoveryRequested(0), Is.True);
        }

        [Test]
        public void ResetAndStaleCallbacksAreConfinedToTheirSession()
        {
            var old = new FakeDriver();
            using (var first = old.CreateOutput())
            {
                Assert.That(open(first), Is.True);
                old.Notify();
                Assert.That(first.RecoveryRequested(Stopwatch.GetTimestamp()), Is.True);
                Assert.That(old.Render(), Is.Zero);
            }

            var driver = new FakeDriver();
            using var second = driver.CreateOutput();
            Assert.That(open(second), Is.True);
            old.Notify();
            Assert.That(old.Render(), Is.Zero);
            Assert.That(second.RecoveryRequested(0), Is.False);
            Assert.That(second.RecoveryRequested(Stopwatch.GetTimestamp() + 3 * Stopwatch.Frequency), Is.True);
        }

        [Test]
        public void RepeatedShortMixesRequestRecovery()
        {
            var driver = new FakeDriver();
            using var output = new AsioOutput(driver, (_, _, _) => -1);
            Assert.That(open(output), Is.True);
            for (int i = 0; i < 3; i++)
                Assert.That(driver.Render(), Is.Zero);
            Assert.That(output.RecoveryRequested(Stopwatch.GetTimestamp()), Is.True);
        }

        [Test]
        public void FailingAsioOptInLeavesAnExistingSharedStreamRunning()
        {
            var shared = new WasapiOutput(-1, request => new OutputTimeline(48000, 2) { Mode = request.Mode });
            shared.Start(LatencyMode.NegotiateOutput, 1, 0);
            var existing = shared.Current;
            long now = 5 * Stopwatch.Frequency;
            shared.Start(LatencyMode.NegotiateOutput | LatencyMode.AsioOutput, 1, now);
            shared.Update(now, false);
            Assert.That(shared.Current, Is.SameAs(existing));
            Assert.That(shared.Current!.Mode, Is.EqualTo(OutputMode.Shared));
        }

        [Test]
        public void AsioFallbackNeverTakesExclusiveControl()
        {
            int attempts = 0;
            var shared = new WasapiOutput(-1, request =>
            {
                attempts++;
                Assert.That(request.Exclusive, Is.False);
                return new OutputTimeline(48000, 2) { Mode = request.Mode, Endpoint = new WasapiEndpoint(1, "speakers", .002f) };
            });
            long now = Stopwatch.Frequency;
            shared.Start(LatencyMode.NegotiateOutput | LatencyMode.AsioOutput, 1, now);
            Assert.That(shared.Current!.Mode, Is.EqualTo(OutputMode.Shared));
            shared.Update(now + 3 * Stopwatch.Frequency, false);
            Assert.That(attempts, Is.EqualTo(2));
            Assert.That(shared.Current!.Mode, Is.EqualTo(OutputMode.SharedRecovery));
        }

        private static bool open(AsioOutput output, string name = "", int frames = 0) =>
            output.TryStart(new AsioRequest(name, frames, 0), rate => rate == 48000 ? 42 : 0, () => true);

        private sealed class FakeDriver : IAsioDriver
        {
            public string[] Devices => ["Other", "Interface"];
            public int? Selection;
            public int Device => 1;
            public double Rate { get; set; } = 48000;
            public int Latency = 240;
            public int OutputLatency => StartFrames != 0 ? Latency : -1;
            public int StartFrames;
            public int StartupResult = -1;
            public bool Disposed;
            public AsioInfo Info = new AsioInfo { Outputs = 2, Minimum = 64, Maximum = 1024, Preferred = 128, Granularity = -1 };
            private AsioProcedure render = null!;
            private AsioNotification notify = null!;

            public bool Init(int device)
            {
                Selection = device;
                return true;
            }

            public AsioInfo GetInfo() => Info;

            public int FirstChannel = -1;

            public bool EnableStereo(int firstChannel, AsioProcedure callback, AsioNotification notification)
            {
                FirstChannel = firstChannel;
                render = callback;
                notify = notification;
                return true;
            }

            public bool Start(int frames)
            {
                StartFrames = frames;
                StartupResult = Render();
                return true;
            }

            public AsioOutput CreateOutput() => new AsioOutput(this, (handle, _, length) => handle == 42 ? length : -1);
            public int Render(int frames = 128) => Render(frames, 1);
            public int Render(int frames, nint buffer) => render(0, FirstChannel, buffer, frames * 8, 0);
            public int RenderFrom(int channel, int frames) => render(0, channel, 1, frames * 8, 0);
            public void Notify() => notify(1, 0);
            public void Dispose() => Disposed = true;
        }
    }
}
