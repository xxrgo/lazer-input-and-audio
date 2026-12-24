// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System.Collections.Generic;
using osu.Game.Rulesets.Osu.Replays;
using osu.Game.Rulesets.Replays;
using osu.Game.Rulesets.UI;
using osu.Game.Scoring;
using osuTK;

namespace osu.Game.Rulesets.Osu.UI
{
    public partial class OsuReplayRecorder : ReplayRecorder<OsuAction>
    {
        public OsuReplayRecorder(Score score)
            : base(score)
        {
        }

        protected override ReplayFrame HandleFrame(Vector2 mousePosition, List<OsuAction> actions, ReplayFrame previousFrame)
            => new OsuReplayFrame(Time.Current, mousePosition, actions.ToArray());

        protected override bool InsertEarlierAction(List<ReplayFrame> frames, ReplayFrame action)
        {
            // Only backfill across motion, never across a later button transition.
            var press = (OsuReplayFrame)action;
            int index = frames.Count;
            while (index > 0 && frames[index - 1].Time > press.Time)
                index--;

            if (index == 0) return false;
            var before = (OsuReplayFrame)frames[index - 1];
            for (int i = index; i < frames.Count; i++)
            {
                if (frames[i] is not OsuReplayFrame motion || !System.Linq.Enumerable.SequenceEqual(before.Actions, motion.Actions))
                    return false;
            }

            for (int i = index; i < frames.Count; i++)
            {
                var motion = (OsuReplayFrame)frames[i];
                motion.Actions.Clear();
                motion.Actions.AddRange(press.Actions);
            }

            frames.Insert(index, press);
            return true;
        }
    }
}
