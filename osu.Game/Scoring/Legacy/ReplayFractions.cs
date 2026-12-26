// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using System.Buffers.Binary;
using osu.Game.Replays;

namespace osu.Game.Scoring.Legacy
{
    /// <summary>
    /// The legacy .osr body retains its integer deltas. New tester plays additionally
    /// retain a signed microsecond remainder per frame in optional lazer metadata.
    /// </summary>
    internal static class ReplayFractions
    {
        public static string? Encode(Replay? replay)
        {
            if (replay is not { PreserveInputTime: true } || replay.Frames.Count == 0)
                return null;

            byte[] data = new byte[checked(replay.Frames.Count * 2)];
            for (int i = 0; i < replay.Frames.Count; i++)
            {
                double value = replay.Frames[i].Time;
                if (!double.IsFinite(value)) return null;
                double fraction = value - Math.Round(value);
                int remainder = (int)Math.Round(fraction * 1000);

                // A hit just outside an inclusive window must not round onto the edge.
                // Reserve whole and half milliseconds for exact times. Other timestamps
                // stay on the same side of those boundaries, within one microsecond.
                if (fraction != 0 && Math.Abs(fraction) < 0.5)
                    remainder = Math.Sign(fraction) * Math.Clamp(Math.Abs(remainder), 1, 499);

                BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(i * 2), (short)remainder);
            }
            return Convert.ToBase64String(data);
        }

        public static bool Restore(Replay replay, string? encoded)
        {
            int count = replay.Frames.Count;
            if (count == 0 || string.IsNullOrEmpty(encoded) || encoded.Length != (2L * count + 2) / 3 * 4)
                return false;

            byte[] data = new byte[checked(count * 2)];
            if (!Convert.TryFromBase64String(encoded, data, out int length) || length != data.Length)
                return false;

            // Validate the entire optional block before touching any frame. Unsupported
            // or malformed extensions fall back to the original integer replay.
            double previous = double.NegativeInfinity;
            for (int i = 0; i < count; i++)
            {
                short remainder = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(i * 2));
                double time = replay.Frames[i].Time + remainder / 1000.0;
                if (remainder is < -500 or > 500 || !double.IsFinite(time) || time < previous)
                    return false;

                previous = time;
            }

            for (int i = 0; i < count; i++)
                replay.Frames[i].Time += BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(i * 2)) / 1000.0;

            replay.PreserveInputTime = true;
            return true;
        }
    }
}
