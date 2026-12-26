// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using ManagedBass;
using ManagedBass.Mix;
using NUnit.Framework;
using osu.Framework.Audio.Mixing.Bass;
using osu.Framework.Audio.Sample;
using osu.Framework.Audio.Track;
using osu.Framework.Input;
using osu.Framework.Input.StateChanges;
using osu.Framework.Input.StateChanges.Events;
using osu.Framework.Input.States;
using osu.Framework.Latency;
using osu.Framework.Tests.Audio;
using osuTK;
using osuTK.Input;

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
        public void RecreatingMixerKeepsActiveLoopsPlayingAndPausedLoopsPaused()
        {
            using var audio = new BassTestComponents();
            var sample = createSilentSample(audio);
            var active = sample.GetChannel();
            active.Looping = true;
            active.Play();
            var paused = sample.GetChannel();
            paused.Looping = true;
            paused.Play();
            audio.Update();
            audio.RunOnAudioThread(() =>
            {
                var a = (IBassAudioChannel)active;
                var b = (IBassAudioChannel)paused;
                audio.Mixer.ChannelPause(b);
                Assert.That(BassMix.ChannelHasFlag(a.Handle, BassFlags.MixerChanPause), Is.False);
                Assert.That(BassMix.ChannelHasFlag(b.Handle, BassFlags.MixerChanPause), Is.True);
                audio.Mixer.UpdateDevice(0);
                Assert.That(BassMix.ChannelGetMixer(a.Handle), Is.EqualTo(audio.Mixer.Handle));
                Assert.That(BassMix.ChannelHasFlag(a.Handle, BassFlags.MixerChanPause), Is.False);
                Assert.That(BassMix.ChannelHasFlag(b.Handle, BassFlags.MixerChanPause), Is.True);
            });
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

        [TestCase(false)]
        [TestCase(true)]
        [TestCase(false, true)]
        public void DirectVoiceReachesTheSilentMixerBeforeDispatch(bool reject, bool detached = false)
        {
            using var audio = new BassTestComponents();
            var sample = createSilentSample(audio);
            sample.Factory.PrepareChannel();
            audio.Update();
            int prepared = sample.Factory.PreparedStream;
            Assert.That(prepared, Is.Not.Zero);
            var channel = sample.GetChannel();
            var sound = new DirectHitsound([channel]);
            var mode = LatencyMode.IndependentJudgement | LatencyMode.DirectHitsounds | LatencyMode.PreloadSamples;
            LatencyLab.Configure(mode);
            var history = new TimingHistory();
            // The current timeline can change while a reserved voice is still starting.
            var play = detached ? new GameplayTimeline(mode, default, default, history) : LatencyLab.BeginPlay(history);
            try
            {
                play.SetBounds(Vector2.Zero, Vector2.Zero, new Vector2(500));
                long at = Stopwatch.GetTimestamp();
                play.Clock.Anchor(at, 1000, 1);
                using var worker = new GameplayTimeline.JudgementWorker<DirectHitsound>(play, static s => s);
                worker.Publish((_, results) => results[0] = sound);
                SampleTiming.Wake.Reset();
                play.Enqueue(new KeyboardKeyInput(Key.Z, true), InputOrigin.Keyboard, at);
                Assert.That(SpinWait.SpinUntil(() => worker.Ready, 5000), Is.True);
                Assert.That(SampleTiming.Wake.WaitOne(0), Is.True);
                Assert.That(sound.Ticks, Is.EqualTo(at));
                var handler = new Commit(play, worker, reject);
                if (!reject)
                {
                    audio.Update();
                    Assert.That(((IBassAudioChannel)channel).Handle, Is.EqualTo(prepared));
                    audio.RunOnAudioThread(() => Assert.That(BassMix.ChannelGetMixer(prepared), Is.EqualTo(audio.Mixer.Handle)));
                    Assert.That(channel.Playing, Is.True);
                }

                foreach (var packet in play.Drain())
                    play.Apply(packet, new InputState(), handler);
                audio.Update();
                Assert.That(handler.Adopted, Is.EqualTo(!reject));
                Assert.That(sound.Cancelled, Is.EqualTo(reject));
                Assert.That(channel.Playing, Is.EqualTo(!reject));
                if (reject)
                {
                    audio.RunOnAudioThread(() => Assert.That(BassMix.ChannelGetMixer(prepared), Is.Zero));
                    Assert.That(history.SlowestHit.Requested, Is.Zero);
                }
                else
                {
                    var hit = history.SlowestHit;
                    Assert.That(hit.Requested, Is.InRange(at, hit.Dispatched));
                    Assert.That(hit.Judged, Is.InRange(at, hit.Requested));
                    // Device zero has no physical output. Pull one block through a decoding mixer.
                    audio.RunOnAudioThread(() =>
                    {
                        int sink = BassMix.CreateMixerStream(48000, 2, BassFlags.Decode | BassFlags.MixerNonStop);
                        try
                        {
                            Assert.That(BassMix.MixerRemoveChannel(prepared), Is.True);
                            Assert.That(BassMix.MixerAddChannel(sink, prepared, BassFlags.MixerChanNoRampin), Is.True);
                            var data = new byte[4096];
                            Assert.That(Bass.ChannelGetData(sink, data, data.Length), Is.EqualTo(data.Length));
                        }
                        finally
                        {
                            Bass.StreamFree(sink);
                        }
                    });
                    Assert.That(history.SlowestHit.Mixed, Is.GreaterThanOrEqualTo(hit.Requested));
                }
            }
            finally
            {
                LatencyLab.EndPlay(play);
                SampleTiming.Wake.Reset();
            }
        }

        private sealed class Commit(GameplayTimeline play, GameplayTimeline.JudgementWorker<DirectHitsound> worker, bool reject) : IInputStateChangeHandler
        {
            public bool Adopted;

            public void HandleInputStateChange(InputStateChangeEvent stateChange)
            {
                if (reject) return;
                Adopted = worker.Current!.Consume();
                worker.Consume();
                play.RecordScore();
            }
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

        [Test]
        public void UnmatchedTrackReadCannotInheritARepeatedPositionStamp()
        {
            var previousDevice = OutputTimeline.Device;
            LatencyLab.Configure(LatencyMode.FrameTimeline | LatencyMode.HoldClockOnGap);
            using var audio = new BassTestComponents();
            var device = new OutputTimeline(48000, 2);
            try
            {
                OutputTimeline.SetDevice(device);
                var track = new TrackBass(new MemoryStream(silentWave()), "silence");
                audio.Mixer.Add(track);
                audio.Add(track);
                audio.Update();
                audio.RunOnAudioThread(track.Start);
                long at = Stopwatch.GetTimestamp() + 1;
                device.Submit(at, 3840, 3840);
                audio.Update();
                double position = track.CurrentTime;
                Assert.That(track.MatchedBlock(device, position).StartTicks, Is.EqualTo(at));

                device.BeginMix();
                audio.Update();
                Assert.That(track.CurrentTime, Is.EqualTo(position));
                Assert.That(track.MatchedBlock(device, position), Is.EqualTo(default(OutputBlock)));
                device.Submit(at + Stopwatch.Frequency / 100, 3840, 3840);
                device.EndMix();
                audio.Update();
                Assert.That(track.MatchedBlock(device, position), Is.EqualTo(device.Snapshot));
                Assert.That(track.MatchedBlock(device, position + 1), Is.EqualTo(default(OutputBlock)));
            }
            finally
            {
                OutputTimeline.SetDevice(previousDevice);
            }
        }

        private static SampleBass createSilentSample(BassTestComponents audio)
        {
            var factory = new SampleBassFactory(silentWave(), "silence", audio.Mixer);
            audio.Add(factory);
            return (SampleBass)factory.CreateSample();
        }

        private static byte[] silentWave()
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
            return buffer.ToArray();
        }
    }
}
