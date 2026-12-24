// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using osu.Framework.Audio.Mixing.Bass;

namespace osu.Framework.Audio.Sample
{
    internal sealed class SampleBass : Sample
    {
        public override bool IsLoaded => Factory.IsLoaded;

        public override double Length => Factory.Length;

        internal readonly SampleBassFactory Factory;
        private readonly BassAudioMixer mixer;

        internal SampleBass(SampleBassFactory factory, BassAudioMixer mixer)
            : base(factory.Name)
        {
            Factory = factory;
            this.mixer = mixer;

            PlaybackConcurrency.BindTo(factory.PlaybackConcurrency);
        }

        protected override SampleChannel CreateChannel()
        {
            var channel = new SampleChannelBass(this);
            mixer.Add(channel);
            return channel;
        }
    }
}
