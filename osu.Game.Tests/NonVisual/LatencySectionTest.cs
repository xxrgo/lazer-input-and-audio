// Licensed under the MIT Licence. See LICENCE at the repository root.

using System.Linq;
using NUnit.Framework;
using osu.Framework;
using osu.Framework.Graphics.Containers;
using osu.Framework.Testing;
using osu.Game.Overlays;
using osu.Game.Overlays.Settings.Sections;
using osu.Game.Tests.Visual;

namespace osu.Game.Tests.NonVisual
{
    [HeadlessTest]
    [NonParallelizable]
    public partial class LatencySectionTest : OsuTestScene
    {
        [Test]
        public void DesktopSettingsIncludeTheLiveProfile()
        {
            if (!RuntimeInfo.IsDesktop) return;

            SettingsOverlay settings = null!;
            AddStep("open settings", () => Child = settings = new SettingsOverlay { State = { Value = Visibility.Visible } });
            AddUntilStep("input and audio section loaded", () =>
                settings.SectionsContainer.ChildrenOfType<LatencySection>().SingleOrDefault()?.IsLoaded == true);
        }
    }
}
