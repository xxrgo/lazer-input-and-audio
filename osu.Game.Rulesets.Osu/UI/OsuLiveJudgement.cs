// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using osu.Framework.Graphics;
using osu.Framework.Latency;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Osu.Objects;
using osu.Game.Rulesets.Osu.Objects.Drawables;
using osu.Game.Rulesets.Scoring;
using osu.Game.Rulesets.UI;
using osuTK;

namespace osu.Game.Rulesets.Osu.UI
{
    internal sealed class OsuLiveJudgement : LiveJudgement<OsuAction>
    {
        private readonly record struct Circle(Target Target, Matrix3 Inverse, bool Judged);

        private readonly List<Circle> circles = [];
        private readonly bool[] judged;

        public OsuLiveJudgement(OsuInputManager manager, OsuPlayfield playfield, Frame frame)
            : base(manager, frame)
        {
            // Same earliest-first order as HitObjectContainer. Capture the actual
            // receptor transform, including stacking, playfield scale and mod offsets.
            foreach (var obj in playfield.HitObjectContainer.AliveObjects)
            {
                var circle = obj as DrawableHitCircle;
                if (obj is DrawableSlider slider)
                {
                    frame.BeforeButton += slider.SliderInputManager.PrepareLiveButton;
                    frame.ButtonProcessed += slider.SliderInputManager.OnLiveButton;
                    circle = slider.HeadCircle;
                    double lastTick = slider.HitObject.StartTime;
                    foreach (var nested in slider.NestedHitObjects)
                    {
                        if (nested.HitObject is not (SliderRepeat or SliderTick)) continue;
                        lastTick = nested.HitObject.StartTime;
                        frame.CheckAfter(nested, lastTick);
                    }

                    frame.CheckAfter(slider.TailCircle, Math.Max(lastTick, slider.HitObject.EndTime + SliderEventGenerator.TAIL_LENIENCY));
                    frame.CheckAfter(slider, slider.HitObject.EndTime);
                }

                if (circle != null)
                    circles.Add(new Circle(frame.Capture(circle), circle.HitArea.DrawInfo.MatrixInverse, circle.Judged));
            }

            judged = new bool[circles.Count];
        }

        protected override void Reset()
        {
            for (int i = 0; i < circles.Count; i++)
                judged[i] = circles[i].Judged;
        }

        protected override Decision? Judge(GameplayButton button, OsuAction action)
        {
            if (!button.Pressed || action is not (OsuAction.LeftButton or OsuAction.RightButton))
                return null;

            const float radius = OsuHitObject.OBJECT_RADIUS;
            int previous = -1;
            for (int i = 0; i < circles.Count; i++)
            {
                var circle = circles[i];
                if (i > 0 && circles[i - 1].Target.StartTime < circle.Target.StartTime)
                    previous = i - 1;

                if (button.Time > circle.Target.Deadline)
                    judged[i] = true;
                if (judged[i]) continue;
                Vector2 local = Vector2Extensions.Transform(button.Position, circle.Inverse);
                if ((local - new Vector2(radius)).LengthSquared > radius * radius)
                    continue;

                var target = circle.Target;
                var result = target.Windows.ResultFor(button.Time - target.StartTime);
                double? blocker = previous >= 0 && !judged[previous] ? circles[previous].Target.StartTime : null;
                if (StartTimeOrderedHitPolicy.Check(button.Time, result, blocker) == ClickAction.Shake)
                    return new Decision(target.Object, button.Time, HitResult.None);

                // HandleHit will emit the forced misses through the ordinary score path.
                // Account for them now so another press can be judged before Update.
                for (int j = 0; j <= previous; j++)
                    judged[j] = true;
                judged[i] = true;
                return new Decision(target.Object, button.Time, result);
            }

            return null;
        }
    }
}
