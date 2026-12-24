// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using osu.Game.Rulesets.Replays;
using osu.Game.Skinning;

namespace osu.Game.Audio
{
    /// <summary>
    /// An object with a predictable one-shot sample in a generated autoplay replay.
    /// </summary>
    public interface IAutoplaySample
    {
        /// <summary>
        /// Return the playback balance for a confirmed edge at the object's start time,
        /// or null to leave playback to judgement.
        /// </summary>
        double? GetAutoplayBalance(PausableSkinnableSound sound, ReplayFrame? previous, ReplayFrame current);
    }
}
