// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using System.Runtime.InteropServices;
using osu.Framework.Latency;

namespace osu.Framework.Platform.Windows
{
    /// <summary>
    /// Optional MMCSS registration for a dedicated gameplay worker. Enter and dispose
    /// on the same thread, around the synchronous worker loop.
    /// </summary>
    internal sealed class MultimediaScheduling : IDisposable
    {
        private const int avrt_priority_high = 1;
        private readonly IAvrt avrt;
        private nint handle;

        private MultimediaScheduling(IAvrt avrt, nint handle)
        {
            this.avrt = avrt;
            this.handle = handle;
        }

        public static IDisposable? TryEnter(LatencyMode mode) => TryEnter(mode, OperatingSystem.IsWindows(), Avrt.Instance);

        internal static IDisposable? TryEnter(LatencyMode mode, bool windows, IAvrt avrt)
        {
            if (!windows || (mode & LatencyMode.MultimediaScheduling) == 0)
                return null;

            nint handle = 0;
            try
            {
                uint index = 0;
                handle = avrt.Register("Games", ref index);
                if (handle != 0 && avrt.SetPriority(handle, avrt_priority_high))
                    return new MultimediaScheduling(avrt, handle);
            }
            catch (Exception ex) when (unavailable(ex))
            {
                // Keep the worker's existing scheduling if AVRT is unavailable.
            }

            if (handle != 0)
                revert(avrt, handle);

            return null;
        }

        public void Dispose()
        {
            if (handle == 0)
                return;

            revert(avrt, handle);
            handle = 0;
        }

        private static void revert(IAvrt avrt, nint handle)
        {
            try
            {
                avrt.Revert(handle);
            }
            catch (Exception ex) when (unavailable(ex))
            {
                // The dedicated thread is exiting. Continue with its remaining cleanup.
            }
        }

        private static bool unavailable(Exception ex) => ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException;

        internal interface IAvrt
        {
            nint Register(string task, ref uint index);
            bool SetPriority(nint handle, int priority);
            void Revert(nint handle);
        }

        private sealed class Avrt : IAvrt
        {
            public static readonly Avrt Instance = new Avrt();

            public nint Register(string task, ref uint index) => AvSetMmThreadCharacteristicsW(task, ref index);
            public bool SetPriority(nint handle, int priority) => AvSetMmThreadPriority(handle, priority);
            public void Revert(nint handle) => AvRevertMmThreadCharacteristics(handle);

            [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            [DllImport("avrt.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
            private static extern nint AvSetMmThreadCharacteristicsW(string task, ref uint index);

            [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            [DllImport("avrt.dll", ExactSpelling = true)]
            private static extern bool AvSetMmThreadPriority(nint handle, int priority);

            [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            [DllImport("avrt.dll", ExactSpelling = true)]
            private static extern bool AvRevertMmThreadCharacteristics(nint handle);
        }
    }
}
