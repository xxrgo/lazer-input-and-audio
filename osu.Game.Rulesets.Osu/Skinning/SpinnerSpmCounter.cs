// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using osu.Framework.Bindables;
using osu.Game.Graphics.Sprites;

namespace osu.Game.Rulesets.Osu.Skinning
{
    internal partial class SpinnerSpmCounter : OsuSpriteText
    {
        private double displayedSpeed = double.NaN;

        public void UpdateSpeed(ValueChangedEvent<double> change)
        {
            double speed = Math.Truncate(change.NewValue);

            // Negative values (including negative zero) can have a culture-specific sign.
            if (speed > 0 && speed == displayedSpeed)
                return;

            displayedSpeed = speed;
            Text = speed.ToString(@"#0");
        }
    }
}
