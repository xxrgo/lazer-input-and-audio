// Licensed under the MIT Licence. See LICENCE at the repository root.

using System.Collections.Generic;
using System.Threading.Tasks;
using osu.Framework;
using osu.Framework.Bindables;
using osu.Framework.Latency;

namespace osu.Game.Configuration
{
    internal sealed class LatencyProfiles
    {
        private const LatencyMode original_input = LatencyMode.NativeInput | LatencyMode.AbsoluteTablet | LatencyMode.EventOrder |
                                                   LatencyMode.EventTime | LatencyMode.LateCursor | LatencyMode.WakeOnInput;

        private const LatencyMode original_clock = LatencyMode.DetectPeriod | LatencyMode.DeviceDelay | LatencyMode.FrameTimeline |
                                                   LatencyMode.MusicClock | LatencyMode.ConfirmJumps;

        // The original starter profile also supplies defaults for older config keys.
        public const LatencyMode Combined = original_input | original_clock;
        public const LatencyMode InputOnly = original_input | LatencyMode.IndependentJudgement | LatencyMode.MultimediaScheduling |
                                             LatencyMode.ContinuousInput | LatencyMode.IndependentUpdate;
        public const LatencyMode AudioTiming = original_clock | LatencyMode.HoldClockOnGap;
        private const LatencyMode live_hitsounds = LatencyMode.ImmediateSamples | LatencyMode.PreloadSamples | LatencyMode.DirectHitsounds;
        public const LatencyMode Gameplay = InputOnly | AudioTiming | live_hitsounds;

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
        private BlindComparison? comparison;

        public bool Playing => player != null;
        public bool BlindTesting => comparison != null;
        public Bindable<bool> RecordFrameTimings => config.GetBindable<bool>(OsuSetting.RecordFrameTimings);
        public TimingHistory? History { get; private set; }
        public Task<string>? LastTiming { get; private set; }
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
                [Gameplay & Supported] = "Input + song clock + hitsounds",
                [InputOnly & Supported] = "Input only",
                [AudioTiming & Supported] = "Song clock only",
                [live_hitsounds | LatencyMode.IndependentJudgement | LatencyMode.IndependentUpdate] = "Judgement + live hitsounds",
                [Combined & Supported] = "Input + song clock (Playtest 4)",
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
            if (BlindTesting) return;
            if (device == AsioDevice && frames == AsioBuffer && outputPair == AsioPair) return;
            config.SetValue(OsuSetting.AsioDeviceName, device);
            config.SetValue(OsuSetting.AsioBufferFrames, frames);
            config.SetValue(OsuSetting.AsioOutputPair, outputPair);
            changed();
        }

        public void Select(LatencyMode mode)
        {
            if (BlindTesting) return;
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

        public BlindComparison? BeginBlindTest()
        {
            if (BlindTesting || Playing || LatencyLab.PlaybackActive || !BlindComparison.CanCompare(Saved))
                return null;

            comparison = new BlindComparison(Selected, Saved, endBlindTest);
            Revision++;
            return comparison;
        }

        private void endBlindTest()
        {
            comparison = null;
            changed();
        }

        // A break or pause releases the input reader but keeps this play's selection.
        public void Enter(object owner)
        {
            player = owner;
            // Keep the same measurement on both sides of a comparison, including across breaks.
            History = !BlindTesting && config.Get<bool>(OsuSetting.RecordFrameTimings) ? new TimingHistory() : null;
            LatencyLab.PlaybackActive = true;
            Revision++;
        }

        public void Leave(object owner)
        {
            if (player != owner) return;
            player = null;
            if (History is { HasSamples: true } history)
                LastTiming = history.DescribeAsync();
            History = null;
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
