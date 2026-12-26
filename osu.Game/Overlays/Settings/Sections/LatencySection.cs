// Licensed under the MIT Licence. See LICENCE at the repository root.

using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using osu.Framework.Allocation;
using osu.Framework.Extensions;
using osu.Framework.Graphics;
using osu.Framework.Latency;
using osu.Framework.Localisation;
using osu.Framework.Screens;
using osu.Game.Configuration;
using osu.Game.Graphics;
using osu.Game.Graphics.Containers;
using osu.Game.Graphics.Sprites;
using osu.Game.Graphics.UserInterfaceV2;
using osu.Game.Screens;
using osu.Game.Screens.Select;
using osu.Game.Screens.Utility;

namespace osu.Game.Overlays.Settings.Sections
{
    internal sealed partial class LatencySection : SettingsSection
    {
        public override LocalisableString Header => "Input and audio";
        public override bool IsPresent => base.IsPresent && profiles?.BlindTesting != true;
        public override Drawable CreateIcon() => new OsuSpriteText { Text = "A/B", Font = OsuFont.GetFont(size: 17, weight: FontWeight.Bold) };

        private readonly LatencyProfiles profiles;
        private readonly Dictionary<LatencyMode, FormCheckBox> switches = [];
        private readonly PresetDropdown preset;
        private readonly SettingsButtonV2 compare = new SettingsButtonV2();
        private readonly SettingsButtonV2 blind = new SettingsButtonV2
        {
            Text = "Start a blind test",
            Keywords = ["A/B", "latency certifier", "comparison"]
        };
        private readonly OsuTextFlowContainer status = paragraph();
        private readonly OsuTextFlowContainer audio = paragraph();
        private readonly OsuTextFlowContainer timings = paragraph();
        private Task<string>? displayedTiming;
        private AsioControls? asio;
        private bool updating;
        private int revision = -1;
        private double nextAudioRead;

        public LatencySection(LatencyProfiles profiles)
        {
            this.profiles = profiles;
            preset = new PresetDropdown(profiles.Presets) { Caption = "Preset", Items = profiles.Presets.Keys };
        }

        private static OsuTextFlowContainer paragraph() => new OsuTextFlowContainer(t => t.Font = OsuFont.Style.Caption1)
        {
            Padding = SettingsPanel.CONTENT_PADDING,
            RelativeSizeAxes = Axes.X,
            AutoSizeAxes = Axes.Y
        };

        [BackgroundDependencyLoader]
        private void load(IPerformFromScreenRunner? performer)
        {
            blind.Action = () =>
            {
                if (!profiles.Playing && !profiles.BlindTesting)
                    performer?.PerformFromScreen(screen => screen.Push(new BlindTestScreen()), [typeof(SoloSongSelect)]);
            };
            BuildControls();
        }

        internal void BuildControls()
        {
            var controls = new Group("Compare with stock");
            Add(controls);
            controls.Add(status);
            compare.Action = profiles.Compare;
            controls.Add(compare);
            controls.Add(new SettingsItemV2(preset) { ShowRevertToDefaultButton = false });
            controls.Add(blind);
            preset.Current.ValueChanged += selection => profiles.Select(selection.NewValue);

            foreach (var items in LatencyOption.All.Where(option => profiles.Supported.HasFlag(option.Bit)).GroupBy(option => option.Group))
            {
                var group = new Group(items.Key);
                if (items.Key == LatencyOption.Output)
                    group.Add(audio);

                foreach (var item in items)
                {
                    var toggle = new FormCheckBox { Caption = item.Title, HintText = item.Description };
                    toggle.Current.ValueChanged += value =>
                    {
                        if (!updating)
                            profiles.Select(value.NewValue ? profiles.Selected | item.Bit : profiles.Selected & ~item.Bit);
                    };
                    switches.Add(item.Bit, toggle);
                    group.Add(new SettingsItemV2(toggle) { Keywords = ["A/B", "latency", item.Group, item.Bit.ToString()] });
                    if (item.Bit == LatencyMode.AsioOutput)
                        asio = new AsioControls(group, profiles);
                }

                Add(group);
            }

            var diagnostics = new Group("Diagnostics");
            var record = new FormCheckBox
            {
                Caption = "Record frame timings",
                HintText = "Show slow frames and input timing here after an osu! or mania play. Works with A and B. Timings stay in memory.",
                Current = profiles.RecordFrameTimings
            };
            diagnostics.Add(new SettingsItemV2(record) { Keywords = ["hitches", "stutter", "latency"] });
            diagnostics.Add(timings);
            record.Current.BindValueChanged(v => timings.Alpha = v.NewValue ? 1 : 0, true);
            Add(diagnostics);

            RefreshChoices();
        }

        internal void RefreshChoices()
        {
            revision = profiles.Revision;
            updating = true;
            preset.Current.Value = profiles.Selected;
            foreach (var (bit, toggle) in switches)
                toggle.Current.Value = profiles.Selected.HasFlag(bit);
            updating = false;
            asio?.Refresh(true);

            int count = BitOperations.PopCount((uint)profiles.Saved);
            string changes = count == 1 ? "1 change" : $"{count} changes";
            bool stock = profiles.Selected == LatencyMode.Stock;
            compare.Text = stock ? $"Try {changes} (B)" : "Compare with stock (A)";
            blind.Enabled.Value = !profiles.Playing && BlindComparison.CanCompare(profiles.Saved);
            blind.TooltipText = profiles.Playing
                ? "Finish your play before starting a blind test."
                : !blind.Enabled.Value ? "Choose a live gameplay preset. Device switching and automatic play are outside this test."
                : "Play the same osu! or mania map with stock timing and your saved mix in a hidden order. Audio device settings stay fixed.";
            status.Text = profiles.Playing && (profiles.Selected != LatencyLab.Mode || profiles.AsioChangePending)
                ? "Your changes will apply after this play."
                : stock ? "A · Stock. Turn on any option below to try it on its own." : $"B · {changes} enabled. Switching to stock saves your choices.";
            nextAudioRead = 0;
        }

        protected override void Update()
        {
            base.Update();
            if (revision != profiles.Revision)
                RefreshChoices();

            if (!profiles.Playing && profiles.LastTiming is { IsCompletedSuccessfully: true } report && displayedTiming != report)
            {
                displayedTiming = report;
                timings.Text = report.GetResultSafely();
            }

            if (audio.Parent == null || Time.Current < nextAudioRead) return;
            nextAudioRead = Time.Current + 500;
            asio?.Refresh(false);
            var device = OutputTimeline.Device;
            bool useAsio = asio != null && LatencyLab.Has(LatencyMode.AsioOutput);
            if (device?.Mode == OutputMode.Asio)
            {
                audio.Text = $"ASIO · {AsioSettings.Status}";
                return;
            }
            if (device == null)
            {
                audio.Text = useAsio
                    ? $"ASIO · {AsioSettings.Status}\nStandard audio selected"
                    : "Measuring the audio buffer requires a supported Windows device with legacy audio off.";
                return;
            }

            string period = device.DetectedPeriodMs is double ms ? $"{ms:0.##} ms" : "measuring";
            var block = device.Snapshot;
            string queue = block.Ready ? $"{block.PaddingMs:0.##} ms" : "measuring";
            string mode = device.Mode switch
            {
                OutputMode.Exclusive => "Exclusive",
                OutputMode.Comparing => "Comparing shared and exclusive",
                OutputMode.SharedRefused => "Shared (exclusive unavailable)",
                OutputMode.SharedSlower => "Shared (no clear improvement)",
                OutputMode.SharedUnverified => "Shared (no reliable comparison)",
                OutputMode.SharedRecovery => "Shared (output recovered)",
                _ => "Shared"
            };
            string message = !OutputTimeline.Measuring || block.StartTicks == 0
                ? $"WASAPI · {mode} · {device.Frequency:N0} Hz"
                : $"WASAPI · {mode} · Buffer {period} · Queue {queue}";
            audio.Text = useAsio ? $"ASIO · {AsioSettings.Status}\n{message}" : message;
        }

        private sealed partial class PresetDropdown(IReadOnlyDictionary<LatencyMode, string> names) : FormDropdown<LatencyMode>
        {
            protected override LocalisableString GenerateItemText(LatencyMode item) => names.GetValueOrDefault(item, "Custom");
        }

        private sealed partial class Group(string name) : SettingsSubsection
        {
            protected override LocalisableString Header => name;
        }
    }
}
