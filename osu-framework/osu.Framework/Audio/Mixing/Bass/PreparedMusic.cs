// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using ManagedBass;
using ManagedBass.Mix;
using osu.Framework.Latency;
using B = ManagedBass.Bass;

namespace osu.Framework.Audio.Mixing.Bass
{
    /// <summary>
    /// The audio update thread pulls the music sub-mixer, including tempo and pitch DSP.
    /// The output mixer reads only prepared PCM from the push stream. Hitsounds bypass it.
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

        internal bool FillForOutput(OutputTimeline? output)
        {
            // ASIO knows its callback length before the first pull. Preserve
            // normal read-ahead, but always cover at least one entire block.
            double block = output?.DriverBlockMs ?? output?.Snapshot.BlockMs ?? 10;
            double target = Math.Clamp(block * 1.5 + 3, 8, 50);
            if (output?.DriverBlockMs is double driverBlock)
                target = Math.Max(target, driverBlock + 3);
            return Fill(target);
        }

        public bool Fill(double targetMs)
        {
            int remaining = (int)Math.Ceiling(rate * targetMs / 1000) * frame_bytes - QueuedBytes;
            while (remaining > 0)
            {
                // Reuse the same scratch buffer even for a large driver request.
                int got = B.ChannelGetData(source, scratch, Math.Min(remaining, scratch.Length));
                if (got <= 0 || B.StreamPutData(stream, scratch, got) < 0)
                    return false;
                remaining -= got;
            }
            return true;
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
