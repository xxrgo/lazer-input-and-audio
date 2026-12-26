// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Diagnostics;
using ManagedBass;
using osu.Framework.Audio.Callbacks;
using osu.Framework.Audio.Mixing.Bass;
using osu.Framework.Audio.Track;
using osu.Framework.Extensions.ObjectExtensions;
using osu.Framework.Latency;

namespace osu.Framework.Audio.Sample
{
    internal sealed class SampleChannelBass : SampleChannel, IBassAudioChannel
    {
        private readonly SampleBass sample;
        private volatile int channel;
        private SyncCallback? firstMix;

        /// <summary>
        /// Whether the channel is currently playing.
        /// </summary>
        /// <remarks>
        /// This is set to <c>true</c> immediately upon <see cref="Play"/>, but the channel may not be audibly playing yet.
        /// </remarks>
        public override bool Playing
        {
            get
            {
                // When short samples loop (especially within mixers), there's a small window where the ChannelIsActive state could be Stopped.
                // In order to not provide a "stale" value here, we'll not trust the internal playing state from BASS.
                if (Looping && userRequestedPlay)
                    return true;

                return playing || enqueuedPlaybackStart;
            }
        }

        private volatile bool playing;

        /// <summary>
        /// <c>true</c> if the user last called <see cref="Play"/>.
        /// <c>false</c> if the user last called <see cref="Stop"/>.
        /// </summary>
        private volatile bool userRequestedPlay;

        /// <summary>
        /// Whether the playback start has been enqueued.
        /// </summary>
        private volatile bool enqueuedPlaybackStart;
        private long deferredStart;

        public override bool Looping
        {
            get => base.Looping;
            set
            {
                base.Looping = value;
                setLoopFlag(Looping);
            }
        }

        private bool hasChannel => channel != 0;

        public override ChannelAmplitudes CurrentAmplitudes => (bassAmplitudeProcessor ??= new BassAmplitudeProcessor(this)).CurrentAmplitudes;

        private readonly BassRelativeFrequencyHandler relativeFrequencyHandler;
        private BassAmplitudeProcessor? bassAmplitudeProcessor;

        /// <summary>
        /// Creates a new <see cref="SampleChannelBass"/>.
        /// </summary>
        /// <param name="sample">The <see cref="SampleBass"/> to create the channel from.</param>
        public SampleChannelBass(SampleBass sample)
            : base(sample.Name)
        {
            this.sample = sample;

            relativeFrequencyHandler = new BassRelativeFrequencyHandler
            {
                FrequencyChangedToZero = stopInternal,
                FrequencyChangedFromZero = () =>
                {
                    // Only unpause if the channel has been played by the user.
                    if (userRequestedPlay && deferredStart == 0)
                        playInternal();
                },
            };

            ensureChannel();
        }

        protected override void UpdateState()
        {
            if (deferredStart != 0 && Stopwatch.GetTimestamp() >= deferredStart)
            {
                deferredStart = 0;
                if (userRequestedPlay)
                    playInternal();
                enqueuedPlaybackStart = false;
            }

            if (hasChannel)
            {
                switch (bassMixer.ChannelIsActive(this))
                {
                    case PlaybackState.Playing:
                    // Stalled counts as playing, as playback will continue once more data has streamed in.
                    case PlaybackState.Stalled:
                    // The channel is in a "paused" state via zero-frequency. It should be marked as playing even if it's in a paused state internally.
                    case PlaybackState.Paused when userRequestedPlay:
                        playing = true;
                        break;

                    default:
                        playing = false;
                        break;
                }
            }
            else
            {
                // Channel doesn't exist - a rare case occurring as a result of device updates.
                playing = false;
            }

            base.UpdateState();

            bassAmplitudeProcessor?.Update();
        }

        public override void Play() => playSample(null);

        internal void PlayDirect(DirectHitsound direct) => playSample(direct);

        private void playSample(DirectHitsound? direct)
        {
            // Check if this channel is disposed first to not set enqueuedPlaybackStart to true, as it makes Playing true.
            ObjectDisposedException.ThrowIf(IsDisposed, this);

            userRequestedPlay = true;

            // Pin Playing and IsAlive to true so that the channel isn't killed by the next update. This is only reset after playback is started.
            enqueuedPlaybackStart = true;

            // Bring this channel alive, allowing it to receive updates.
            base.Play();

            long target = SampleTiming.Target;
            var play = direct?.Owner ?? LatencyLab.Current;
            SyncProcedure? measure = target == 0 && play != null && (play.Statistics != null || play.History != null)
                ? trackMix(play, direct)
                : null;
            EnqueueAction(() =>
            {
                if (direct?.Cancelled == true)
                {
                    userRequestedPlay = false;
                    enqueuedPlaybackStart = false;
                    return;
                }

                if (target != 0)
                {
                    // A seek or pause may have cancelled this start while queued.
                    if (!userRequestedPlay)
                    {
                        enqueuedPlaybackStart = false;
                        return;
                    }

                    // A device change can invalidate the measurement between update
                    // and audio threads. Never turn a future request into a live hit.
                    if (OutputTimeline.Device?.Snapshot.Ready != true && Stopwatch.GetTimestamp() < target)
                    {
                        deferredStart = target;
                        return;
                    }
                }

                if (measure != null && hasChannel && firstMix == null)
                {
                    firstMix = new SyncCallback(measure);
                    Bass.ChannelSetSync(channel, SyncFlags.Position | SyncFlags.Mixtime | SyncFlags.Onetime, 0, firstMix.Callback, firstMix.Handle);
                }

                if (playInternal(target))
                    playing = true;

                enqueuedPlaybackStart = false;
            });

            if (direct == null && LatencyLab.Has(LatencyMode.ImmediateSamples) && (LatencyLab.Current != null || target != 0))
                SampleTiming.Wake.Set();
        }

        private static SyncProcedure? trackMix(GameplayTimeline play, DirectHitsound? direct)
        {
            long ticks = direct?.Ticks ?? play.EventTicks;
            if (ticks <= 0) return null;

            var statistics = play.Statistics;
            var history = play.History;
            long id = direct?.SoundId ?? history?.Current.Sound ?? 0;

            if (statistics == null && id == 0) return null;
            return (_, _, _, _) =>
            {
                long now = Stopwatch.GetTimestamp();
                statistics?.FirstMix(ticks, now);
                history?.Mixed(id, now);
            };
        }

        public override void Stop()
        {
            userRequestedPlay = false;

            base.Stop();

            EnqueueAction(() =>
            {
                if (deferredStart != 0)
                {
                    deferredStart = 0;
                    enqueuedPlaybackStart = false;
                }

                stopInternal();
                playing = false;
            });
        }

        internal override void OnStateChanged()
        {
            base.OnStateChanged();

            if (!hasChannel)
                return;

            Bass.ChannelSetAttribute(channel, ChannelAttribute.Volume, AggregateVolume.Value);
            Bass.ChannelSetAttribute(channel, ChannelAttribute.Pan, AggregateBalance.Value);
            relativeFrequencyHandler.SetFrequency(AggregateFrequency.Value);
        }

        private bool playInternal(long startTicks = 0)
        {
            // Channel may have been freed via UpdateDevice().
            ensureChannel();

            if (!hasChannel)
                return false;

            // Ensure state is correct before starting.
            InvalidateState();

            // Bass will restart the sample if it has reached its end. This behavior isn't desirable so block locally.
            // Unlike TrackBass, sample channels can't have sync callbacks attached, so the stopped state is used instead
            // to indicate the natural stoppage of a sample as a result of having reaching the end.
            if (Played && bassMixer.ChannelIsActive(this) == PlaybackState.Stopped)
                return false;

            if (relativeFrequencyHandler.IsFrequencyZero)
                return true;

            return bassMixer.ChannelPlay(this, startTicks: startTicks);
        }

        private void stopInternal()
        {
            if (hasChannel)
                bassMixer.ChannelPause(this);
        }

        private void setLoopFlag(bool value) => EnqueueAction(() =>
        {
            if (hasChannel)
                Bass.ChannelFlags(channel, value ? BassFlags.Loop : BassFlags.Default, BassFlags.Loop);
        });

        private void ensureChannel() => EnqueueAction(() =>
        {
            if (hasChannel)
                return;

            channel = sample.Factory.TakeStream();

            if (!hasChannel)
                return;

            setLoopFlag(Looping);

            relativeFrequencyHandler.SetChannel(channel);
        });

        #region Mixing

        private BassAudioMixer bassMixer => (BassAudioMixer)Mixer.AsNonNull();

        bool IBassAudioChannel.IsActive => IsAlive;

        int IBassAudioChannel.Handle => channel;

        bool IBassAudioChannel.MixerChannelPaused { get; set; } = true;

        BassAudioMixer IBassAudioChannel.Mixer => bassMixer;

        #endregion

        protected override void Dispose(bool disposing)
        {
            if (IsDisposed)
                return;

            if (hasChannel)
            {
                bassMixer.StreamFree(this);
                channel = 0;
            }

            firstMix?.Dispose();
            firstMix = null;
            playing = false;

            base.Dispose(disposing);
        }
    }
}
