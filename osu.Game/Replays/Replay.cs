// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System.Collections.Generic;
using System.Linq;
using osu.Game.Rulesets.Replays;
using osu.Game.Utils;

namespace osu.Game.Replays
{
    internal enum ReplaySliderTracking
    {
        CurrentFrame = 0,
        Continuous = 1,
        Independent = 2
    }

    public class Replay : IDeepCloneable<Replay>
    {
        /// <summary>
        /// Whether all frames for this replay have been received.
        /// If false, gameplay would be paused to wait for further data, for instance.
        /// </summary>
        public bool HasReceivedAllFrames = true;

        public List<ReplayFrame> Frames = new List<ReplayFrame>();
        internal bool PreserveInputTime;
        // Older recordings have fractional timestamps but no record of the slider rule.
        internal ReplaySliderTracking? SliderTracking;

        public Replay DeepClone()
        {
            return new Replay
            {
                HasReceivedAllFrames = HasReceivedAllFrames,
                PreserveInputTime = PreserveInputTime,
                SliderTracking = SliderTracking,
                // individual frames are mutable for now but hopefully this will not be a thing in the future.
                Frames = Frames.ToList(),
            };
        }
    }
}
