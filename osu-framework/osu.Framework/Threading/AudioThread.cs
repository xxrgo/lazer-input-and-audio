// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using osu.Framework.Statistics;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using ManagedBass;
using ManagedBass.Mix;
using ManagedBass.Wasapi;
using osu.Framework.Audio;
using osu.Framework.Bindables;
using osu.Framework.Development;
using osu.Framework.Latency;
using osu.Framework.Logging;
using osu.Framework.Platform.Linux.Native;

namespace osu.Framework.Threading
{
    public class AudioThread : GameThread
    {
        public AudioThread()
            : base(name: "Audio")
        {
            OnNewFrame += onNewFrame;
            PreloadBass();
        }

        public override bool IsCurrent => ThreadSafety.IsAudioThread;

        internal sealed override void MakeCurrent()
        {
            base.MakeCurrent();

            ThreadSafety.IsAudioThread = true;
        }

        internal override IEnumerable<StatisticsCounterType> StatisticsCounters => new[]
        {
            StatisticsCounterType.TasksRun,
            StatisticsCounterType.Tracks,
            StatisticsCounterType.Samples,
            StatisticsCounterType.SChannels,
            StatisticsCounterType.Components,
            StatisticsCounterType.MixChannels,
        };

        private readonly List<AudioManager> managers = new List<AudioManager>();

        private static readonly HashSet<int> initialised_devices = new HashSet<int>();

        private static readonly GlobalStatistic<double> cpu_usage = GlobalStatistics.Get<double>("Audio", "Bass CPU%");

        private long frameCount;
        private const LatencyMode deviceOptions = LatencyMode.AudioBuffer | LatencyMode.NegotiateOutput | LatencyMode.AsioOutput;
        private const LatencyMode outputOptions = deviceOptions | LatencyMode.RatePreparation;
        private LatencyMode lastOutputOptions = LatencyLab.Mode & outputOptions;

        private void onNewFrame()
        {
            if (windowsOutput)
            {
                var selected = LatencyLab.Mode & outputOptions;
                var request = AsioRequest.Read(selected);
                var changed = selected ^ lastOutputOptions;
                int? previous = globalMixerHandle.Value;
                bool playing = LatencyLab.PlaybackActive;
                long now = Stopwatch.GetTimestamp();
                if (!playing && (request != lastAsioRequest || (request == null && (changed & deviceOptions) != 0)))
                    startOutput(selected, request);
                else if (asio?.RecoveryRequested(now) == true)
                {
                    closeAsio();
                    AsioSettings.ClearDevices();
                    AsioSettings.SetStatus("Driver interrupted");
                    startFallback();
                }
                else if (!playing && wasapi != null && (changed & LatencyMode.AudioBuffer) != 0)
                {
                    // A shared period change after an ASIO failure is not a driver retry.
                    lastOutputOptions = selected;
                    startFallback();
                }
                else if (wasapi != null && (lastOutputOptions & deviceOptions) != 0)
                {
                    wasapi.Update(now, playing);
                    if (wasapi.Current == null && previous != null)
                        restoreBassOutput();
                }

                if (!playing)
                    lastOutputOptions = selected;
                if (previous != globalMixerHandle.Value || (!playing && (changed & LatencyMode.RatePreparation) != 0))
                    updateAudioManagers();
            }

            if (frameCount++ % 1000 == 0)
                cpu_usage.Value = Bass.CPUUsage;

            lock (managers)
            {
                for (int i = 0; i < managers.Count; i++)
                {
                    var m = managers[i];
                    m.Update();
                }
            }
        }

        internal void RegisterManager(AudioManager manager)
        {
            lock (managers)
            {
                if (managers.Contains(manager))
                    throw new InvalidOperationException($"{manager} was already registered");

                managers.Add(manager);
            }

            manager.GlobalMixerHandle.BindTo(globalMixerHandle);
        }

        internal void UnregisterManager(AudioManager manager)
        {
            lock (managers)
                managers.Remove(manager);

            manager.GlobalMixerHandle.UnbindFrom(globalMixerHandle);
        }

        protected override void OnExit()
        {
            base.OnExit();

            lock (managers)
            {
                // AudioManagers are iterated over backwards since disposal will unregister and remove them from the list.
                for (int i = managers.Count - 1; i >= 0; i--)
                {
                    var m = managers[i];

                    m.Dispose();

                    // Audio component disposal (including the AudioManager itself) is scheduled and only runs when the AudioThread updates.
                    // But the AudioThread won't run another update since it's exiting, so an update must be performed manually in order to finish the disposal.
                    m.Update();
                }

                managers.Clear();
            }

            // Safety net to ensure we have freed all devices before exiting.
            // This is mainly required for device-lost scenarios.
            // See https://github.com/ppy/osu-framework/pull/3378 for further discussion.
            foreach (int d in initialised_devices.ToArray())
                FreeDevice(d);
        }

        #region BASS Initialisation

        // TODO: All this bass init stuff should probably not be in this class.

        private WasapiProcedure? wasapiProcedure;
        private WasapiNotifyProcedure? wasapiNotifyProcedure;
        private bool windowsOutput;
        private bool useWasapi;
        private AsioRequest? lastAsioRequest;
        private AsioOutput? asio;
        private WasapiOutput? wasapi;
        private int wasapiGeneration;
        private (int Frequency, int Channels) mixerFormat;

        /// <summary>
        /// If a global mixer is being used, this will be the BASS handle for it.
        /// If non-null, all game mixers should be added to this mixer.
        /// </summary>
        private readonly Bindable<int?> globalMixerHandle = new Bindable<int?>();

        internal bool InitDevice(int deviceId, bool useExperimentalWasapi)
        {
            Debug.Assert(ThreadSafety.IsAudioThread);
            Trace.Assert(deviceId != -1); // The real device ID should always be used, as the -1 device has special cases which are hard to work with.

            // Release our own exclusive stream before BASS opens its playback device.
            if (wasapi?.IsExclusive == true || asio != null)
                freeOutput();

            // Try to initialise the device, or request a re-initialise.
            if (!Bass.Init(deviceId, Flags: (DeviceInitFlags)128)) // 128 == BASS_DEVICE_REINIT
                return false;

            freeOutput();
            windowsOutput = RuntimeInfo.OS == RuntimeInfo.Platform.Windows && deviceId != Bass.NoSoundDevice;
            useWasapi = useExperimentalWasapi;
            if (windowsOutput)
            {
                var selected = LatencyLab.Mode & outputOptions;
                startOutput(selected, AsioRequest.Read(selected));
            }

            initialised_devices.Add(deviceId);
            return true;
        }

        internal void FreeDevice(int deviceId)
        {
            Debug.Assert(ThreadSafety.IsAudioThread);

            int selectedDevice = Bass.CurrentDevice;

            freeOutput();

            if (canSelectDevice(deviceId))
            {
                Bass.CurrentDevice = deviceId;
                Bass.Free();
            }

            if (selectedDevice != deviceId && canSelectDevice(selectedDevice))
                Bass.CurrentDevice = selectedDevice;

            initialised_devices.Remove(deviceId);

            static bool canSelectDevice(int deviceId) => Bass.GetDeviceInfo(deviceId, out var deviceInfo) && deviceInfo.IsInitialized;
        }

        /// <summary>
        /// Makes BASS available to be consumed.
        /// </summary>
        internal static void PreloadBass()
        {
            if (RuntimeInfo.OS == RuntimeInfo.Platform.Linux)
            {
                // required for the time being to address libbass_fx.so load failures (see https://github.com/ppy/osu/issues/2852)
                Library.Load("libbass.so", Library.LoadFlags.RTLD_LAZY | Library.LoadFlags.RTLD_GLOBAL);
            }
        }

        private void startOutput(LatencyMode selected, AsioRequest? request)
        {
            closeAsio();
            lastOutputOptions = selected;
            lastAsioRequest = request;
            if (request is { } settings)
            {
                if (!LatencyLab.PlaybackActive && tryStartAsio(settings))
                    return;

                if (LatencyLab.PlaybackActive)
                {
                    // Device recovery or a start interrupted by play. Retry when idle.
                    lastAsioRequest = null;
                    AsioSettings.SetStatus("Waiting for playback to end");
                }
            }
            else
                AsioSettings.SetStatus("Off");

            startFallback();
        }

        private bool tryStartAsio(AsioRequest request)
        {
            bool canStart() => !LatencyLab.PlaybackActive && AsioRequest.Read(LatencyLab.Mode) == request;

            var driver = BassAsioDriver.TryLoad();
            if (driver == null)
            {
                AsioSettings.ClearDevices();
                AsioSettings.SetStatus("bassasio.dll 1.4.3 unavailable");
                return false;
            }

            var candidate = new AsioOutput(driver, (handle, buffer, length) => Bass.ChannelGetData(handle, buffer, length));
            try
            {
                bool started = candidate.TryStart(request, rate => prepareGlobalMixer(rate, 2), canStart, releaseWasapi);
                AsioSettings.SetDevices(driver.Devices, candidate.BufferSizes, candidate.OutputPairCount);
                if (!started)
                {
                    AsioSettings.SetStatus(candidate.Status);
                    return false;
                }

                asio = candidate;
                OutputTimeline.SetDevice(asio.Timeline);
                AsioSettings.SetStatus(asio.Status);
                return true;
            }
            catch (Exception ex) when (ex is NotSupportedException or System.Runtime.InteropServices.MarshalDirectiveException)
            {
                AsioSettings.ClearDevices();
                AsioSettings.SetStatus("Native callbacks unavailable");
                return false;
            }
            finally
            {
                if (asio != candidate)
                    candidate.Dispose();
            }

            void releaseWasapi()
            {
                closeWasapiStream();
                wasapi = null;
            }
        }

        private void startFallback()
        {
            if (!useWasapi)
            {
                if (globalMixerHandle.Value != null || lastAsioRequest != null)
                    restoreBassOutput();
                return;
            }

            wasapi ??= createWasapi();
            wasapi.Start(lastOutputOptions, LatencyLab.RequestedPeriodMs, Stopwatch.GetTimestamp());
            if (wasapi.Current == null)
                restoreBassOutput();
        }

        private WasapiOutput createWasapi()
        {
            Logger.Log("Attempting local BassWasapi initialisation");
            int wasapiDevice = -1;

            // BASS and WASAPI indices differ. Match the Windows endpoint ID for a named device.
            // AudioManager enables BASS_CONFIG_DEV_DEFAULT, so index 1 follows Windows.
            if (Bass.CurrentDevice > 1)
            {
                string driver = Bass.GetDeviceInfo(Bass.CurrentDevice).Driver;

                if (!string.IsNullOrEmpty(driver))
                {
                    // Guard against a driver failing to signal the end of the list.
                    for (int index = 0; index < 16384; index++)
                    {
                        if (!BassWasapi.GetDeviceInfo(index, out WasapiDeviceInfo info))
                            break;

                        if (info.IsEnabled && !info.IsInput && !info.IsLoopback && info.ID == driver)
                        {
                            wasapiDevice = index;
                            break;
                        }
                    }
                }
            }

            return new WasapiOutput(wasapiDevice, openWasapi);
        }

        private OutputTimeline? openWasapi(WasapiRequest request)
        {
            // Playback can begin while Windows is opening the device or between buffer attempts.
            static bool canStartExclusive() => LatencyLab.Has(LatencyMode.NegotiateOutput) &&
                                               !LatencyLab.Has(LatencyMode.AsioOutput) && !LatencyLab.PlaybackActive;

            float defaultPeriod = 0;

            // Device indices can change between enumeration and the end of warmup.
            // Verify the endpoint again before taking it away from other applications.
            if (request.Exclusive)
            {
                if (!canStartExclusive() || !BassWasapi.GetDeviceInfo(request.Device, out var candidate) ||
                    !candidate.IsEnabled || candidate.IsInput || candidate.IsLoopback || candidate.ID != OutputTimeline.Device?.Endpoint.Id)
                    return null;

                if (Bass.CurrentDevice == 1 ? !candidate.IsDefault : candidate.ID != Bass.GetDeviceInfo(Bass.CurrentDevice).Driver)
                    return null;

                defaultPeriod = (float)candidate.DefaultUpdatePeriod;
            }

            closeWasapiStream();

            // This is intentionally initialised inline and stored to a field.
            // If we don't do this, it gets GC'd away.
            wasapiProcedure ??= (buffer, length, _) =>
            {
                if (globalMixerHandle.Value == null)
                    return 0;

                var output = OutputTimeline.Device;
                if (output == null || !OutputTimeline.Measuring)
                    return Bass.ChannelGetData(globalMixerHandle.Value!.Value, buffer, length);

                long at = Stopwatch.GetTimestamp();
                // This is a pre-write probe. The pending byte count excludes the new block.
                int queued = output.Snapshot.Ready ? -1 : BassWasapi.GetData(IntPtr.Zero, (int)DataFlags.Available);
                output.BeginMix();
                try
                {
                    int mixed = Bass.ChannelGetData(globalMixerHandle.Value!.Value, buffer, length);
                    output.Submit(at, length, queued);
                    if (mixed != length) output.NoteFault(at);
                    return Math.Max(0, mixed);
                }
                finally
                {
                    output.EndMix();
                }
            };

            wasapiNotifyProcedure ??= (notify, device, generation) =>
            {
                if (notify is not (WasapiNotificationType.DefaultOutput or WasapiNotificationType.Fail or WasapiNotificationType.Disabled))
                    return;

                // Never free from a native callback. A delayed failure for a previous
                // stream must not tear down its replacement, even on the same device.
                Scheduler.Add(() =>
                {
                    if (generation != wasapiGeneration || wasapi?.Current == null)
                        return;

                    // A pending profile switch will already reopen the selected endpoint.
                    if (((LatencyLab.Mode ^ lastOutputOptions) & deviceOptions) != 0)
                        return;

                    int? previous = globalMixerHandle.Value;
                    wasapi.DeviceChanged(device, notify == WasapiNotificationType.DefaultOutput, Stopwatch.GetTimestamp());
                    if (wasapi.Current == null)
                        restoreBassOutput();
                    if (previous != globalMixerHandle.Value)
                        updateAudioManagers();
                });
            };

            var flags = WasapiInitFlags.EventDriven | WasapiInitFlags.AutoFormat;
            if (request.Exclusive)
                flags |= WasapiInitFlags.Exclusive;
            if (!request.TryInitialise(defaultPeriod, initialise))
                return null;

            (bool Success, Errors Error) initialise(float buffer)
            {
                if (request.Exclusive && !canStartExclusive())
                    return default;

                bool success = BassWasapi.Init(request.Device, Procedure: wasapiProcedure, Flags: flags, Buffer: buffer, Period: request.Period);
                return (success, success ? Errors.OK : Bass.LastError);
            }

            if (!BassWasapi.GetInfo(out var format) || format.Frequency <= 0 || format.Channels <= 0 ||
                format.IsExclusive != request.Exclusive || !format.IsEventDriven)
            {
                BassWasapi.Free();
                return null;
            }

            if (prepareGlobalMixer(format.Frequency, format.Channels) == 0)
            {
                BassWasapi.Free();
                return null;
            }

            int index = BassWasapi.CurrentDevice;
            var endpoint = BassWasapi.GetDeviceInfo(index, out var info)
                ? new WasapiEndpoint(index, info.ID, (float)info.MinimumUpdatePeriod)
                : new WasapiEndpoint(index, null, 0);
            var timeline = new OutputTimeline(format.Frequency, format.Channels)
            {
                Endpoint = endpoint,
                Mode = request.Mode
            };

            OutputTimeline.SetDevice(timeline);
            bool notifications = BassWasapi.SetNotify(wasapiNotifyProcedure, ++wasapiGeneration);
            if ((request.Exclusive && (!notifications || !canStartExclusive())) || !BassWasapi.Start())
            {
                closeWasapiStream();
                return null;
            }

            return timeline;
        }

        private int prepareGlobalMixer(int frequency, int channels)
        {
            // Preserve the active graph across same-format backend and period changes.
            if (globalMixerHandle.Value is int existing && mixerFormat == (frequency, channels))
                return existing;

            freeGlobalMixer();
            int handle = BassMix.CreateMixerStream(frequency, channels, BassFlags.MixerNonStop | BassFlags.Decode | BassFlags.Float);
            if (handle != 0)
            {
                mixerFormat = (frequency, channels);
                globalMixerHandle.Value = handle;
            }
            return handle;
        }

        private void closeAsio()
        {
            if (asio == null)
                return;

            asio.Dispose();
            OutputTimeline.SetDevice(null);
            asio = null;
        }

        private void closeWasapiStream()
        {
            if (globalMixerHandle.Value == null || OutputTimeline.Device == null || asio != null)
                return;

            wasapiGeneration++;
            BassWasapi.SetNotify(null!);
            BassWasapi.Stop();
            OutputTimeline.SetDevice(null);
            BassWasapi.Free();
        }

        private void freeGlobalMixer()
        {
            if (globalMixerHandle.Value is int handle)
                Bass.StreamFree(handle);
            globalMixerHandle.Value = null;
        }

        private void freeOutput()
        {
            windowsOutput = false;
            closeAsio();
            AsioSettings.SetStatus("Off");
            closeWasapiStream();
            freeGlobalMixer();
            wasapi = null;
        }

        private void restoreBassOutput()
        {
            Logger.Log("Resuming BASS playback.", level: LogLevel.Important);
            // Keep the controller so a later profile change can retry shared audio.
            closeWasapiStream();
            freeGlobalMixer();
            // Windows can stop ordinary BASS playback when exclusive control is granted.
            if (!Bass.Start())
                Bass.Init(Bass.CurrentDevice, Flags: (DeviceInitFlags)128);
        }

        private void updateAudioManagers()
        {
            AudioManager[] currentManagers;

            lock (managers)
                currentManagers = managers.ToArray();

            int currentDevice = Bass.CurrentDevice;

            foreach (var manager in currentManagers)
                manager.UpdateDevice(currentDevice);
        }

        #endregion
    }
}
