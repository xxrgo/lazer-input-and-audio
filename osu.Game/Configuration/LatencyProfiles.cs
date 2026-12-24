// Licensed under the MIT Licence. See LICENCE at the repository root.

using System.Collections.Generic;
using osu.Framework;
using osu.Framework.Latency;

namespace osu.Game.Configuration
{
    internal sealed class LatencyProfiles
    {
        public const LatencyMode InputOnly = LatencyMode.NativeInput | LatencyMode.AbsoluteTablet |
                                             LatencyMode.EventOrder | LatencyMode.EventTime | LatencyMode.LateCursor | LatencyMode.WakeOnInput;

        public const LatencyMode AudioTiming = LatencyMode.DetectPeriod | LatencyMode.DeviceDelay | LatencyMode.FrameTimeline |
                                               LatencyMode.MusicClock | LatencyMode.ConfirmJumps;

        public const LatencyMode Combined = InputOnly | AudioTiming;

        // Playtest 3 clamps larger values to all 25 bits set, enabling exclusive
        // output on downgrade. Store subsequent options in separate config keys.
        private const LatencyMode playtest3_options = (LatencyMode)((1 << 25) - 1);
        private const LatencyMode later_options = LatencyMode.All & ~playtest3_options;

        // These require the Windows raw input reader, MMCSS or the global
        // audio mixer and its output timestamps. The SDL input path is portable.
        private const LatencyMode windows_only = LatencyMode.NativeInput | LatencyMode.MultimediaScheduling |
                                                 LatencyMode.AudioBuffer | LatencyMode.NegotiateOutput | LatencyMode.AsioOutput | LatencyMode.RatePreparation |
                                                 LatencyMode.DeviceDelay | LatencyMode.DetectPeriod | LatencyMode.FrameTimeline |
                                                 LatencyMode.HoldClockOnGap | LatencyMode.ScheduledSamples | LatencyMode.ScheduleKeysounds;

        // Output takeover and uncapped GPU load both require an explicit choice.
        private const LatencyMode manual_options = LatencyMode.NegotiateOutput | LatencyMode.AsioOutput | LatencyMode.UncapGameplay;

        private readonly OsuConfigManager config;
        private object? player;

        public bool Playing => player != null;
        public LatencyMode Supported { get; }
        public int Revision { get; private set; }
        public LatencyMode Selected { get; private set; }
        public LatencyMode Saved { get; private set; }
        public string AsioDevice => config.Get<string>(OsuSetting.AsioDeviceName);
        public int AsioBuffer => config.Get<int>(OsuSetting.AsioBufferFrames);
        public int AsioPair => config.Get<int>(OsuSetting.AsioOutputPair);
        public bool AsioChangePending => Selected.HasFlag(LatencyMode.AsioOutput) &&
                                         (AsioSettings.RequestedDevice != AsioDevice || AsioSettings.RequestedBufferFrames != AsioBuffer ||
                                          AsioSettings.RequestedOutputPair != AsioPair);
        public IReadOnlyDictionary<LatencyMode, string> Presets { get; }

        public LatencyProfiles(OsuConfigManager config)
            : this(config, RuntimeInfo.OS)
        {
        }

        internal LatencyProfiles(OsuConfigManager config, RuntimeInfo.Platform platform)
        {
            this.config = config;
            Supported = platform == RuntimeInfo.Platform.Windows ? LatencyMode.All : LatencyMode.All & ~windows_only;

            // Preserve both columns from Playtest 1 as presets. Their original values are never overwritten.
            var a = (LatencyMode)config.Get<int>(OsuSetting.InputTimingA) & Supported;
            var b = (LatencyMode)config.Get<int>(OsuSetting.InputTimingB) & Supported;
            var presets = new Dictionary<LatencyMode, string>
            {
                [LatencyMode.Stock] = "Stock",
                [Combined & Supported] = "Input + song clock",
                [InputOnly & Supported] = "Input only",
                [AudioTiming & Supported] = "Song clock only",
                [Supported & ~manual_options] = platform == RuntimeInfo.Platform.Windows
                    ? "All except exclusive audio, ASIO and uncapped FPS"
                    : "All except uncapped FPS"
            };

            presets.TryAdd(a, "Previous setup A");
            presets.TryAdd(b, "Previous setup B");
            Presets = presets;

            int selection = config.Get<int>(OsuSetting.InputTimingSelection);
            if (selection == -1)
            {
                bool useB = config.Get<bool>(OsuSetting.UseInputTimingB);
                Selected = useB ? b : a;
                Saved = useB ? a : b;
            }
            else
            {
                Selected = (LatencyMode)selection | ((LatencyMode)config.Get<int>(OsuSetting.InputTimingExtraSelection) & later_options);
                Saved = (LatencyMode)config.Get<int>(OsuSetting.InputTimingSaved) | ((LatencyMode)config.Get<int>(OsuSetting.InputTimingExtraSaved) & later_options);
            }

            Selected &= Supported;
            Saved &= Supported;
            if (Selected != LatencyMode.Stock)
                Saved = Selected;
            else if (Saved == LatencyMode.Stock)
                Saved = Combined & Supported;

            AsioSettings.Configure(AsioDevice, AsioBuffer, AsioPair);
            LatencyLab.Configure(Selected);
        }

        public void SelectAsio(string device, int frames, int outputPair)
        {
            if (device == AsioDevice && frames == AsioBuffer && outputPair == AsioPair) return;
            config.SetValue(OsuSetting.AsioDeviceName, device);
            config.SetValue(OsuSetting.AsioBufferFrames, frames);
            config.SetValue(OsuSetting.AsioOutputPair, outputPair);
            changed();
        }

        public void Select(LatencyMode mode)
        {
            mode &= Supported;
            if (mode == Selected) return;

            Selected = mode;
            if (mode != LatencyMode.Stock)
                Saved = mode;

            config.SetValue(OsuSetting.InputTimingSaved, (int)(Saved & playtest3_options));
            config.SetValue(OsuSetting.InputTimingSelection, (int)(Selected & playtest3_options));
            config.SetValue(OsuSetting.InputTimingExtraSaved, (int)(Saved & later_options));
            config.SetValue(OsuSetting.InputTimingExtraSelection, (int)(Selected & later_options));
            changed();
        }

        public void Compare() => Select(Selected == LatencyMode.Stock ? Saved : LatencyMode.Stock);

        // A break or pause releases the input reader but keeps this play's selection.
        public void Enter(object owner)
        {
            player = owner;
            LatencyLab.PlaybackActive = true;
            Revision++;
        }

        public void Leave(object owner)
        {
            if (player != owner) return;
            player = null;
            LatencyLab.PlaybackActive = false;
            changed();
        }

        private void changed()
        {
            if (!Playing)
            {
                AsioSettings.Configure(AsioDevice, AsioBuffer, AsioPair);
                LatencyLab.Select(Selected);
            }
            Revision++;
        }
    }
}
