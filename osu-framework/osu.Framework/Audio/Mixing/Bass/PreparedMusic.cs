// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using ManagedBass;
using ManagedBass.Mix;
using B = ManagedBass.Bass;

namespace osu.Framework.Audio.Mixing.Bass
{
    /// <summary>
    /// The audio update thread pulls the music sub-mixer, including tempo and pitch DSP.
    /// The WASAPI mixer reads only prepared PCM from the push stream. Hitsounds bypass it.
    /// </summary>
    internal sealed class PreparedMusic : IDisposable
    {
        private const int frame_bytes = 2 * sizeof(short);
        private readonly int source;
        private readonly int stream;
        private readonly int rate;
        private readonly byte[] scratch;

        private PreparedMusic(int source, int stream, int rate)
        {
            this.source = source;
            this.stream = stream;
            this.rate = rate;
            scratch = new byte[rate / 20 * frame_bytes];
        }

        public static PreparedMusic? Create(int source, int output, int rate)
        {
            int stream = B.CreateStream(rate, 2, BassFlags.Decode, StreamProcedureType.Push);
            if (stream == 0) return null;

            if (BassMix.MixerAddChannel(output, stream, BassFlags.MixerChanBuffer | BassFlags.MixerChanNoRampin))
                return new PreparedMusic(source, stream, rate);

            B.StreamFree(stream);
            return null;
        }

        internal int QueuedBytes => Math.Max(0, B.StreamPutData(stream, IntPtr.Zero, 0));

        public bool Fill(double targetMs)
        {
            int target = Math.Min(scratch.Length, (int)Math.Ceiling(rate * targetMs / 1000) * frame_bytes);
            int want = target - QueuedBytes;
            if (want <= 0) return true;

            int got = B.ChannelGetData(source, scratch, want);
            return got > 0 && B.StreamPutData(stream, scratch, got) >= 0;
        }

        public long Position(int channel)
        {
            int pending = QueuedBytes;
            if (pending > 0)
            {
                long position = BassMix.ChannelGetPosition(channel, PositionFlags.Bytes, pending);
                if (position >= 0)
                    return position;
            }

            return BassMix.ChannelGetPosition(channel);
        }

        public void Clear() => B.ChannelSetPosition(stream, 0, PositionFlags.Bytes);

        public void Dispose() => B.StreamFree(stream);
    }
}
