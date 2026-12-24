// Licensed under the MIT Licence. See LICENCE at the repository root.

using System.Collections.Generic;
using System.Linq;
using osu.Framework.Latency;
using osu.Framework.Localisation;
using osu.Game.Configuration;
using osu.Game.Graphics.UserInterfaceV2;

namespace osu.Game.Overlays.Settings.Sections
{
    internal sealed partial class LatencySection
    {
        // Only the audio thread contacts drivers. The settings UI reads immutable lists.
        private sealed class AsioControls
        {
            private readonly LatencyProfiles profiles;
            private readonly DriverDropdown driver = new DriverDropdown { Caption = "ASIO driver" };
            private readonly OutputDropdown output = new OutputDropdown
            {
                Caption = "ASIO output pair",
                HintText = "Choose the playback channels routed to your headphones or speakers in your interface mixer."
            };
            private readonly BufferDropdown buffer = new BufferDropdown
            {
                Caption = "ASIO buffer",
                HintText = "Smaller buffers can reduce delay but may cause dropouts. Choose the driver default if audio skips."
            };

            private readonly SettingsItemV2 driverRow;
            private readonly SettingsItemV2 outputRow;
            private readonly SettingsItemV2 bufferRow;
            private readonly SettingsButtonV2 refresh = new SettingsButtonV2 { Text = "Refresh ASIO drivers", Action = AsioSettings.RequestRefresh };
            private IReadOnlyList<string>? names;
            private IReadOnlyList<int>? sizes;
            private int pairCount;
            private bool updating;

            public AsioControls(SettingsSubsection group, LatencyProfiles profiles)
            {
                this.profiles = profiles;
                driver.Current.Default = string.Empty;
                driver.Current.ValueChanged += change =>
                {
                    // The previous driver's outputs and buffer may not exist on this one.
                    if (!updating) profiles.SelectAsio(change.NewValue, 0, 0);
                };
                output.Current.ValueChanged += change =>
                {
                    if (!updating) profiles.SelectAsio(profiles.AsioDevice, profiles.AsioBuffer, change.NewValue);
                };
                buffer.Current.ValueChanged += change =>
                {
                    if (!updating) profiles.SelectAsio(profiles.AsioDevice, change.NewValue, profiles.AsioPair);
                };
                group.Add(driverRow = new SettingsItemV2(driver));
                group.Add(outputRow = new SettingsItemV2(output));
                group.Add(bufferRow = new SettingsItemV2(buffer));
                group.Add(refresh);
            }

            public void Refresh(bool force)
            {
                bool selected = profiles.Selected.HasFlag(LatencyMode.AsioOutput);
                int pairs = AsioSettings.OutputPairCount;
                driverRow.CanBeShown.Value = bufferRow.CanBeShown.Value = selected;
                outputRow.CanBeShown.Value = selected && (pairs > 1 || profiles.AsioPair != 0);
                refresh.CanBeShown.Value = selected && !profiles.Playing;
                if (!selected) return;

                var devices = AsioSettings.DeviceNames;
                var available = AsioSettings.BufferSizes;
                if (!force && devices == names && available == sizes && pairs == pairCount) return;

                names = devices;
                sizes = available;
                pairCount = pairs;
                updating = true;
                driver.Items = devices.Prepend(string.Empty).Append(profiles.AsioDevice).Distinct().ToArray();
                driver.Current.Value = profiles.AsioDevice;
                output.Items = Enumerable.Range(0, System.Math.Max(1, pairs)).Append(profiles.AsioPair).Distinct().ToArray();
                output.Current.Value = profiles.AsioPair;
                buffer.Items = available.Prepend(0).Append(profiles.AsioBuffer).Distinct().ToArray();
                buffer.Current.Value = profiles.AsioBuffer;
                updating = false;
            }
        }

        private sealed partial class DriverDropdown : FormDropdown<string>
        {
            protected override LocalisableString GenerateItemText(string item) =>
                string.IsNullOrEmpty(item) ? "First available driver" : item;
        }

        private sealed partial class BufferDropdown : FormDropdown<int>
        {
            protected override LocalisableString GenerateItemText(int item) =>
                item == 0 ? "Driver default" : $"{item} frames";
        }

        private sealed partial class OutputDropdown : FormDropdown<int>
        {
            protected override LocalisableString GenerateItemText(int item)
            {
                string pair = $"{item * 2L + 1}/{item * 2L + 2}";
                return item > 0 && item >= AsioSettings.OutputPairCount ? $"{pair} (unavailable)" : pair;
            }
        }
    }
}
