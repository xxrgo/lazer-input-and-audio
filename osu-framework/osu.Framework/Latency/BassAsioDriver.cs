// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace osu.Framework.Latency
{
    /// <summary>
    /// Optional BASSASIO 1.4.3 binding. Resolve every required export before opening
    /// a device. No registration, PATH lookup or process-wide DLL search changes.
    /// </summary>
    internal sealed unsafe class BassAsioDriver : IAsioDriver
    {
        [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern nint LoadLibraryExW(string fileName, nint file, uint flags);

        public static BassAsioDriver? TryLoad()
        {
            if (!OperatingSystem.IsWindows())
                return null;

            string path = Path.Combine(AppContext.BaseDirectory, "bassasio.dll");
            if (!Path.IsPathFullyQualified(path) || !File.Exists(path))
                return null;

            nint library = 0;
            try
            {
                const uint load_library_search_system32 = 0x800;
                library = LoadLibraryExW(path, 0, load_library_search_system32);
                if (library == 0)
                    return null;

                var version = (delegate* unmanaged[Stdcall]<uint>)NativeLibrary.GetExport(library, "BASS_ASIO_GetVersion");
                if (!SupportsVersion(version()))
                    return null;

                var driver = new BassAsioDriver(library);
                library = 0; // Ownership transfers only after every export resolves.
                return driver;
            }
            catch (Exception ex) when (ex is EntryPointNotFoundException or BadImageFormatException or DllNotFoundException)
            {
                // An incomplete or incompatible DLL is equivalent to no ASIO support.
                return null;
            }
            finally
            {
                if (library != 0)
                    NativeLibrary.Free(library);
            }
        }

        // Early 1.4 revisions can still be running the driver host thread
        // after Free returns. See https://www.un4seen.com/forum/?topic=20163.0
        internal static bool SupportsVersion(uint version) => version is >= 0x01040300 and < 0x01050000;

        private nint library;
        private readonly delegate* unmanaged[Stdcall]<int, int, int> init;
        private readonly delegate* unmanaged[Stdcall]<int> getDevice;
        private readonly delegate* unmanaged[Stdcall]<double> getRate;
        private readonly delegate* unmanaged[Stdcall]<AsioInfo*, int> getInfo;
        private readonly delegate* unmanaged[Stdcall]<int, int, nint, nint, int> enable;
        private readonly delegate* unmanaged[Stdcall]<int, int, int, int> join;
        private readonly delegate* unmanaged[Stdcall]<int, int, int, int> setFormat;
        private readonly delegate* unmanaged[Stdcall]<nint, nint, int> setNotify;
        private readonly delegate* unmanaged[Stdcall]<int, int, int> start;
        private readonly delegate* unmanaged[Stdcall]<int, int> getLatency;
        private readonly delegate* unmanaged[Stdcall]<int> stop;
        private readonly delegate* unmanaged[Stdcall]<int> free;

        private bool initialised;
        private bool started;
        private AsioProcedure? render;
        private AsioNotification? notify;

        public string[] Devices { get; } = [];
        public int Device => getDevice();
        public double Rate => getRate();
        public int OutputLatency => getLatency(0);

        private BassAsioDriver(nint module)
        {
            library = module;
            nint export(string name) => NativeLibrary.GetExport(module, "BASS_ASIO_" + name);

            init = (delegate* unmanaged[Stdcall]<int, int, int>)export("Init");
            getDevice = (delegate* unmanaged[Stdcall]<int>)export("GetDevice");
            getRate = (delegate* unmanaged[Stdcall]<double>)export("GetRate");
            getInfo = (delegate* unmanaged[Stdcall]<AsioInfo*, int>)export("GetInfo");
            enable = (delegate* unmanaged[Stdcall]<int, int, nint, nint, int>)export("ChannelEnable");
            join = (delegate* unmanaged[Stdcall]<int, int, int, int>)export("ChannelJoin");
            setFormat = (delegate* unmanaged[Stdcall]<int, int, int, int>)export("ChannelSetFormat");
            setNotify = (delegate* unmanaged[Stdcall]<nint, nint, int>)export("SetNotify");
            start = (delegate* unmanaged[Stdcall]<int, int, int>)export("Start");
            getLatency = (delegate* unmanaged[Stdcall]<int, int>)export("GetLatency");
            stop = (delegate* unmanaged[Stdcall]<int>)export("Stop");
            free = (delegate* unmanaged[Stdcall]<int>)export("Free");

            var setUnicode = (delegate* unmanaged[Stdcall]<int, int>)export("SetUnicode");
            var getDeviceInfo = (delegate* unmanaged[Stdcall]<int, nint*, int>)export("GetDeviceInfo");
            if (setUnicode(1) == 0)
                return;

            var names = new List<string>();
            // BASS_ASIO_DEVICEINFO holds two pointers, name and driver path.
            nint* info = stackalloc nint[2];
            for (int i = 0; i < 256; i++)
            {
                if (getDeviceInfo(i, info) == 0)
                    break;

                string? name = Marshal.PtrToStringUni(info[0]);
                if (string.IsNullOrEmpty(name))
                    return; // Never shift driver indices by skipping a malformed entry.

                names.Add(name);
            }

            Devices = names.ToArray();
        }

        public bool Init(int device)
        {
            // The framework audio thread does not own an STA message loop.
            const int bass_asio_thread = 1;
            return initialised = init(device, bass_asio_thread) != 0;
        }

        public AsioInfo GetInfo()
        {
            AsioInfo info = default;
            return getInfo(&info) != 0 ? info : default;
        }

        public bool EnableStereo(int firstChannel, AsioProcedure callback, AsioNotification notification)
        {
            const int bass_asio_format_float = 0x13;
            render = callback;
            notify = notification;
            return setNotify(Marshal.GetFunctionPointerForDelegate(notify), 0) != 0 &&
                   enable(0, firstChannel, Marshal.GetFunctionPointerForDelegate(render), 0) != 0 &&
                   join(0, firstChannel + 1, firstChannel) != 0 && setFormat(0, firstChannel, bass_asio_format_float) != 0;
        }

        public bool Start(int frames) => started = start(frames, 1) != 0;

        public void Dispose()
        {
            if (library == 0)
                return;

            if (initialised)
            {
                setNotify(0, 0);
                if (started)
                    stop();

                if (free() == 0)
                {
                    // A busy driver may still call us. Keep the disabled callbacks
                    // and module alive rather than unloading code under its thread.
                    GCHandle.Alloc(this);
                    library = 0;
                    return;
                }
            }

            NativeLibrary.Free(library);
            library = 0;
            GC.KeepAlive(this);
        }
    }
}
