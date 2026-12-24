// Licensed under the MIT Licence. See LICENCE at the repository root.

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

        public static readonly LatencyMode[] Presets = [LatencyMode.Stock, InputOnly, AudioTiming, Combined, LatencyMode.All];

        private readonly OsuConfigManager config;
        private object? player;

        public bool Playing => player != null;
        public int Revision { get; private set; }
        public LatencyMode A => (LatencyMode)config.Get<int>(OsuSetting.InputTimingA);
        public LatencyMode B => (LatencyMode)config.Get<int>(OsuSetting.InputTimingB);
        public bool SelectedB => config.Get<bool>(OsuSetting.UseInputTimingB);
        public LatencyMode Selected => SelectedB ? B : A;

        public LatencyProfiles(OsuConfigManager config)
        {
            this.config = config;
            LatencyLab.Configure(Selected);
        }

        public void Choose(bool slotB)
        {
            config.SetValue(OsuSetting.UseInputTimingB, slotB);
            changed();
        }

        public void Edit(bool slotB, LatencyMode mode)
        {
            config.SetValue(slotB ? OsuSetting.InputTimingB : OsuSetting.InputTimingA, (int)(mode & LatencyMode.All));
            changed();
        }

        // A break or pause releases the input reader but keeps this play's selection.
        public void Enter(object owner)
        {
            player = owner;
            Revision++;
        }

        public void Leave(object owner)
        {
            if (player != owner) return;
            player = null;
            changed();
        }

        private void changed()
        {
            if (!Playing)
                LatencyLab.Select(Selected);
            Revision++;
        }

        public static string Name(LatencyMode mode) => mode switch
        {
            LatencyMode.Stock => "Stock",
            InputOnly => "Input only",
            AudioTiming => "Audio timing",
            Combined => "Input + audio timing",
            LatencyMode.All => "All experiments",
            _ => "Custom"
        };
    }
}
