// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using osu.Framework.Audio.Sample;
using osu.Framework.Latency;

namespace osu.Game.Skinning
{
    public partial class PausableSkinnableSound
    {
        private volatile DirectHitsound? direct;
        private PoolableSkinnableSample[]? layers;
        private SampleChannel[]? channels;

        private protected override void OnSkinSourceChanged()
        {
            direct?.Cancel();
            base.OnSkinSourceChanged();
        }

        internal DirectHitsound? PrepareDirect(double balance)
        {
            if (samplePlaybackDisabled.Value || Looping || schedule.Pending || !IsAlive || !Clock.IsRunning)
                return null;

            // Resolve the skin, mixer routing and adjustments on Update. The
            // worker only gets the resulting one-shot channels.
            FlushPendingSkinChanges();
            if (direct is { Cancelled: false }) return direct;
            clearDirect();
            if ((layers = PrepareDirectLayers()) == null) return null;
            Balance.Value = balance;
            channels = new SampleChannel[layers.Length];
            for (int i = 0; i < layers.Length; i++)
                channels[i] = layers[i].Sample!.GetChannel();
            return direct = new DirectHitsound(channels);
        }

        private bool consumeDirect()
        {
            if (direct != null)
                FlushPendingSkinChanges();
            if (direct == null) return false;

            bool started = direct.Consume();
            if (started)
            {
                for (int i = 0; i < layers!.Length; i++)
                    layers[i].Adopt(channels![i]);
            }
            clearDirect();
            return started;
        }

        private void cancelDirect()
        {
            if (direct == null) return;
            direct.Cancel();
            clearDirect();
        }

        private void clearDirect()
        {
            direct = null;
            layers = null;
            channels = null;
        }
    }
}
