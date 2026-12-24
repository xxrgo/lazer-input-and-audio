// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using System.IO;
using System.Linq;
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
                                    LatencyMode.UncapGameplay;
            using (var config = new OsuConfigManager(storage))
            {
                var profiles = new LatencyProfiles(config, RuntimeInfo.Platform.Windows);
                Assert.That((profiles.Selected | profiles.Saved) & mix, Is.EqualTo(LatencyMode.Stock));
                const LatencyMode manual = LatencyMode.NegotiateOutput | LatencyMode.UncapGameplay;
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

        [TestCase(RuntimeInfo.Platform.Windows, 11)]
        [TestCase(RuntimeInfo.Platform.Linux, 7)]
        [TestCase(RuntimeInfo.Platform.macOS, 7)]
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
            var compare = controls.OfType<SettingsButtonV2>().Single();
            var preset = controls.OfType<SettingsItemV2>().Select(row => row.Control).OfType<FormDropdown<LatencyMode>>().Single();
            Assert.That(rows.Length, Is.EqualTo(options.Length));
            Assert.That(preset.Current.Value, Is.EqualTo(LatencyMode.Stock));

            preset.Current.Value = LatencyProfiles.Combined & profiles.Supported;
            section.RefreshChoices();
            Assert.That(rows.Count(r => r.Current.Value), Is.EqualTo(combinedCount));
            compare.Action();
            section.RefreshChoices();
            Assert.That(preset.Current.Value, Is.EqualTo(LatencyMode.Stock));

            for (int i = 0; i < rows.Length; i++)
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
    }
}
