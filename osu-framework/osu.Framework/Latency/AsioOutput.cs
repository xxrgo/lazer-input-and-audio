// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace osu.Framework.Latency
{
    internal sealed record AsioRequest(string Device, int BufferFrames, int Refresh, int OutputPair = 0)
    {
        public static AsioRequest? Read(LatencyMode options) => (options & LatencyMode.AsioOutput) != 0 ? AsioSettings.Request : null;
    }

    // BASS_ASIO_INFO starts with a fixed 32-byte name, version and input count.
    [StructLayout(LayoutKind.Explicit, Size = 64)]
    internal struct AsioInfo
    {
        [FieldOffset(40)] public int Outputs;
        [FieldOffset(44)] public int Minimum;
        [FieldOffset(48)] public int Maximum;
        [FieldOffset(52)] public int Preferred;
        [FieldOffset(56)] public int Granularity;

        public readonly List<int> GetBufferSizes(int requested, double rate)
        {
            ReadOnlySpan<int> candidates = [Minimum, Preferred, Maximum, requested, 32, 48, 64, 96, 128, 192, 256, 384, 512, 768, 1024, 1536, 2048];
            var sizes = new List<int>();
            foreach (int frames in candidates)
            {
                if (frames <= rate / 2 && supports(frames) && !sizes.Contains(frames))
                    sizes.Add(frames);
            }

            sizes.Sort();
            return sizes;
        }

        private readonly bool supports(int frames)
        {
            if (Minimum <= 0 || frames < Minimum || frames > Maximum || Granularity < -1)
                return false;

            // The driver can explicitly prefer a size such as 48 even when
            // the other sizes it accepts are powers of two.
            if (frames == Preferred) return true;

            return Granularity switch
            {
                -1 => (frames & (frames - 1)) == 0,
                > 0 => (frames - Minimum) % Granularity == 0,
                _ => false
            };
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate int AsioProcedure(int input, int channel, nint buffer, int length, nint user);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate void AsioNotification(int notification, nint user);

    internal interface IAsioDriver : IDisposable
    {
        string[] Devices { get; }
        bool Init(int device);
        int Device { get; }
        double Rate { get; }
        AsioInfo GetInfo();
        bool EnableStereo(int firstChannel, AsioProcedure callback, AsioNotification notification);
        bool Start(int frames);
        int OutputLatency { get; }
    }

    /// <summary>
    /// One driver lifetime. Callbacks only refer to this session's mixer and
    /// timeline, even if a reset notification arrives during teardown.
    /// </summary>
    internal sealed class AsioOutput(IAsioDriver driver, Func<int, nint, int, int> mix) : IDisposable
    {
        public string Status { get; private set; } = "Driver unavailable";
        public IReadOnlyList<int> BufferSizes { get; private set; } = Array.Empty<int>();
        public int OutputPairCount { get; private set; }
        public OutputTimeline Timeline => timeline!;

        private volatile OutputTimeline? timeline;
        private volatile bool interrupted;
        private int mixer;
        private int firstChannel;
        private int blockBytes;
        private long started;

        public bool TryStart(AsioRequest request, Func<int, int> prepareMixer, Func<bool> canStart, Action? releaseWasapi = null)
        {
            var names = driver.Devices;
            int selection = -1;
            if (request.Device.Length != 0)
            {
                selection = Array.IndexOf(names, request.Device);
                if (selection < 0 || Array.LastIndexOf(names, request.Device) != selection)
                    return false;
            }

            if (names.Length == 0 || !canStart())
                return false;

            releaseWasapi?.Invoke();
            if (!canStart() || !driver.Init(selection))
                return false;

            int index = driver.Device;
            if ((uint)index >= (uint)names.Length || (selection >= 0 && index != selection))
                return false;

            var info = driver.GetInfo();
            double rate = driver.Rate;
            Status = "Unsupported driver format";
            if (info.Outputs < 2 || rate is not (>= 8000 and <= 768000) || rate != Math.Truncate(rate))
                return false;

            // Only complete adjacent pairs can accept an interleaved stereo mix.
            // Rate changes can remove outputs. Never silently redirect to 1/2.
            OutputPairCount = info.Outputs / 2;
            if ((uint)request.OutputPair >= (uint)OutputPairCount)
            {
                Status = "Select an available ASIO output pair";
                return false;
            }
            firstChannel = request.OutputPair * 2;

            Status = "Unsupported buffer size";
            var sizes = info.GetBufferSizes(request.BufferFrames, rate);
            int frames = request.BufferFrames == 0 ? info.Preferred : request.BufferFrames;
            if (!sizes.Contains(frames))
            {
                BufferSizes = sizes.AsReadOnly();
                return false;
            }

            Status = "Could not start stereo output";
            blockBytes = frames * 2 * sizeof(float);
            if (!canStart() || !driver.EnableStereo(firstChannel, render, (_, _) => interrupted = true))
                return false;

            // Start can invoke the callback synchronously. Return silence until the
            // driver has confirmed the format and reported its actual output delay.
            if (interrupted || !canStart() || !driver.Start(request.BufferFrames == 0 ? -1 : frames))
                return false;

            Status = "Invalid driver timing";
            int latency = driver.OutputLatency;
            if (latency <= 0 || latency > rate / 2 || driver.Rate != rate || interrupted || !canStart())
                return false;

            Status = "Mixer unavailable";
            mixer = prepareMixer((int)rate);
            if (mixer == 0 || interrupted || !canStart())
                return false;

            double delay = latency * 1000.0 / rate;
            BufferSizes = sizes.AsReadOnly();
            Status = $"{names[index]} · Out {firstChannel + 1}/{firstChannel + 2} · {rate:0} Hz · {frames} frames · {delay:0.##} ms reported delay";
            started = Stopwatch.GetTimestamp();
            timeline = new OutputTimeline((int)rate, 2)
            {
                Mode = OutputMode.Asio,
                DriverLatencyMs = delay,
                DriverBlockMs = frames * 1000.0 / rate
            };
            return true;
        }

        public bool RecoveryRequested(long now) =>
            interrupted || Timeline.RecoveryRequested || now - Math.Max(started, Timeline.Snapshot.StartTicks) > 2 * Stopwatch.Frequency;

        private int render(int input, int channel, nint buffer, int length, nint user)
        {
            var output = timeline;
            if (output == null || interrupted)
                return 0;

            if (input != 0 || channel != firstChannel || buffer == 0 || length != blockBytes)
            {
                interrupted = true;
                return 0;
            }

            long at = Stopwatch.GetTimestamp();
            output.BeginMix();
            try
            {
                int mixed = mix(mixer, buffer, length);
                output.Submit(at, length, -1);
                if (mixed != length)
                    output.NoteFault(at);
                return Math.Clamp(mixed, 0, length);
            }
            catch (Exception)
            {
                // Never unwind managed exceptions through the driver's native thread.
                interrupted = true;
                return 0;
            }
            finally
            {
                output.EndMix();
            }
        }

        public void Dispose()
        {
            interrupted = true;
            driver.Dispose();
        }
    }
}
