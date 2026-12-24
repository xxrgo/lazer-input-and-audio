// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System.Linq;
using NUnit.Framework;
using osu.Game.Rulesets.Mania.Beatmaps;
using osu.Game.Rulesets.Mania.Objects;
using osu.Game.Rulesets.Mania.Objects.Drawables;
using osu.Game.Rulesets.Mania.Replays;

namespace osu.Game.Rulesets.Mania.Tests
{
    [TestFixture]
    public class ManiaAutoplaySampleTest
    {
        [Test]
        public void OnlyGeneratedEdgesPlayAcrossColumnsAndHoldEndpoints()
        {
            var beatmap = new ManiaBeatmap(new StageDefinition(2))
            {
                HitObjects =
                {
                    new HoldNote { Column = 0, StartTime = 100, EndTime = 300 },
                    new Note { Column = 1, StartTime = 200 },
                }
            };

            var frames = new ManiaAutoGenerator(beatmap).Generate().Frames.Cast<ManiaReplayFrame>().ToArray();
            Assert.That(frames.Select(f => f.Time), Is.EqualTo(new double[] { 100, 200, 220, 300 }));
            Assert.That(DrawableNote.HasAutoplayEdge(null, frames[0], ManiaAction.Key1, false), Is.True);
            Assert.That(DrawableNote.HasAutoplayEdge(frames[0], frames[1], ManiaAction.Key1, false), Is.False);
            Assert.That(DrawableNote.HasAutoplayEdge(frames[0], frames[1], ManiaAction.Key2, false), Is.True);
            Assert.That(DrawableNote.HasAutoplayEdge(frames[1], frames[2], ManiaAction.Key1, true), Is.False);
            Assert.That(DrawableNote.HasAutoplayEdge(frames[2], frames[3], ManiaAction.Key1, true), Is.True);
        }

        [Test]
        public void DuplicateColumnIsAmbiguous()
        {
            var frame = new ManiaReplayFrame(100, ManiaAction.Key1, ManiaAction.Key1);
            Assert.That(DrawableNote.HasAutoplayEdge(null, frame, ManiaAction.Key1, false), Is.False);
            Assert.That(DrawableNote.HasAutoplayEdge(frame, new ManiaReplayFrame(200), ManiaAction.Key1, true), Is.False);
        }
    }
}
