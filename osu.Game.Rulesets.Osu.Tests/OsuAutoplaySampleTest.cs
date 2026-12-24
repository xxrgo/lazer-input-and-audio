// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using NUnit.Framework;
using osu.Game.Rulesets.Osu.Objects.Drawables;
using osu.Game.Rulesets.Osu.Replays;
using osuTK;

namespace osu.Game.Rulesets.Osu.Tests
{
    [TestFixture]
    public class OsuAutoplaySampleTest
    {
        [Test]
        public void OnlyFreshSingleButtonAtCircleCentreQualifies()
        {
            var position = new Vector2(120, 240);
            var press = new OsuReplayFrame(200, position, OsuAction.LeftButton);
            Assert.That(DrawableHitCircle.HasAutoplayPress(null, press, position), Is.True);
            Assert.That(DrawableHitCircle.HasAutoplayPress(null, press, Vector2.Zero), Is.False);
            Assert.That(DrawableHitCircle.HasAutoplayPress(new OsuReplayFrame(100, position, OsuAction.LeftButton), press, position), Is.False);
            Assert.That(DrawableHitCircle.HasAutoplayPress(null, new OsuReplayFrame(200, position), position), Is.False);
            press.Actions.Add(OsuAction.RightButton);
            Assert.That(DrawableHitCircle.HasAutoplayPress(null, press, position), Is.False);
        }
    }
}
