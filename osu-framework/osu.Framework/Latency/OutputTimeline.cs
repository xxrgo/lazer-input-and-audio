// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using System.Diagnostics;
using System.Threading;

namespace osu.Framework.Latency
{
    public enum OutputMode
    {
        Shared,
        Comparing,
        Exclusive,
        SharedRefused,
        SharedSlower,
        SharedUnverified,
        SharedRecovery,
        Asio
    }

    public readonly record struct OutputBlock(long StartTicks, double BlockMs, double PaddingMs, bool Ready)
    {
        // Convert the end of the mixer's written block to its first frame. Without
        // device correction, remove only the sawtooth and keep the stock mean.
        public double Adjustment(long now, bool compensate)
        {
            if (BlockMs <= 0 || StartTicks == 0) return 0;
            double elapsed = (now - StartTicks) * (1000.0 / Stopwatch.Frequency);
            return Math.Clamp(elapsed, 0, BlockMs * 2) - (compensate ? BlockMs : BlockMs * 0.5);
        }
    }

    /// <summary>
    /// Written by one output callback. Derive a device-frame line from a running median
    /// of callback origin times, independent of irregular audio thread wakeups.
    /// </summary>
    public sealed class OutputTimeline
    {
        private const LatencyMode measuredOutput = LatencyMode.DeviceDelay | LatencyMode.DetectPeriod | LatencyMode.FrameTimeline |
                                                   LatencyMode.ConfirmJumps | LatencyMode.AudioBuffer | LatencyMode.RatePreparation | LatencyMode.ScheduledSamples |
                                                   LatencyMode.NegotiateOutput | LatencyMode.ScheduleKeysounds | LatencyMode.AsioOutput;

        public static bool Measuring => (LatencyLab.Mode & measuredOutput) != 0 || TimingStatistics.Enabled;
        public static OutputTimeline? Device => Volatile.Read(ref device);
        private static OutputTimeline? device;
        internal static void SetDevice(OutputTimeline? value) => Volatile.Write(ref device, value);

        internal WasapiEndpoint Endpoint { get; init; }

        private volatile OutputMode mode;
        public OutputMode Mode
        {
            get => mode;
            internal set => mode = value;
        }

        private readonly double ticksPerFrame;
        private readonly int bytesPerFrame;
        internal double? DriverLatencyMs { get; init; }
        internal double? DriverBlockMs { get; init; }
        private readonly double[] queue = new double[64];
        private readonly long[] origins = new long[128];
        private readonly long[] sorted = new long[128];
        private int originCount;
        private int oldest;
        private int driftRun;
        private long frames;
        private int warmup;
        private int readings;
        private long last;
        private int version;
        private int mixGeneration;
        private readonly OutputBlock[] published = new OutputBlock[2];
        private long lastFault;
        private int consecutiveFaults;
        private volatile bool recover;
        private int currentPeriod;
        private int candidatePeriod;
        private int matchingBlocks;
        internal int WarmupRemaining => Math.Max(0, 64 - Volatile.Read(ref warmup));
        internal int ValidReadings => Volatile.Read(ref readings);
        public double? DetectedPeriodMs => Volatile.Read(ref currentPeriod) is > 0 and var n ? 1000.0 * n / Frequency : DriverBlockMs;

        public double? QueueEstimate(LatencyMode mode)
        {
            // ASIO reports output latency from the start of this block. A
            // WASAPI queue estimate or fixed Windows offset doesn't apply.
            if ((mode & LatencyMode.AsioOutput) != 0 && DriverLatencyMs is double delay)
                return delay;
            if ((mode & LatencyMode.DeviceDelay) != 0 && Snapshot is { Ready: true } block)
                return block.PaddingMs;
            if ((mode & LatencyMode.DetectPeriod) != 0)
                return DetectedPeriodMs;
            return null;
        }

        public double? PlatformOffset(LatencyMode mode)
        {
            double? queued = QueueEstimate(mode);
            if (queued == null) return null;
            // The sample-count projection already moved from block end to block start.
            double halfBlock = (mode & LatencyMode.FrameTimeline) != 0 ? 0 : (DetectedPeriodMs ?? Snapshot.BlockMs) * .5;
            return -queued.Value - halfBlock;
        }

        public readonly int Frequency;
        internal bool RecoveryRequested => recover;

        // A track position belongs to a particular output block. A concurrent
        // callback invalidates this pairing, but must never block either reader.
        internal int MixGeneration => Volatile.Read(ref mixGeneration);
        internal void BeginMix() => Interlocked.Increment(ref mixGeneration);
        internal void EndMix() => Interlocked.Increment(ref mixGeneration);

        internal bool TryMatch(int before, out OutputBlock block)
        {
            block = Snapshot;
            return (before & 1) == 0 && before == MixGeneration && block.StartTicks > 0;
        }

        internal OutputTimeline(int frequency, int channels)
        {
            Frequency = frequency;
            bytesPerFrame = channels * sizeof(float);
            ticksPerFrame = Stopwatch.Frequency / (double)frequency;
        }

        // Only the reader retries. A slow game frame never blocks the audio callback.
        public OutputBlock Snapshot
        {
            get
            {
                for (int i = 0; i < 8; i++)
                {
                    int before = Volatile.Read(ref version);
                    OutputBlock block = published[before & 1];
                    Thread.MemoryBarrier();
                    if (before == Volatile.Read(ref version)) return block;
                }

                return default;
            }
        }

        internal void Submit(long at, int bytes, int pendingBytes)
        {
            int count = bytes / bytesPerFrame;
            if (count < 1) return;

            if (candidatePeriod != count)
            {
                candidatePeriod = count;
                matchingBlocks = 0;
            }

            // Reject single short fills and occasional doubled top-ups. Re-estimate
            // padding if Windows changes the shared period while the device is open.
            if (++matchingBlocks == 8 && currentPeriod != count)
            {
                if (currentPeriod > 0)
                    warmup = readings = 0;
                Volatile.Write(ref currentPeriod, count);
            }

            double ms = count * 1000.0 / Frequency;
            long gap = at - last;
            if (last != 0 && gap > Math.Max(0.04 * Stopwatch.Frequency, 4 * count * ticksPerFrame))
            {
                NoteFault(at);
                frames = 0;
                originCount = oldest = warmup = readings = driftRun = 0;
            }

            last = at;
            long advance = (long)Math.Round(frames * ticksPerFrame);
            long offset = at - advance;

            if (originCount > 0)
            {
                long error = offset - sorted[originCount / 2];
                int side = Math.Abs(error) > Math.Max(Stopwatch.Frequency / 500, count * ticksPerFrame / 2) ? Math.Sign(error) : 0;
                driftRun = side == 0 ? 0 : Math.Sign(driftRun) == side ? driftRun + side : side;
                if (Math.Abs(driftRun) >= 8)
                    originCount = oldest = driftRun = 0;
            }

            // Insertion into a bounded sorted window. No locks, allocations or I/O.
            if (originCount == origins.Length)
            {
                long expired = origins[oldest];
                int i = 0;
                while (sorted[i] != expired) i++;
                for (; i < originCount - 1; i++) sorted[i] = sorted[i + 1];
                originCount--;
            }

            origins[oldest] = offset;
            oldest = (oldest + 1) % origins.Length;
            int insert = originCount++;
            while (insert > 0 && sorted[insert - 1] > offset)
            {
                sorted[insert] = sorted[insert - 1];
                insert--;
            }
            sorted[insert] = offset;

            if (warmup < 64)
                warmup++;
            else if (readings < queue.Length && pendingBytes >= 0 && pendingBytes <= bytesPerFrame * Frequency / 2)
            {
                double padding = pendingBytes * 1000.0 / bytesPerFrame / Frequency;
                int location = readings++;
                while (location > 0 && queue[location - 1] > padding)
                {
                    queue[location] = queue[location - 1];
                    location--;
                }
                queue[location] = padding;
            }

            // ASIO reports the entire callback-to-output delay after Start. It needs
            // neither a WASAPI padding probe nor another buffer added to it.
            double paddingMs = DriverLatencyMs ?? (readings == 0 ? 0 : queue[readings / 2]);
            var sample = new OutputBlock(sorted[originCount / 2] + advance, ms, paddingMs, DriverLatencyMs.HasValue || readings == queue.Length);
            frames += count;
            int nextVersion = unchecked(version + 1);
            published[nextVersion & 1] = sample;
            Volatile.Write(ref version, nextVersion);
        }

        internal void NoteFault(long at)
        {
            if (at - lastFault > Stopwatch.Frequency * 2) consecutiveFaults = 0;
            if (++consecutiveFaults >= 3) recover = true;
            lastFault = at;
        }
    }
}
