// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System.Linq;
using NUnit.Framework;
using osu.Framework.Latency;
using osu.Framework.Testing;
using osu.Game.Rulesets.Mania;
using osu.Game.Rulesets.Mania.Beatmaps;
using osu.Game.Rulesets.Mania.Objects;
using osu.Game.Rulesets.Osu;
using osu.Game.Rulesets.Osu.Beatmaps;
using osu.Game.Rulesets.Osu.Objects;
using osu.Game.Rulesets.Osu.Scoring;
using osu.Game.Rulesets.Osu.UI;
using osu.Game.Rulesets.Scoring;
using osuTK;
using Key = osuTK.Input.Key;

namespace osu.Game.Tests.NonVisual
{
    public partial class LiveJudgementTest
    {
        private sealed class CountingWindows(double? great = null) : OsuHitWindows
        {
            public int Reads;

            public override double WindowFor(HitResult result)
            {
                if (result == HitResult.Great)
                {
                    Reads++;
                    if (great.HasValue) return great.Value;
                }
                return base.WindowFor(result);
            }
        }

        [Test]
        public void NeighbouringNotesCanHaveDifferentWindows()
        {
            var first = new HitCircle { StartTime = 1000, Position = new Vector2(250, 190), HitWindows = new CountingWindows(50) };
            var second = new HitCircle { StartTime = 1120, Position = new Vector2(120, 190), HitWindows = new CountingWindows(10) };
            loadMap(new OsuBeatmap
            {
                BeatmapInfo = { Ruleset = new OsuRuleset().RulesetInfo },
                HitObjects = [first, second]
            });
            connectHost(LatencyMode.ReduceGameplayWork);
            AddStep("offset both notes by 20 ms", () =>
            {
                var input = ((DrawableOsuRuleset)drawable).KeyBindingInputManager;
                var position = drawable.Playfield.GamefieldToScreenSpace;
                batch(input, 1,
                    (19, move(position(first.StackedPosition))), (20, key(Key.Z)), (21, key(Key.Z, false)),
                    (139, move(position(second.StackedPosition))), (140, key(Key.Z)), (141, key(Key.Z, false)));
                Assert.That(clock.Judgement!.Consumed, Is.EqualTo(2));
                Assert.That(results.Select(r => r.Type), Is.EqualTo(new[] { HitResult.Great, HitResult.Ok }));
                manual.CurrentTime = 1200;
            });
            verifyReplay();
        }

        [Test]
        public void UnscoredRegrabStillChangesTheNextRelease()
        {
            var hold = new HoldNote { Column = 0, StartTime = 1000, Duration = 400 };
            loadMap(new ManiaBeatmap(new StageDefinition(4))
            {
                BeatmapInfo = { Ruleset = new ManiaRuleset().RulesetInfo },
                HitObjects = [hold]
            });
            connectHost(LatencyMode.ReduceGameplayWork);
            AddStep("hit then drop", () =>
            {
                batch(drawable.ChildrenOfType<ManiaInputManager>().First(), 1, (0, key(Key.D)), (20, key(Key.D, false)));
                manual.CurrentTime = 1040;
            });
            AddStep("re-grab in another frame", () =>
            {
                int before = processor.JudgedHits;
                batch(drawable.ChildrenOfType<ManiaInputManager>().First(), 1, (280, key(Key.D)));
                Assert.That(processor.JudgedHits, Is.EqualTo(before));
                manual.CurrentTime = 1300;
            });
            AddStep("release with the updated hold state", () =>
            {
                int before = clock.Judgement!.Consumed;
                batch(drawable.ChildrenOfType<ManiaInputManager>().First(), 1, (400, key(Key.D, false)));
                Assert.That(clock.Judgement.Consumed, Is.EqualTo(before + 1));
                Assert.That(results.Single(r => r.HitObject == hold.Tail).Type, Is.EqualTo(HitResult.Meh));
                manual.CurrentTime = 1500;
            });
            verifyReplay();
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ReleaseCanReuseHitTargets(bool reduce)
        {
            var windows = new CountingWindows();
            var first = new HitCircle { StartTime = 1000, Position = new Vector2(250, 190) };
            var second = new HitCircle { StartTime = 1180, Position = new Vector2(120, 190), HitWindows = windows };
            loadMap(new OsuBeatmap
            {
                BeatmapInfo = { Ruleset = new OsuRuleset().RulesetInfo },
                HitObjects = [first, second]
            });
            connectHost(reduce ? LatencyMode.ReduceGameplayWork : LatencyMode.Stock);
            OsuInputManager input = null!;
            int before = 0;
            AddStep("press and keep key held", () =>
            {
                input = ((DrawableOsuRuleset)drawable).KeyBindingInputManager;
                var pos = drawable.Playfield.GamefieldToScreenSpace(first.StackedPosition);
                batch(input, 1, (-1, move(pos)), (0, key(Key.Z)));
                manual.CurrentTime = 1010;
            });
            AddStep("release on an otherwise unchanged frame", () =>
            {
                before = windows.Reads;
                batch(input, 1, (20, key(Key.Z, false)));
                manual.CurrentTime = 1030;
            });
            AddStep("check snapshot work and press the same key again", () =>
            {
                Assert.That(windows.Reads - before, Is.EqualTo(reduce ? 0 : 1));
                var pos = drawable.Playfield.GamefieldToScreenSpace(second.StackedPosition);
                batch(input, 1, (179, move(pos)), (180, key(Key.Z)), (182, key(Key.Z, false)));
                Assert.That(clock.Judgement!.Consumed, Is.EqualTo(2));
                manual.CurrentTime = 1200;
            });
            verifyReplay();
        }
    }
}
