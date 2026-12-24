// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using ManagedBass;
using ManagedBass.Mix;
using NUnit.Framework;
using osu.Framework.Audio.Mixing.Bass;
using osu.Framework.Latency;
using osu.Framework.Tests.Audio;

namespace osu.Framework.Tests.Latency
{
    [TestFixture]
    [NonParallelizable]
    public class PreparedMusicTest
    {
        [TestCase(0.5, 7200)]
        [TestCase(1, 3600)]
        [TestCase(1.5, 2400)]
        [TestCase(2, 1800)]
        public void KnownSamplesKeep75MapMillisecondsInsideTenMillisecondBlocks(double rate, int expectedFrames)
        {
            using var noSound = new BassTestComponents();
            noSound.RunOnAudioThread(() =>
            {
                const int frequency = 48000;
                const int blockBytes = 480 * 4;
                int output = BassMix.CreateMixerStream(frequency, 2, BassFlags.Decode | BassFlags.MixerNonStop);
                int first = Bass.CreateStream(frequency, 2, BassFlags.Decode, StreamProcedureType.Push);
                int second = Bass.CreateStream(frequency, 2, BassFlags.Decode, StreamProcedureType.Push);
                try
                {
                    byte[] reference = new byte[blockBytes * 2];
                    Array.Fill(reference, (byte)64, 0, 4);
                    var clock = new OutputBlock(100, 10, 10, true);
                    long delay(double ms)
                    {
                        long deadline = 0;
                        SampleTiming.Schedule(ms, () => deadline = SampleTiming.Target, clock.StartTicks);
                        return Bass.ChannelSeconds2Bytes(output, SampleTiming.DelayMs(deadline, clock) / 1000);
                    }
                    Assert.That(delay(5), Is.Zero);
                    Assert.That(delay(25), Is.EqualTo(240 * 4));

                    Assert.That(Bass.StreamPutData(first, reference, reference.Length), Is.GreaterThan(0));
                    Assert.That(Bass.StreamPutData(second, reference, reference.Length), Is.GreaterThan(0));
                    var flags = BassFlags.MixerChanPause | BassFlags.MixerChanNoRampin;
                    Assert.That(BassMix.MixerAddChannel(output, first, flags, delay(25), 0), Is.True);
                    Assert.That(BassMix.MixerAddChannel(output, second, flags, delay(25 + 75 / rate), 0), Is.True);
                    BassMix.ChannelRemoveFlag(first, BassFlags.MixerChanPause);
                    BassMix.ChannelRemoveFlag(second, BassFlags.MixerChanPause);
                    var sink = new byte[blockBytes];
                    var hits = new System.Collections.Generic.List<int>();
                    for (int i = 0; i < 18; i++)
                    {
                        Assert.That(Bass.ChannelGetData(output, sink, sink.Length), Is.EqualTo(sink.Length));
                        for (int j = 0; j < 480; j++)
                        {
                            if (sink[4 * j + 1] > 10)
                                hits.Add(i * 480 + j);
                        }
                    }

                    Assert.That(hits, Is.EqualTo(new[] { 240, 240 + expectedFrames }));
                }
                finally
                {
                    Bass.StreamFree(first);
                    Bass.StreamFree(second);
                    Bass.StreamFree(output);
                }
            });
        }

        [Test]
        public void LiveVoiceBypassesPreparedMusic()
        {
            using var noSound = new BassTestComponents();
            noSound.RunOnAudioThread(() =>
            {
                const int rate = 48000;
                const int bytesPerMs = rate / 1000 * 4;
                var flags = BassFlags.Decode | BassFlags.MixerNonStop;
                int music = BassMix.CreateMixerStream(rate, 2, flags | BassFlags.MixerPositionEx);
                int output = BassMix.CreateMixerStream(rate, 2, flags);
                int samples = BassMix.CreateMixerStream(rate, 2, flags);
                int voice = Bass.CreateStream(rate, 2, BassFlags.Decode, StreamProcedureType.Push);
                try
                {
                    using var queue = PreparedMusic.Create(music, output, rate);
                    Assert.That(queue, Is.Not.Null);
                    Assert.That(queue!.Fill(30), Is.True);
                    Assert.That(queue.QueuedBytes, Is.EqualTo(30 * bytesPerMs));
                    Assert.That(BassMix.MixerAddChannel(output, samples, BassFlags.MixerChanNoRampin), Is.True);
                    var silent = new byte[bytesPerMs * 10];
                    Assert.That(Bass.StreamPutData(voice, silent, silent.Length), Is.EqualTo(silent.Length));
                    Assert.That(BassMix.MixerAddChannel(samples, voice, BassFlags.MixerChanNoRampin), Is.True);

                    // The first millisecond pulled from the output consumes the
                    // live voice alongside music which was already queued.
                    Assert.That(Bass.ChannelGetData(output, silent, bytesPerMs), Is.EqualTo(bytesPerMs));
                    Assert.That(BassMix.ChannelGetPosition(voice), Is.EqualTo(bytesPerMs).Within(4));
                    Assert.That(queue.QueuedBytes, Is.EqualTo(29 * bytesPerMs));
                }
                finally
                {
                    Bass.StreamFree(voice);
                    Bass.StreamFree(samples);
                    Bass.StreamFree(music);
                    Bass.StreamFree(output);
                }
            });
        }

        [Test]
        public void ReadAheadIsRemovedFromTrackPosition()
        {
            using var noSound = new BassTestComponents();
            noSound.RunOnAudioThread(() =>
            {
                const int rate = 44100;
                const int tenMs = 441 * 4;
                var flags = BassFlags.Decode | BassFlags.MixerNonStop | BassFlags.MixerPositionEx;
                int mixer = BassMix.CreateMixerStream(rate, 2, flags);
                int output = BassMix.CreateMixerStream(rate, 2, flags);
                int tone = Bass.CreateStream(rate, 2, BassFlags.Decode, StreamProcedureType.Push);
                try
                {
                    var data = new byte[tenMs * 8];
                    Array.Fill(data, (byte)64);
                    Assert.That(Bass.StreamPutData(tone, data, data.Length), Is.EqualTo(data.Length));
                    Assert.That(BassMix.MixerAddChannel(mixer, tone, BassFlags.MixerChanNoRampin), Is.True);
                    using var queue = PreparedMusic.Create(mixer, output, rate);
                    Assert.That(queue, Is.Not.Null);
                    queue!.Fill(20);
                    Assert.That(queue.QueuedBytes, Is.EqualTo(2 * tenMs));
                    var sink = new byte[tenMs];
                    Assert.That(Bass.ChannelGetData(output, sink, sink.Length), Is.EqualTo(tenMs));
                    Assert.That(sink, Has.Some.Not.EqualTo(0));
                    Assert.That(queue.QueuedBytes, Is.EqualTo(tenMs));
                    Assert.That(queue.Position(tone), Is.EqualTo(tenMs).Within(8));
                    queue.Clear();
                    Assert.That(queue.QueuedBytes, Is.Zero);
                }
                finally
                {
                    Bass.StreamFree(tone);
                    Bass.StreamFree(mixer);
                    Bass.StreamFree(output);
                }
            });
        }
    }
}
