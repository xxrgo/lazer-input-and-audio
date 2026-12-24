// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using System.Diagnostics;
using System.IO;
using ManagedBass;
using NUnit.Framework;
using osu.Framework.Audio.Mixing.Bass;
using osu.Framework.Audio.Sample;
using osu.Framework.Latency;
using osu.Framework.Tests.Audio;

namespace osu.Framework.Tests.Latency
{
    [TestFixture]
    [NonParallelizable]
    public class SamplePreparationTest
    {
        private LatencyMode previous;

        [SetUp]
        public void SetUp()
        {
            previous = LatencyLab.Mode;
            LatencyLab.Configure(LatencyMode.PreloadSamples);
        }

        [TearDown]
        public void TearDown() => LatencyLab.Configure(previous);

        [Test]
        public void ComparingWithStockReleasesTheSpareAndIgnoresLateRequests()
        {
            using var audio = new BassTestComponents();
            var sample = createSilentSample(audio);
            sample.Factory.PrepareChannel();
            audio.Update();
            Assert.That(sample.Factory.PreparedStream, Is.Not.Zero);

            Assert.That(LatencyLab.Select(LatencyMode.Stock), Is.True);
            audio.Update();
            Assert.That(sample.Factory.PreparedStream, Is.Zero);
            sample.Factory.PrepareChannel();
            audio.Update();
            Assert.That(sample.Factory.PreparedStream, Is.Zero);
        }

        [Test]
        public void PreparationIsSilentAndOnlyTheFirstPlayTakesTheStream()
        {
            using var audio = new BassTestComponents();
            SampleBass sample = createSilentSample(audio);
            sample.Factory.PrepareChannel();
            audio.Update();

            int prepared = sample.Factory.PreparedStream;
            Assert.That(prepared, Is.Not.Zero);
            sample.Factory.PrepareChannel();
            audio.Update();
            Assert.That(sample.Factory.PreparedStream, Is.EqualTo(prepared));
            Assert.That(sample.Items, Is.Empty);
            audio.RunOnAudioThread(() => Assert.That(Bass.ChannelGetPosition(prepared, PositionFlags.Bytes), Is.Zero));

            var first = (IBassAudioChannel)sample.Play();
            var second = (IBassAudioChannel)sample.Play();
            audio.Update();
            Assert.That(first.Handle, Is.EqualTo(prepared));
            Assert.That(second.Handle, Is.Not.Zero.And.Not.EqualTo(first.Handle));
            Assert.That(sample.Factory.PreparedStream, Is.Zero);
        }

        [Test]
        public void DeviceChangeDiscardsUnusedStream()
        {
            using var audio = new BassTestComponents();
            SampleBass sample = createSilentSample(audio);
            sample.Factory.PrepareChannel();
            audio.Update();
            Assert.That(sample.Factory.PreparedStream, Is.Not.Zero);
            audio.RunOnAudioThread(audio.UpdateDevice);
            Assert.That(sample.Factory.PreparedStream, Is.Zero);
        }

        [Test]
        public void ScheduledDeadlineDoesNotLeakToNextLiveHit()
        {
            long origin = Stopwatch.Frequency;
            SampleTiming.Schedule(250, () =>
            {
                long deadline = SampleTiming.Target;
                Assert.That(deadline, Is.EqualTo(origin + Stopwatch.Frequency / 4).Within(1));
                Assert.Throws<InvalidOperationException>(() =>
                    SampleTiming.Schedule(50, () => throw new InvalidOperationException(), origin));
                Assert.That(SampleTiming.Target, Is.EqualTo(deadline));
            }, origin);
            Assert.That(SampleTiming.Target, Is.Zero);
        }

        private static SampleBass createSilentSample(BassTestComponents audio)
        {
            // One second of silent 16-bit mono PCM. No external files or output device.
            const int bytes = 16000;
            using var buffer = new MemoryStream();
            using var writer = new BinaryWriter(buffer);
            writer.Write("RIFF"u8);
            writer.Write(36 + bytes);
            writer.Write("WAVEfmt "u8);
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)1);
            writer.Write(8000);
            writer.Write(bytes);
            writer.Write((short)2);
            writer.Write((short)16);
            writer.Write("data"u8);
            writer.Write(bytes);
            writer.Write(new byte[bytes]);
            var factory = new SampleBassFactory(buffer.ToArray(), "silence", audio.Mixer);
            audio.Add(factory);
            return (SampleBass)factory.CreateSample();
        }
    }
}
