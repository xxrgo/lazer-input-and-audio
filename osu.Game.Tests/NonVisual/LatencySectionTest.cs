// Licensed under the MIT Licence. See LICENCE at the repository root.

using System.Linq;
using NUnit.Framework;
using osu.Framework;
using osu.Framework.Allocation;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Latency;
using osu.Framework.Testing;
using osu.Game.Configuration;
using osu.Game.Graphics.Containers;
using osu.Game.Graphics.UserInterfaceV2;
using osu.Game.Overlays;
using osu.Game.Overlays.Settings;
using osu.Game.Overlays.Settings.Sections;
using osu.Game.Tests.Visual;

namespace osu.Game.Tests.NonVisual
{
    [HeadlessTest]
    [NonParallelizable]
    public partial class LatencySectionTest : OsuTestScene
    {
        [Resolved(CanBeNull = true)]
        private LatencyProfiles? profiles { get; set; }

        [Test]
        public void DesktopSettingsIncludeTheLiveProfile()
        {
            if (!RuntimeInfo.IsDesktop) return;

            SettingsOverlay settings = null!;
            AddStep("open settings", () => Child = settings = new SettingsOverlay { State = { Value = Visibility.Visible } });
            AddUntilStep("input and audio section loaded", () =>
                settings.SectionsContainer.ChildrenOfType<LatencySection>().SingleOrDefault()?.IsLoaded == true);
        }

        [Test]
        public void RecordingAppearsAfterPlayAndCanBeHidden()
        {
            if (!RuntimeInfo.IsDesktop) return;

            SettingsOverlay settings = null!;
            FormCheckBox record = null!;
            OsuTextFlowContainer report = null!;
            AddStep("open settings", () => Child = settings = new SettingsOverlay { State = { Value = Visibility.Visible } });
            AddUntilStep("section loaded", () => settings.SectionsContainer.ChildrenOfType<LatencySection>().SingleOrDefault()?.IsLoaded == true);
            AddStep("enable diagnostics", () =>
            {
                var section = settings.SectionsContainer.ChildrenOfType<LatencySection>().Single();
                settings.SectionsContainer.ScrollTo(section);
                var group = section.Children.OfType<SettingsSubsection>().Last();
                report = group.Children.OfType<OsuTextFlowContainer>().Single();
                record = group.Children.OfType<SettingsItemV2>().Select(row => row.Control).OfType<FormCheckBox>().Single();
                Assert.That(record.Current.Value, Is.False);
                record.Current.Value = true;
            });
            AddStep("complete a synthetic frame", () =>
            {
                var player = new object();
                profiles!.Enter(player);
                try
                {
                    var frames = new TimingHistory.Frames(profiles.History!);
                    frames.Update(0, 10, 20);
                    frames.Submit(0, 10, 12, 21, 32, 40);
                }
                finally
                {
                    profiles.Leave(player);
                }
            });
            AddUntilStep("timing text visible", () => report.Alpha == 1 && report.Children.OfType<SpriteText>().Any(t => t.Text.ToString().Contains("longest")));
            AddStep("disable diagnostics", () => record.Current.Value = false);
            AddAssert("hide the report", () => report.Alpha == 0);
        }

        [Test]
        public void AsioControlsRefreshWhileOpen()
        {
            if (RuntimeInfo.OS != RuntimeInfo.Platform.Windows) return;

            SettingsOverlay settings = null!;
            LatencySection section = null!;
            FormDropdown<string> driver = null!;
            FormDropdown<int> size = null!;
            FormDropdown<int> pair = null!;
            FormCheckBox enabled = null!;
            AddStep("open settings", () => Child = settings = new SettingsOverlay { State = { Value = Visibility.Visible } });
            AddUntilStep("wait for input and audio", () =>
                settings.SectionsContainer.ChildrenOfType<LatencySection>().SingleOrDefault()?.IsLoaded == true);
            AddStep("show ASIO settings", () =>
            {
                section = settings.SectionsContainer.ChildrenOfType<LatencySection>().Single();
                settings.SectionsContainer.ScrollTo(section);
                var items = section.ChildrenOfType<SettingsItemV2>().Select(row => row.Control).ToArray();
                driver = items.OfType<FormDropdown<string>>().Single();
                size = items.OfType<FormDropdown<int>>().Single(c => c.Caption.ToString() == "ASIO buffer");
                pair = items.OfType<FormDropdown<int>>().Single(c => c.Caption.ToString() == "ASIO output pair");
                enabled = items.OfType<FormCheckBox>().Single(c => c.Caption.ToString() == "Use ASIO on Windows");
                enabled.Current.Value = true;
            });
            AddStep("mock two drivers", () => AsioSettings.SetDevices(["A", "B"], [48, 64, 128], 6));
            AddUntilStep("first list appears", () => driver.Items.Contains("B") && size.Items.Contains(48) && pair.Items.Contains(5));
            AddStep("choose a driver and size", () =>
            {
                driver.Current.Value = "B";
                size.Current.Value = 48;
                pair.Current.Value = 1;
            });
            AddStep("driver disconnected", () => AsioSettings.SetDevices(["A"], []));
            AddUntilStep("no stale sizes", () => !size.Items.Contains(128));
            AddAssert("preserve selection without opening another device", () =>
                driver.Current.Value == "B" && size.Current.Value == 48 && pair.Current.Value == 1 && !pair.Items.Contains(5));
            AddStep("select remaining driver", () => driver.Current.Value = "A");
            AddUntilStep("driver defaults", () => size.Current.Value == 0 && pair.Current.Value == 0);
            AddStep("return to stock", () =>
            {
                driver.Current.Value = string.Empty;
                enabled.Current.Value = false;
                AsioSettings.ClearDevices();
            });
        }
    }
}
