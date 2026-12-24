// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using osu.Framework.Allocation;
using osu.Game.Audio;
using osu.Game.Rulesets.Osu.Replays;
using osu.Game.Rulesets.Osu.UI;
using osu.Game.Rulesets.Replays;
using osu.Game.Skinning;
using osuTK;

namespace osu.Game.Rulesets.Osu.Objects.Drawables
{
    public partial class DrawableHitCircle : IAutoplaySample
    {
        [Resolved]
        private OsuPlayfield? samplePlayfield { get; set; }

        double? IAutoplaySample.GetAutoplayBalance(PausableSkinnableSound sound, ReplayFrame? previous, ReplayFrame current)
        {
            // Only free-standing circles. Slider head, tracking and tail playback
            // have their own judgement conditions.
            if (sound != Samples || ParentHitObject != null || HitObject.GetType() != typeof(HitCircle) ||
                samplePlayfield == null || current is not OsuReplayFrame frame ||
                !HasAutoplayPress(previous as OsuReplayFrame, frame, HitObject.StackedPosition))
                return null;

            // Leave note lock and simultaneous or overlapping objects to judgement.
            foreach (var other in samplePlayfield.HitObjectContainer.AliveEntries.Values)
            {
                if (other != this && !other.AllJudged && other.HitObject.StartTime <= HitObject.StartTime)
                    return null;
            }

            if (CheckHittable?.Invoke(this, HitObject.StartTime, ResultFor(0)) != ClickAction.Hit)
                return null;

            return CalculateSamplePlaybackBalance(SamplePlaybackPosition);
        }

        internal static bool HasAutoplayPress(OsuReplayFrame? previous, OsuReplayFrame current, Vector2 position)
            => current.Position == position && current.Actions.Count == 1 &&
               current.Actions[0] is OsuAction.LeftButton or OsuAction.RightButton &&
               previous?.Actions.Contains(current.Actions[0]) != true;
    }
}
