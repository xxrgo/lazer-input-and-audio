// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using osu.Game.Audio;
using osu.Game.Rulesets.Mania.Replays;
using osu.Game.Rulesets.Replays;
using osu.Game.Skinning;

namespace osu.Game.Rulesets.Mania.Objects.Drawables
{
    public partial class DrawableNote : IAutoplaySample
    {
        double? IAutoplaySample.GetAutoplayBalance(PausableSkinnableSound sound, ReplayFrame? previous, ReplayFrame current)
        {
            if (sound != Samples || current is not ManiaReplayFrame frame ||
                !HasAutoplayEdge(previous as ManiaReplayFrame, frame, Action.Value, HitObject is TailNote))
                return null;

            // A release only plays the tail if the hold was actually started.
            if (HitObject is TailNote)
            {
                if (ParentHitObject is not DrawableHoldNote hold || !hold.Head.IsHit || !hold.IsHolding.Value)
                    return null;
            }
            else if (CheckHittable?.Invoke(ParentHitObject ?? this, HitObject.StartTime) != true)
                return null;

            return CalculateSamplePlaybackBalance(SamplePlaybackPosition);
        }

        internal static bool HasAutoplayEdge(ManiaReplayFrame? previous, ManiaReplayFrame current, ManiaAction action, bool release)
        {
            // Overlaps can produce repeated actions or a simultaneous key-up and
            // key-down with no edge in the resulting replay.
            var pressed = release ? previous : current;
            var released = release ? current : previous;
            if (pressed == null || released?.Actions.Contains(action) == true)
                return false;

            int index = pressed.Actions.IndexOf(action);
            return index >= 0 && index == pressed.Actions.LastIndexOf(action);
        }
    }
}
