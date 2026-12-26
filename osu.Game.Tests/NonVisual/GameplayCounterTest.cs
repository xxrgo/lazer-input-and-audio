// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using osu.Framework.Allocation;
using osu.Framework.Bindables;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Testing;
using osu.Game.Beatmaps;
using osu.Game.Beatmaps.ControlPoints;
using osu.Game.Graphics.Sprites;
using osu.Game.Rulesets;
using osu.Game.Rulesets.Osu;
using osu.Game.Rulesets.Osu.Objects;
using osu.Game.Rulesets.Osu.Objects.Drawables;
using osu.Game.Rulesets.Osu.Skinning.Argon;
using osu.Game.Rulesets.Osu.Skinning.Default;
using osu.Game.Rulesets.Scoring;
using osu.Game.Screens.Play.HUD;
using osu.Game.Skinning;
using osu.Game.Tests.Visual;
using osu.Game.Utils;

namespace osu.Game.Tests.NonVisual
{
    [HeadlessTest]
    [NonParallelizable]
    public partial class GameplayCounterTest : OsuTestScene
    {
        [Resolved]
        private ISkinSource skin { get; set; } = null!;

        protected override Ruleset CreateRuleset() => new OsuRuleset();

        [TestCase(false)]
        [TestCase(true)]
        public void TestDisplayUpdates(bool argon)
        {
            DrawableSpinner spinner = null!;
            GameplayAccuracyCounter accuracy = null!;

            AddStep("load counters", () =>
            {
                var hitObject = new Spinner { StartTime = Time.Current, Duration = 5000 };
                hitObject.ApplyDefaults(new ControlPointInfo(), new BeatmapDifficulty());
                spinner = new DrawableSpinner(hitObject);
                accuracy = argon ? new ArgonAccuracyCounter() : new DefaultAccuracyCounter();
                var processor = new ScoreProcessor(new OsuRuleset());

                Child = new DependencyProvidingContainer
                {
                    RelativeSizeAxes = Axes.Both,
                    CachedDependencies = [(typeof(ScoreProcessor), processor)],
                    Children =
                    [
                        processor,
                        new SkinProvidingContainer(argon ? new OsuArgonSkinTransformer(skin) : new OsuTrianglesSkinTransformer(skin))
                        {
                            Child = spinner
                        },
                        accuracy
                    ]
                };
            });
            AddUntilStep("displays loaded", () => spinner.Body?.Drawable?.IsLoaded == true && accuracy.IsLoaded);
            AddStep("check display and measure isolated updates", () =>
            {
                Assert.That(spinner.Body.Drawable, Is.TypeOf(argon ? typeof(ArgonSpinner) : typeof(DefaultSpinner)));
                var speed = (Bindable<double>)spinner.SpinsPerMinute;
                var speedText = spinner.Body.Drawable.ChildrenOfType<OsuSpriteText>().Single(t => t.Text.ToString() == "0");
                var originalCulture = CultureInfo.CurrentCulture;

                try
                {
                    foreach (string culture in new[] { "en-US", "sv-SE" })
                    {
                        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
                        // The last and first values truncate to the same number across the culture change.
                        foreach (double value in new[] { -1.8, 0, 0.99, 399.999, 400, 400.01, 399.9, -0.1, 0.1, -1.2 })
                        {
                            speed.Value = value;
                            Assert.That(speedText.Text.ToString(), Is.EqualTo(Math.Truncate(value).ToString("#0")));
                        }

                        foreach (double value in new[] { 1, 0.999999, 0.9999, 0.899999, 0.9, 0.90009, 0.9001, 0, 1 })
                        {
                            accuracy.DisplayedCount = value;
                            Assert.That(accuracy.DisplayedCount, Is.EqualTo(value));

                            if (argon)
                            {
                                var parts = accuracy.DrawableCount.ChildrenOfType<ArgonCounterTextComponent>();
                                Assert.That(string.Concat(parts.Select(p => p.Text.ToString())), Is.EqualTo(value.FormatAccuracy().ToString()));
                            }
                            else
                                Assert.That(((IHasText)accuracy.DrawableCount).Text, Is.EqualTo(value.FormatAccuracy()));
                        }
                    }
                }
                finally
                {
                    CultureInfo.CurrentCulture = originalCulture;
                }

                measure(spinner.Body.Drawable.GetType().Name, t => speed.Value = 350 + 100 * t);
                measure(accuracy.GetType().Name, t => accuracy.DisplayedCount = 1 - 0.002 * t);
            });
        }

        // One simulated second per pass. Only the synchronous display path runs inside the sample.
        private static void measure(string name, Action<double> update)
        {
            foreach (int rate in new[] { 1000, 4000, 8000 })
            {
                for (int pass = 0; pass < 4; pass++)
                {
                    long start = GC.GetAllocatedBytesForCurrentThread();

                    for (int i = 0; i < rate; i++)
                        update((double)i / rate);

                    long bytes = GC.GetAllocatedBytesForCurrentThread() - start;

                    if (pass > 0)
                        TestContext.Progress.WriteLine($"{name} {rate} updates/s pass {pass}: {bytes} B/s, {(double)bytes / rate:F2} B/update");
                }
            }
        }
    }
}
