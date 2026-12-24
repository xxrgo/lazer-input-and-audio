// Licensed under the MIT Licence. See LICENCE at the repository root.

using System.Collections.Generic;
using System.Linq;
using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Latency;
using osu.Framework.Localisation;
using osu.Game.Configuration;
using osu.Game.Graphics;
using osu.Game.Graphics.Containers;
using osu.Game.Graphics.Sprites;
using osu.Game.Graphics.UserInterface;
using osu.Game.Graphics.UserInterfaceV2;

namespace osu.Game.Overlays.Settings.Sections
{
    internal sealed partial class LatencySection : SettingsSection
    {
        public override LocalisableString Header => "Input and audio";
        public override Drawable CreateIcon() => new OsuSpriteText { Text = "A/B", Font = OsuFont.GetFont(size: 17, weight: FontWeight.Bold) };

        private readonly LatencyProfiles profiles;
        private readonly Dictionary<LatencyMode, (ExperimentPair Pair, SettingsItemV2 Row)> switches = [];
        private readonly OsuTextFlowContainer status = paragraph();
        private readonly OsuTextFlowContainer audio = paragraph();

        private readonly OsuTabControl<string> tabs = new OsuTabControl<string>
        {
            RelativeSizeAxes = Axes.X,
            Height = 40,
            Items = ["A", "B"],
            SelectFirstTabByDefault = false
        };

        private readonly FormDropdown<string> preset = new FormDropdown<string>
        {
            Caption = "Preset for the active profile",
            HintText = "Applies to the selected column.",
            Items = LatencyProfiles.Presets.Select(LatencyProfiles.Name).Append("Custom").ToArray()
        };

        private readonly SettingsButtonV2 copy = new SettingsButtonV2();
        private readonly FormCheckBox onlyDifferent = new FormCheckBox { Caption = "Show differences only" };
        private bool updating;
        private int revision = -1;
        private double nextAudioRead;

        public LatencySection(LatencyProfiles profiles)
        {
            this.profiles = profiles;
        }

        private static OsuTextFlowContainer paragraph() => new OsuTextFlowContainer(t => t.Font = OsuFont.Style.Caption1)
        {
            Padding = SettingsPanel.CONTENT_PADDING,
            RelativeSizeAxes = Axes.X,
            AutoSizeAxes = Axes.Y
        };

        [BackgroundDependencyLoader]
        private void load() => BuildControls();

        internal void BuildControls()
        {
            var controls = new Group("Active profile");
            Add(controls);
            controls.Add(new Container
            {
                RelativeSizeAxes = Axes.X,
                AutoSizeAxes = Axes.Y,
                Padding = SettingsPanel.CONTENT_PADDING,
                Child = tabs
            });
            controls.Add(status);
            controls.Add(new SettingsItemV2(preset) { ShowRevertToDefaultButton = false });
            copy.TooltipText = "Replace the other column with a copy of the selected settings.";
            copy.Action = () => profiles.Edit(!profiles.SelectedB, profiles.Selected);
            controls.Add(copy);
            controls.Add(new SettingsItemV2(onlyDifferent) { ShowRevertToDefaultButton = false });

            foreach (var items in LatencyOption.All.GroupBy(option => option.Group))
            {
                var group = new Group(items.Key);
                if (items.Key == LatencyOption.Output)
                    group.Add(audio);

                foreach (var item in items)
                {
                    var control = new ExperimentPair(item, profiles);
                    var row = new SettingsItemV2(control)
                    {
                        ShowRevertToDefaultButton = false,
                        Keywords = ["A/B", "latency", item.Group, item.Bit.ToString()],
                        Note = { Value = new SettingsNote.Data(item.Description, SettingsNote.Type.Informational) }
                    };
                    switches.Add(item.Bit, (control, row));
                    group.Add(row);
                }
                Add(group);
            }

            tabs.Current.ValueChanged += selection =>
            {
                if (!updating && selection.NewValue != null)
                    profiles.Choose(selection.NewValue == "B");
            };
            preset.Current.ValueChanged += selection =>
            {
                if (updating) return;
                foreach (var value in LatencyProfiles.Presets)
                {
                    if (LatencyProfiles.Name(value) != selection.NewValue) continue;
                    profiles.Edit(profiles.SelectedB, value);
                    return;
                }
                revision = -1;
            };
            onlyDifferent.Current.ValueChanged += _ => revision = -1;
            RefreshProfiles();
        }

        protected override void Update()
        {
            base.Update();
            if (revision != profiles.Revision)
                RefreshProfiles();

            if (Time.Current < nextAudioRead) return;
            nextAudioRead = Time.Current + 500;
            var device = OutputTimeline.Device;
            if (device == null)
            {
                audio.Text = "Buffer detection requires WASAPI. Check the legacy audio setting.";
                return;
            }

            var block = device.Snapshot;
            string period = device.DetectedPeriodMs is double ms ? $"{ms:0.##} ms" : "measuring";
            string queue = block.Ready ? $"{block.PaddingMs:0.##} ms" :
                device.WarmupRemaining > 0 ? "warming up" : $"{device.ValidReadings}/64 samples";
            audio.Text = device.PeriodFrames == 0
                ? $"WASAPI · {device.Frequency:N0} Hz"
                : $"WASAPI · {device.Frequency:N0} Hz · Buffer {period} · Queue {queue}";
        }

        internal void RefreshProfiles()
        {
            revision = profiles.Revision;
            updating = true;
            tabs.Current.Value = profiles.SelectedB ? "B" : "A";
            preset.Current.Value = LatencyProfiles.Name(profiles.Selected);
            copy.Text = profiles.SelectedB ? "Copy B to A" : "Copy A to B";
            var changed = profiles.A ^ profiles.B;
            int count = switches.Keys.Count(flag => (changed & flag) != 0);
            status.Text = profiles.Playing && profiles.Selected != LatencyLab.Mode
                ? "Changes apply after this play."
                : $"A · {LatencyProfiles.Name(profiles.A)}     B · {LatencyProfiles.Name(profiles.B)}     {count} {(count == 1 ? "difference" : "differences")}\n"
                  + $"Turn individual features on or off in column {(profiles.SelectedB ? "B" : "A")}. The other column is for comparison.";

            foreach (var (bit, pair) in switches)
            {
                pair.Pair.Refresh();
                pair.Row.CanBeShown.Value = !onlyDifferent.Current.Value || (changed & bit) != 0;
            }

            nextAudioRead = 0;
            updating = false;
        }

        private sealed partial class Group(string name) : SettingsSubsection
        {
            protected override LocalisableString Header => name;
        }
    }
}
