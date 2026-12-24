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
                Selected = (LatencyMode)selection;
                Saved = (LatencyMode)config.Get<int>(OsuSetting.InputTimingSaved);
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

            config.SetValue(OsuSetting.InputTimingSaved, (int)Saved);
            config.SetValue(OsuSetting.InputTimingSelection, (int)Selected);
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
