// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System.Diagnostics;
using System.Runtime.InteropServices;
using ManagedBass;
using osu.Framework.Allocation;
using osu.Framework.Audio.Mixing.Bass;
using osu.Framework.Bindables;
using osu.Framework.Latency;
using osu.Framework.Platform;

namespace osu.Framework.Audio.Sample
{
    /// <summary>
    /// A factory for <see cref="SampleBass"/> objects sharing a common sample ID (and thus playback concurrency).
    /// </summary>
    internal class SampleBassFactory : AudioCollectionManager<AdjustableAudioComponent>
    {
        /// <summary>
        /// A name identifying the sample to be created by this factory.
        /// </summary>
        public string Name { get; }

        public int SampleId { get; private set; }

        public override bool IsLoaded => SampleId != 0;

        public double Length { get; private set; }

        /// <summary>
        /// Todo: Expose this to support per-sample playback concurrency once ManagedBass has been updated (https://github.com/ManagedBass/ManagedBass/pull/85).
        /// </summary>
        internal readonly Bindable<int> PlaybackConcurrency = new Bindable<int>(Sample.DEFAULT_CONCURRENCY);

        private readonly BassAudioMixer mixer;

        private NativeMemoryTracker.NativeMemoryLease? memoryLease;
        private byte[]? data;

        public SampleBassFactory(byte[] data, string name, BassAudioMixer mixer)
        {
            this.data = data;
            this.mixer = mixer;

            Name = name;

            EnqueueAction(loadSample);

            if (LatencyLab.Has(LatencyMode.ImmediateSamples))
                SampleTiming.Wake.Set();

            PlaybackConcurrency.BindValueChanged(updatePlaybackConcurrency);
        }

        private void updatePlaybackConcurrency(ValueChangedEvent<int> concurrency)
        {
            EnqueueAction(() =>
            {
                // Broken in ManagedBass (https://github.com/ManagedBass/ManagedBass/pull/85).
                // if (!IsLoaded)
                //     return;
                //
                // var sampleInfo = Bass.SampleGetInfo(SampleId);
                // sampleInfo.Max = concurrency.NewValue;
                // Bass.SampleSetInfo(SampleId, sampleInfo);
            });
        }

        internal override void UpdateDevice(int deviceIndex)
        {
            freePreparedStream();

            // The sample may not have already loaded if a device wasn't present in a previous load attempt.
            if (!IsLoaded)
                loadSample();
        }

        private void loadSample()
        {
            Debug.Assert(CanPerformInline);
            Debug.Assert(!IsLoaded);

            if (data == null)
                return;

            int dataLength = data.Length;

            const BassFlags flags = BassFlags.Default | BassFlags.SampleOverrideLongestPlaying;
            using (var handle = new ObjectHandle<byte[]>(data, GCHandleType.Pinned))
                SampleId = Bass.SampleLoad(handle.Address, 0, dataLength, PlaybackConcurrency.Value, flags);

            if (Bass.LastError == Errors.Init)
                return;

            // We've done as best as we could to init the sample. It may still have failed by some other cause (such as malformed data), but allow the GC to now clean up the locally-stored data.
            data = null;

            if (!IsLoaded)
                return;

            Length = Bass.ChannelBytes2Seconds(SampleId, Bass.ChannelGetLength(SampleId)) * 1000;
            memoryLease = NativeMemoryTracker.AddMemory(this, dataLength);
        }

        // All accesses are on the audio thread. Pool entries for a common hitsound
        // share one spare decoder, never a playing channel or its adjustments.
        internal int PreparedStream { get; private set; }

        internal void PrepareChannel() => EnqueueAction(() =>
        {
            if (IsLoaded && PreparedStream == 0 && LatencyLab.Has(LatencyMode.PreloadSamples))
                PreparedStream = createStream();
        });

        protected override void UpdateState()
        {
            base.UpdateState();

            // A skin's sample store can outlive a play and its selected profile.
            if (PreparedStream != 0 && !LatencyLab.Has(LatencyMode.PreloadSamples))
                freePreparedStream();
        }

        internal int TakeStream()
        {
            Debug.Assert(CanPerformInline);
            int stream = PreparedStream;
            PreparedStream = 0;
            return stream != 0 ? stream : createStream();
        }

        private int createStream()
        {
            BassFlags flags = BassFlags.SampleChannelStream | BassFlags.Decode;

            // Keep the Windows workaround for https://github.com/ppy/osu/issues/18652.
            if (RuntimeInfo.OS != RuntimeInfo.Platform.Windows)
                flags |= BassFlags.AsyncFile;

            return Bass.SampleGetChannel(SampleId, flags);
        }

        private void freePreparedStream()
        {
            if (PreparedStream != 0)
                Bass.StreamFree(PreparedStream);

            PreparedStream = 0;
        }

        public Sample CreateSample() => new SampleBass(this, mixer) { OnPlay = onPlay };

        private void onPlay(Sample sample)
        {
            AddItem(sample);
        }

        ~SampleBassFactory()
        {
            Dispose(false);
        }

        protected override void Dispose(bool disposing)
        {
            if (IsDisposed)
                return;

            if (IsLoaded)
            {
                freePreparedStream();
                Bass.SampleFree(SampleId);
                memoryLease?.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
