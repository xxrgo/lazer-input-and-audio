// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using osu.Framework.Latency;
using osu.Framework.Platform;
using osu.Framework.Testing;
using osu.Game.Configuration;
using osu.Game.Graphics.UserInterface;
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
        public void SwitchingProfilesDoesNotChangeAnActivePlay()
        {
            using var config = new OsuConfigManager(storage);
            var profiles = new LatencyProfiles(config);
            Assert.That(profiles.A, Is.EqualTo(LatencyMode.Stock));
            Assert.That(profiles.B, Is.EqualTo(LatencyProfiles.Combined));
            profiles.Choose(true);
            var player = new object();
            profiles.Enter(player);
            profiles.Edit(true, LatencyMode.MusicClock);
            Assert.That(LatencyLab.Mode, Is.EqualTo(LatencyProfiles.Combined));
            profiles.Leave(new object());
            Assert.That(LatencyLab.Mode, Is.EqualTo(LatencyProfiles.Combined));
            profiles.Leave(player);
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
                profiles.Edit(true, LatencyMode.EventOrder | LatencyMode.LateCursor);
                profiles.Choose(true);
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

        [TestCase(false)]
        [TestCase(true)]
        public void EverySwitchWorksOnItsOwnInEitherProfile(bool editB)
        {
            using var config = new OsuConfigManager(storage);
            var profiles = new LatencyProfiles(config);
            using var section = new LatencySection(profiles);
            section.BuildControls();
            var groups = section.Children.OfType<SettingsSubsection>().ToArray();
            var rows = groups.SelectMany(group => group.Children).OfType<SettingsItemV2>()
                             .Select(row => row.Control).OfType<ExperimentPair>().ToArray();
            var tabs = groups[0].Children.OfType<Framework.Graphics.Containers.Container>()
                                .SelectMany(c => c.Children).OfType<OsuTabControl<string>>().Single();
            Assert.That(rows.Length, Is.EqualTo(LatencyOption.All.Count));
            Assert.That(tabs.Current.Value, Is.EqualTo("A"));
            profiles.Edit(editB, LatencyMode.Stock);
            profiles.Edit(!editB, LatencyMode.All);
            tabs.Current.Value = editB ? "B" : "A";
            section.RefreshProfiles();
            for (int i = 0; i < rows.Length; i++)
            {
                var mode = LatencyOption.All[i].Bit;
                var toggle = editB ? rows[i].B : rows[i].A;
                toggle.Current.Value = true;
                Assert.That(LatencyLab.Mode, Is.EqualTo(mode), mode.ToString());
                Assert.That(editB ? profiles.A : profiles.B, Is.EqualTo(LatencyMode.All));
                toggle.Current.Value = false;
                section.RefreshProfiles();
                Assert.That(LatencyLab.Mode, Is.EqualTo(LatencyMode.Stock));
            }
            tabs.Current.Value = editB ? "A" : "B";
            Assert.That(LatencyLab.Mode, Is.EqualTo(LatencyMode.All));
            tabs.Current.Value = editB ? "B" : "A";
            Assert.That(LatencyLab.Mode, Is.EqualTo(LatencyMode.Stock));
        }
    }
}
