// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using osu.Framework;
using osu.Framework.Latency;
using osu.Framework.Platform;
using osu.Framework.Testing;
using osu.Game.Configuration;
using osu.Game.Graphics.UserInterfaceV2;
using osu.Game.IO;
using osu.Game.Overlays.Settings;
using osu.Game.Overlays.Settings.Sections;

namespace osu.Game.Tests.NonVisual
{
    [TestFixture]
    [NonParallelizable]
    public class LatencyProfilesTest
    {
        private TemporaryNativeStorage storage = null!;

        [SetUp]
        public void SetUp() => storage = new TemporaryNativeStorage(Guid.NewGuid().ToString("N"));

        [TearDown]
        public void TearDown()
        {
            storage.Dispose();
            LatencyLab.PlaybackActive = false;
            LatencyLab.Configure(LatencyMode.Stock);
            AsioSettings.ClearDevices();
            AsioSettings.Configure(string.Empty, 0);
        }

        [Test]
        public void EveryFeatureHasOneSwitch()
        {
            var flags = LatencyOption.All.Select(x => x.Bit).ToArray();
            Assert.That(flags, Is.Unique);
            Assert.That(flags.Aggregate(LatencyMode.Stock, (set, bit) => set | bit), Is.EqualTo(LatencyMode.All));
            Assert.That(LatencyOption.All.Select(s => s.Title), Is.Unique);
            Assert.That(LatencyProfiles.Combined & (LatencyMode.ExpiryGuard | LatencyMode.RatePreparation | LatencyMode.AudioBuffer), Is.EqualTo(LatencyMode.Stock));
            foreach (var item in LatencyOption.All)
            {
                Assert.That(((int)item.Bit & ((int)item.Bit - 1)), Is.Zero);
                Assert.That(item.Description, Is.Not.Empty);
            }
        }

        [Test]
        public void ExperimentalOptionsAreOptInAndSurviveComparison()
        {
            const LatencyMode mix = LatencyMode.IndependentJudgement | LatencyMode.MultimediaScheduling |
                                    LatencyMode.NegotiateOutput | LatencyMode.PreloadSamples | LatencyMode.ScheduleKeysounds |
                                    LatencyMode.DirectHitsounds | LatencyMode.HoldClockOnGap | LatencyMode.ReduceGameplayWork |
                                    LatencyMode.UncapGameplay | LatencyMode.AsioOutput;
            using (var config = new OsuConfigManager(storage))
            {
                var profiles = new LatencyProfiles(config, RuntimeInfo.Platform.Windows);
                Assert.That((profiles.Selected | profiles.Saved) & mix, Is.EqualTo(LatencyMode.Stock));
                const LatencyMode manual = LatencyMode.NegotiateOutput | LatencyMode.AsioOutput | LatencyMode.UncapGameplay;
                Assert.That(profiles.Presets.Keys.Any(p => (p & manual) != 0), Is.False);
                profiles.Select(mix);
                profiles.Compare();
                config.Save();
            }

            using var reloaded = new OsuConfigManager(storage);
            var choices = new LatencyProfiles(reloaded, RuntimeInfo.Platform.Windows);
            Assert.That(choices.Selected, Is.EqualTo(LatencyMode.Stock));
            choices.Compare();
            Assert.That(LatencyLab.Mode, Is.EqualTo(mix));
            choices.Compare();
            Assert.That(LatencyLab.Mode, Is.EqualTo(LatencyMode.Stock));
        }

        [Test]
        public async Task TimingHistoryIsSeparateFromBothProfiles()
        {
            object player = new object();
            const LatencyMode mix = LatencyMode.EventTime | LatencyMode.UncapGameplay;
            using (var config = new OsuConfigManager(storage))
            {
                var profiles = new LatencyProfiles(config);
                profiles.Select(mix);
                profiles.Enter(player);
                Assert.That(profiles.History, Is.Null);
                using var section = new LatencySection(profiles);
                section.BuildControls();
                var toggle = section.Children.OfType<SettingsSubsection>().SelectMany(g => g.Children)
                                    .OfType<SettingsItemV2>().Select(i => i.Control).OfType<FormCheckBox>()
                                    .Single(c => c.Caption.ToString() == "Record frame timings");
                Assert.That(toggle.Current.Value, Is.False);
                toggle.Current.Value = true;
                Assert.That(profiles.History, Is.Null);
                profiles.Leave(player);
                profiles.Compare();
                Assert.That(config.Get<int>(OsuSetting.InputTimingSelection), Is.Zero);
                Assert.That(config.Get<int>(OsuSetting.InputTimingExtraSelection), Is.Zero);
                Assert.That(config.Get<int>(OsuSetting.InputTimingSaved), Is.EqualTo((int)LatencyMode.EventTime));
                Assert.That(config.Get<int>(OsuSetting.InputTimingExtraSaved), Is.EqualTo((int)LatencyMode.UncapGameplay));
                config.Save();
            }

            using var restored = new OsuConfigManager(storage);
            var choices = new LatencyProfiles(restored);
            choices.Enter(player);
            Assert.That(choices.Selected, Is.EqualTo(LatencyMode.Stock));
            var recording = choices.History;
            Assert.That(recording, Is.Not.Null);
            new TimingHistory.Frames(recording!).Update(0, 1, 101);
            choices.Leave(new object());
            Assert.That(choices.History, Is.SameAs(recording));
            Assert.That(choices.LastTiming, Is.Null);
            choices.Leave(player);
            Assert.That(choices.History, Is.Null);
            var report = choices.LastTiming;
            Assert.That(await report!, Does.Contain("longest update"));
            choices.Compare();
            Assert.That(choices.Selected, Is.EqualTo(mix));
            choices.Enter(player);
            Assert.That(choices.History, Is.Not.Null.And.Not.SameAs(recording));
            choices.Leave(player);
            Assert.That(choices.LastTiming, Is.SameAs(report), "A replay or an empty play must not erase the last live measurements.");
        }

        [Test]
        public void SwitchingProfilesDoesNotChangeAnActivePlay()
        {
            using var config = new OsuConfigManager(storage);
            var profiles = new LatencyProfiles(config);
            Assert.That(profiles.Selected, Is.EqualTo(LatencyMode.Stock));
            profiles.Compare();
            var player = new object();
            profiles.Enter(player);
            Assert.That(LatencyLab.PlaybackActive, Is.True);
            Assert.That(LatencyLab.Select(LatencyMode.NegotiateOutput), Is.False);
            profiles.Select(LatencyMode.MusicClock);
            Assert.That(LatencyLab.Mode, Is.EqualTo(LatencyProfiles.Combined & profiles.Supported));
            profiles.Leave(new object());
            Assert.That(LatencyLab.Mode, Is.EqualTo(LatencyProfiles.Combined & profiles.Supported));
            profiles.Leave(player);
            Assert.That(LatencyLab.PlaybackActive, Is.False);
            Assert.That(LatencyLab.Mode, Is.EqualTo(LatencyMode.MusicClock));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void LoadProfilesAlongsideExistingSettingsAndFiles(bool custom)
        {
            using var host = new HeadlessGameHost();
            using var alternate = new TemporaryNativeStorage(Guid.NewGuid().ToString("N"));
            var existing = custom ? alternate : storage;
            using (var config = new OsuConfigManager(existing))
            {
                config.SetValue(OsuSetting.AudioOffset, -7d);
                config.SetValue(OsuSetting.GameplayCursorSize, 1.25f);
                config.SetValue(OsuSetting.Skin, "local-skin");
                config.Save();
            }
            File.WriteAllText(existing.GetFullPath("files/test-map.osu", true), "osu file format v14");
            if (custom)
                new OsuStorage(host, storage).ChangeDataPath(alternate.GetFullPath("."));

            var first = new OsuStorage(host, storage);
            using (var config = new OsuConfigManager(first))
            {
                var profiles = new LatencyProfiles(config);
                Assert.That(profiles.Selected, Is.EqualTo(LatencyMode.Stock));
                profiles.Select(LatencyMode.EventOrder | LatencyMode.LateCursor);
                config.Save();
            }

            var reopened = new OsuStorage(host, storage);
            using var loaded = new OsuConfigManager(reopened);
            Assert.That(new LatencyProfiles(loaded).Selected, Is.EqualTo(LatencyMode.EventOrder | LatencyMode.LateCursor));
            Assert.That(loaded.Get<double>(OsuSetting.AudioOffset), Is.EqualTo(-7));
            Assert.That(loaded.Get<float>(OsuSetting.GameplayCursorSize), Is.EqualTo(1.25f));
            Assert.That(loaded.Get<string>(OsuSetting.Skin), Is.EqualTo("local-skin"));
            Assert.That(File.ReadAllText(reopened.GetFullPath("files/test-map.osu")), Is.EqualTo("osu file format v14"));
        }

        [Test]
        public void OlderClientsOnlyReadOptionsTheyUnderstand()
        {
            const LatencyMode previous = LatencyMode.EventTime;
            const LatencyMode additions = LatencyMode.All & ~((LatencyMode)((int)LatencyMode.DirectHitsounds - 1));
            const LatencyMode setup = previous | additions;
            using (var config = new OsuConfigManager(storage))
            {
                var profiles = new LatencyProfiles(config, RuntimeInfo.Platform.Windows);
                profiles.Select(setup);
                Assert.That(config.Get<int>(OsuSetting.InputTimingSelection), Is.EqualTo((int)previous));
                Assert.That(config.Get<int>(OsuSetting.InputTimingSaved), Is.EqualTo((int)previous));
                config.Save();
            }

            using (var config = new OsuConfigManager(storage))
            {
                var reloaded = new LatencyProfiles(config, RuntimeInfo.Platform.Windows);
                Assert.That(reloaded.Selected, Is.EqualTo(setup));
                reloaded.Compare();
                Assert.That(config.Get<int>(OsuSetting.InputTimingSelection), Is.Zero);
                config.Save();
            }

            using var saved = new OsuConfigManager(storage);
            var stock = new LatencyProfiles(saved, RuntimeInfo.Platform.Windows);
            Assert.That(stock.Selected, Is.EqualTo(LatencyMode.Stock));
            stock.Compare();
            Assert.That(stock.Selected, Is.EqualTo(setup));
            Assert.That(stock.Selected.HasFlag(LatencyMode.NegotiateOutput), Is.False);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void PreviousSetupsArePreserved(bool useB)
        {
            using var config = new OsuConfigManager(storage);
            const LatencyMode a = LatencyMode.NativeInput | LatencyMode.EventTime;
            const LatencyMode b = LatencyMode.NativeInput | LatencyMode.LateCursor;
            config.SetValue(OsuSetting.InputTimingA, (int)a);
            config.SetValue(OsuSetting.InputTimingB, (int)b);
            config.SetValue(OsuSetting.UseInputTimingB, useB);

            var choices = new LatencyProfiles(config, RuntimeInfo.Platform.Windows);
            Assert.That(choices.Selected, Is.EqualTo(useB ? b : a));
            choices.Compare();
            Assert.That(LatencyLab.Mode, Is.EqualTo(LatencyMode.Stock));
            config.Save();

            using var reloaded = new OsuConfigManager(storage);
            var restored = new LatencyProfiles(reloaded, RuntimeInfo.Platform.Windows);
            Assert.That(restored.Selected, Is.EqualTo(LatencyMode.Stock));
            restored.Compare();
            Assert.That(restored.Selected, Is.EqualTo(useB ? b : a));
            Assert.That(restored.Presets.Keys, Does.Contain(a));
            Assert.That(restored.Presets.Keys, Does.Contain(b));
        }

        [TestCase(RuntimeInfo.Platform.Windows)]
        [TestCase(RuntimeInfo.Platform.macOS)]
        [TestCase(RuntimeInfo.Platform.Linux)]
        public void SharedDesktopMixSurvivesReloadAndBothComparisons(RuntimeInfo.Platform platform)
        {
            // Keep this independent of the supported mask. A platform regression can leave the count unchanged.
            const LatencyMode shared = LatencyMode.AbsoluteTablet | LatencyMode.EventOrder | LatencyMode.LateCursor | LatencyMode.ContinuousInput |
                                       LatencyMode.EventTime | LatencyMode.WakeOnInput | LatencyMode.ExpiryGuard | LatencyMode.IndependentJudgement |
                                       LatencyMode.IndependentUpdate | LatencyMode.UncapGameplay | LatencyMode.ReduceGameplayWork |
                                       LatencyMode.FramePacing | LatencyMode.PreciseFrameWait | LatencyMode.MusicClock | LatencyMode.ConfirmJumps |
                                       LatencyMode.ImmediateSamples | LatencyMode.PreloadSamples | LatencyMode.DirectHitsounds;

            using (var config = new OsuConfigManager(storage))
            {
                var original = new LatencyProfiles(config, RuntimeInfo.Platform.Windows);
                original.Select(shared);
                original.Compare();
                config.Save();
            }

            using var loaded = new OsuConfigManager(storage);
            var profiles = new LatencyProfiles(loaded, platform);
            Assert.That(profiles.Supported & shared, Is.EqualTo(shared));
            Assert.That(profiles.Selected, Is.EqualTo(LatencyMode.Stock));
            Assert.That(profiles.Saved, Is.EqualTo(shared));

            var all = profiles.Presets.Single(p => p.Value.StartsWith("All except", StringComparison.Ordinal)).Key;
            Assert.That(all & shared, Is.EqualTo(shared & ~LatencyMode.UncapGameplay));

            profiles.Compare();
            Assert.That(LatencyLab.Mode, Is.EqualTo(shared));
            using (var test = profiles.BeginBlindTest()!)
            {
                Assert.That(test.StartSample(), Is.True);
                var first = LatencyLab.Mode;
                Assert.That(test.FinishSample(true), Is.True);
                Assert.That(test.StartSample(), Is.True);
                Assert.That(new[] { first, LatencyLab.Mode }, Is.EquivalentTo(new[] { LatencyMode.Stock, shared }));
            }

            Assert.That(LatencyLab.Mode, Is.EqualTo(shared));
            profiles.Compare();
            Assert.That(LatencyLab.Mode, Is.EqualTo(LatencyMode.Stock));
            Assert.That(profiles.Saved, Is.EqualTo(shared));
        }

        [TestCase(RuntimeInfo.Platform.Windows, 19)]
        [TestCase(RuntimeInfo.Platform.Linux, 13)]
        [TestCase(RuntimeInfo.Platform.macOS, 13)]
        public void EachCheckboxControlsOneFeature(RuntimeInfo.Platform platform, int combinedCount)
        {
            using var config = new OsuConfigManager(storage);
            var profiles = new LatencyProfiles(config, platform);
            var options = LatencyOption.All.Where(item => profiles.Supported.HasFlag(item.Bit)).ToArray();
            Assert.That(profiles.Presets.Keys.All(p => (p & ~profiles.Supported) == 0), Is.True);
            if (platform != RuntimeInfo.Platform.Windows)
            {
                Assert.That(options.Any(o => o.Group == LatencyOption.Output), Is.False);
                Assert.That(options.Any(o => o.Bit == LatencyMode.NativeInput || o.Bit == LatencyMode.MultimediaScheduling), Is.False);
                Assert.That(options.Any(o => o.Bit == LatencyMode.DirectHitsounds), Is.True);
            }
            using var section = new LatencySection(profiles);
            section.BuildControls();
            var controls = section.Children.OfType<SettingsSubsection>().SelectMany(g => g.Children).ToArray();
            var rows = controls.OfType<SettingsItemV2>().Select(row => row.Control).OfType<FormCheckBox>().ToArray();
            var compare = controls.OfType<SettingsButtonV2>().First();
            var preset = controls.OfType<SettingsItemV2>().Select(row => row.Control).OfType<FormDropdown<LatencyMode>>().Single();
            Assert.That(rows.Length, Is.EqualTo(options.Length + 1));
            Assert.That(rows[^1].Caption.ToString(), Is.EqualTo("Record frame timings"));
            Assert.That(preset.Current.Value, Is.EqualTo(LatencyMode.Stock));

            Assert.That(controls.OfType<SettingsButtonV2>().Any(b => b.Text.ToString().Contains("blind", StringComparison.OrdinalIgnoreCase)), Is.True);
            var all = profiles.Presets.Single(p => p.Value.StartsWith("All except", StringComparison.Ordinal)).Key;
            const LatencyMode manual = LatencyMode.AsioOutput | LatencyMode.NegotiateOutput | LatencyMode.UncapGameplay;
            Assert.That(all, Is.EqualTo(profiles.Supported & ~manual));
            Assert.That(options.Count(o => all.HasFlag(o.Bit)), Is.EqualTo(platform == RuntimeInfo.Platform.Windows ? 27 : 17));
            Assert.That(profiles.Presets.Keys.All(p => (p & manual) == 0), Is.True);
            foreach (var mode in profiles.Presets.Keys.Where(m => m != LatencyMode.Stock))
            {
                preset.Current.Value = mode;
                section.RefreshChoices();
                Assert.That(rows.Take(options.Length).Select(c => c.Current.Value), Is.EqualTo(options.Select(i => mode.HasFlag(i.Bit))));
                compare.Action();
                section.RefreshChoices();
                Assert.That(profiles.Selected, Is.EqualTo(LatencyMode.Stock));
                compare.Action();
                section.RefreshChoices();
                Assert.That(profiles.Selected, Is.EqualTo(mode));
            }

            preset.Current.Value = LatencyProfiles.Gameplay & profiles.Supported;
            section.RefreshChoices();
            Assert.That(profiles.Selected.HasFlag(LatencyMode.IndependentJudgement | LatencyMode.DirectHitsounds |
                                                 LatencyMode.PreloadSamples | LatencyMode.ImmediateSamples | LatencyMode.IndependentUpdate), Is.True);
            Assert.That(profiles.Selected.HasFlag(LatencyMode.HoldClockOnGap), Is.EqualTo(platform == RuntimeInfo.Platform.Windows));
            Assert.That(rows.Count(r => r.Current.Value), Is.EqualTo(combinedCount));
            compare.Action();
            section.RefreshChoices();
            Assert.That(preset.Current.Value, Is.EqualTo(LatencyMode.Stock));

            for (int i = 0; i < options.Length; i++)
            {
                var mode = options[i].Bit;
                rows[i].Current.Value = true;
                section.RefreshChoices();
                Assert.That(LatencyLab.Mode, Is.EqualTo(mode));
                Assert.That(preset.Current.Value, Is.EqualTo(mode));
                Assert.That(rows.Count(r => r.Current.Value), Is.EqualTo(1));
                compare.Action();
                section.RefreshChoices();
                Assert.That(rows.Any(r => r.Current.Value), Is.False);
                Assert.That(LatencyLab.Mode, Is.EqualTo(LatencyMode.Stock));
                compare.Action();
                section.RefreshChoices();
                Assert.That(rows[i].Current.Value, Is.True);
                Assert.That(LatencyLab.Mode, Is.EqualTo(mode));
                rows[i].SetDefault();
                Assert.That(LatencyLab.Mode, Is.EqualTo(LatencyMode.Stock));
            }
        }

        [TestCase(RuntimeInfo.Platform.macOS)]
        [TestCase(RuntimeInfo.Platform.Linux)]
        public void OtherDesktopPlatformsHaveUnlimitedWithoutAsio(RuntimeInfo.Platform platform)
        {
            using var config = new OsuConfigManager(storage);
            using var section = new LatencySection(new LatencyProfiles(config, platform));
            section.BuildControls();
            var controls = section.Children.OfType<SettingsSubsection>().SelectMany(g => g.Children).OfType<SettingsItemV2>().ToList();
            var labels = controls.Select(row => row.Control).OfType<FormCheckBox>().Select(box => box.Caption.ToString()).ToList();
            Assert.That(labels, Does.Contain(LatencyOption.All.Single(o => o.Bit == LatencyMode.UncapGameplay).Title));
            Assert.That(labels, Does.Not.Contain(LatencyOption.All.Single(o => o.Bit == LatencyMode.AsioOutput).Title));
            Assert.That(controls.Select(r => r.Control).OfType<FormDropdown<string>>(), Is.Empty);
        }

        [Test]
        public void AsioSelectionSurvivesChangingDriversAndComparingProfiles()
        {
            using (var config = new OsuConfigManager(storage))
            {
                var profiles = new LatencyProfiles(config, RuntimeInfo.Platform.Windows);
                using var section = new LatencySection(profiles);
                section.BuildControls();
                var rows = section.Children.OfType<SettingsSubsection>().SelectMany(g => g.Children).OfType<SettingsItemV2>().ToList();
                var driver = rows.Select(row => row.Control).OfType<FormDropdown<string>>().Single();
                var options = rows.Select(row => row.Control).OfType<FormDropdown<int>>().ToList();
                var buffer = options.Single(c => c.Caption.ToString() == "ASIO buffer");
                var pair = options.Single(c => c.Caption.ToString() == "ASIO output pair");
                Assert.That(rows.Single(r => r.Control == driver).CanBeShown.Value, Is.False);
                AsioSettings.SetDevices(["USB", "PCI", "USB"], [64, 128, 256], 6);
                profiles.Select(LatencyMode.AsioOutput);
                section.RefreshChoices();
                Assert.That(rows.Single(r => r.Control == driver).CanBeShown.Value, Is.True);
                Assert.That(driver.Items, Is.EqualTo(new[] { string.Empty, "USB", "PCI" }));
                Assert.That(buffer.Items, Is.EqualTo(new[] { 0, 64, 128, 256 }));
                driver.Current.Value = "USB";
                Assert.That(pair.Items, Is.EqualTo(new[] { 0, 1, 2, 3, 4, 5 }));
                pair.Current.Value = 1;
                buffer.Current.Value = 64;
                Assert.That(AsioSettings.RequestedOutputPair, Is.EqualTo(1));
                Assert.That(AsioSettings.RequestedDevice, Is.EqualTo("USB"));
                Assert.That(AsioSettings.RequestedBufferFrames, Is.EqualTo(64));

                var player = new object();
                profiles.Enter(player);
                pair.Current.Value = 2;
                Assert.That(profiles.AsioChangePending, Is.True);
                Assert.That(AsioSettings.RequestedOutputPair, Is.EqualTo(1));
                driver.Current.Value = "PCI";
                section.RefreshChoices();
                Assert.That(pair.Current.Value, Is.Zero);
                Assert.That(buffer.Current.Value, Is.Zero);
                buffer.Current.Value = 128;
                pair.Current.Value = 2;
                Assert.That(profiles.AsioChangePending, Is.True);
                Assert.That(AsioSettings.RequestedDevice, Is.EqualTo("USB"));
                Assert.That(AsioSettings.RequestedBufferFrames, Is.EqualTo(64));
                profiles.Leave(player);
                Assert.That(AsioSettings.RequestedDevice, Is.EqualTo("PCI"));
                Assert.That(AsioSettings.RequestedOutputPair, Is.EqualTo(2));
                Assert.That(AsioSettings.RequestedBufferFrames, Is.EqualTo(128));

                AsioSettings.ClearDevices();
                section.RefreshChoices();
                Assert.That(driver.Current.Value, Is.EqualTo("PCI"));
                Assert.That(buffer.Current.Value, Is.EqualTo(128));
                Assert.That(pair.Current.Value, Is.EqualTo(2));
                Assert.That(pair.Items, Is.EqualTo(new[] { 0, 2 }));
                profiles.Compare();
                section.RefreshChoices();
                Assert.That(rows.Single(r => r.Control == buffer).CanBeShown.Value, Is.False);
                config.Save();
            }

            using var saved = new OsuConfigManager(storage);
            var restored = new LatencyProfiles(saved, RuntimeInfo.Platform.Windows);
            Assert.That(AsioRequest.Read(LatencyLab.Mode), Is.Null);
            restored.Compare();
            Assert.That(AsioRequest.Read(LatencyLab.Mode)?.Device, Is.EqualTo("PCI"));
            Assert.That(AsioRequest.Read(LatencyLab.Mode)?.BufferFrames, Is.EqualTo(128));
            Assert.That(AsioRequest.Read(LatencyLab.Mode)?.OutputPair, Is.EqualTo(2));
        }
    }
}
