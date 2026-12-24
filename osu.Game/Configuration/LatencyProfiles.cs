// Licensed under the MIT Licence. See LICENCE at the repository root.

using System.Collections.Generic;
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

        private readonly OsuConfigManager config;
        private object? player;

        public bool Playing => player != null;
        public int Revision { get; private set; }
        public LatencyMode Selected { get; private set; }
        public LatencyMode Saved { get; private set; }
        public IReadOnlyDictionary<LatencyMode, string> Presets { get; }

        public LatencyProfiles(OsuConfigManager config)
        {
            this.config = config;

            // Preserve both columns from Playtest 1 as presets. Their original values are never overwritten.
            var a = (LatencyMode)config.Get<int>(OsuSetting.InputTimingA);
            var b = (LatencyMode)config.Get<int>(OsuSetting.InputTimingB);
            var presets = new Dictionary<LatencyMode, string>
            {
                [LatencyMode.Stock] = "Stock",
                [Combined] = "Input + song clock",
                [InputOnly] = "Input only",
                [AudioTiming] = "Song clock only",
                // Exclusive output can interrupt other apps. Require its own checkbox.
                [LatencyMode.All & ~LatencyMode.NegotiateOutput] = "All except exclusive audio"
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

            if (Selected != LatencyMode.Stock)
                Saved = Selected;
            else if (Saved == LatencyMode.Stock)
                Saved = Combined;

            LatencyLab.Configure(Selected);
        }

        public void Select(LatencyMode mode)
        {
            mode &= LatencyMode.All;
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
                LatencyLab.Select(Selected);
            Revision++;
        }
    }
}
