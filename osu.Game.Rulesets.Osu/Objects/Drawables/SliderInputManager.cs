// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Input;
using osu.Framework.Input.Events;
using osu.Framework.Latency;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Objects.Drawables;
using osu.Game.Rulesets.Objects.Types;
using osu.Game.Rulesets.UI;
using osu.Game.Screens.Play;
using osuTK;

namespace osu.Game.Rulesets.Osu.Objects.Drawables
{
    public partial class SliderInputManager : Component, IRequireHighFrequencyMousePosition
    {
        /// <summary>
        /// Whether the slider is currently being tracked.
        /// </summary>
        public bool Tracking { get; private set; }

        [Resolved]
        private IGameplayClock? gameplayClock { get; set; }

        /// <summary>
        /// The point in time after which we can accept any key for tracking. Before this time, we may need to restrict tracking to the key used to hit the head circle.
        ///
        /// This is a requirement to stop the case where a player holds down one key (from before the slider) and taps the second key while maintaining full scoring (tracking) of sliders.
        /// Visually, this special case can be seen below (time increasing from left to right):
        ///
        ///  Z  Z+X  Z
        ///      o========o
        ///
        /// Without this logic, tracking would continue through the entire slider even though no key hold action is directly attributing to it.
        ///
        /// In all other cases, no special handling is required (either key being pressed is allowable as valid tracking).
        ///
        /// The reason for storing this as a time value (rather than a bool) is to correctly handle rewind scenarios.
        /// </summary>
        private double? timeToAcceptAnyKeyAfter;

        /// <summary>
        /// The actions that were pressed in the previous frame.
        /// </summary>
        private readonly List<OsuAction> lastPressedActions = new List<OsuAction>();

        private Vector2? screenSpaceMousePosition;
        private readonly DrawableSlider slider;
        private int nextLiveCheckpoint;
        private double lastCheckpointTime;
        private bool sampledTailOpening;
        private bool lastActionValid;

        public SliderInputManager(DrawableSlider slider)
        {
            this.slider = slider;
            this.slider.HitObjectApplied += resetState;
        }

        /// <summary>
        /// This component handles all input of the slider, so it should receive input no matter the position.
        /// </summary>
        public override bool ReceivePositionalInputAt(Vector2 screenSpacePos) => true;

        private bool judgingLive => Clock is FrameStabilityContainer { IsJudgingLive: true };

        internal void PrepareLiveButton()
        {
            if (slider.IsAlive && !slider.AllJudged)
                advanceCheckpoints();
        }

        // Binding dispatch has completed, so PressedActions now includes this
        // change even if the pointer stayed still for the entire hold.
        internal void OnLiveButton()
        {
            if (slider.IsAlive && !slider.AllJudged)
                updateTracking(IsMouseInFollowArea(Tracking));
        }

        protected override bool OnMouseMove(MouseMoveEvent e)
        {
            if (judgingLive && slider.IsLoaded)
                advanceCheckpoints();
            screenSpaceMousePosition = e.ScreenSpaceMousePosition;
            if (slider.IsLoaded && (judgingLive || (LatencyLab.Current is { EventTicks: > 0 } play && play.Has(LatencyMode.ContinuousInput))))
                updateTracking(IsMouseInFollowArea(Tracking));
            return base.OnMouseMove(e);
        }

        protected override void Update()
        {
            base.Update();
            if (judgingLive)
                advanceCheckpoints();
            updateTracking(IsMouseInFollowArea(Tracking));
        }

        // During a hitch the ball keeps moving, even if neither hand does.
        // Sample crossed checkpoints with the state *before* the next packet.
        private void advanceCheckpoints()
        {
            var nested = slider.HitObject.NestedHitObjects;
            while (nextLiveCheckpoint < nested.Count)
            {
                var obj = nested[nextLiveCheckpoint];
                bool opening = obj is SliderTailCircle && !sampledTailOpening;
                double at = opening
                    ? Math.Max(lastCheckpointTime, obj.StartTime + SliderEventGenerator.TAIL_LENIENCY)
                    : obj.StartTime;
                if (at >= Time.Current) break;

                // A stationary cursor can enter the follow area as the ball
                // approaches the end, even after the lenient interval opened.
                if (opening)
                    sampledTailOpening = true;
                else
                    nextLiveCheckpoint++;
                lastCheckpointTime = at;
                if (at <= slider.Result.TrackingHistory.Peek().time) continue;
                setTracking(at, lastActionValid && inFollowArea(Tracking, at));
            }
        }

        public void PostProcessHeadJudgement(DrawableSliderHead head)
        {
            if (!head.Judged || !head.Result.IsHit)
                return;

            if (!IsMouseInFollowArea(true))
                return;

            Debug.Assert(screenSpaceMousePosition != null);

            Vector2 mousePositionInSlider = slider.ToLocalSpace(screenSpaceMousePosition.Value) - slider.OriginPosition;

            // When the head is hit late:
            // - If the cursor has at all times been within range of the expanded follow area, hit all nested objects that have been passed through.
            // - If the cursor has at some point left the expanded follow area, miss those nested objects instead.

            bool allTicksInRange = true;

            foreach (var nested in slider.NestedHitObjects.OfType<DrawableOsuHitObject>())
            {
                // Skip nested objects that are already judged.
                if (nested.Judged)
                    continue;

                // Stop the process when a nested object is reached that can't be hit before the current time.
                if (nested.HitObject.StartTime > Time.Current)
                    break;

                float radius = getFollowRadius(true);
                double objectProgress = Math.Clamp((nested.HitObject.StartTime - slider.HitObject.StartTime) / slider.HitObject.Duration, 0, 1);
                Vector2 objectPosition = slider.HitObject.CurvePositionAt(objectProgress);

                // When the first nested object that is further outside the follow area is reached,
                // forcefully miss all other nested objects that would otherwise be valid to be hit.
                // This covers a case of a slider overlapping itself that requires tracking to a tick on an outer edge.
                if ((objectPosition - mousePositionInSlider).LengthSquared > radius * radius)
                {
                    allTicksInRange = false;
                    break;
                }
            }

            foreach (var nested in slider.NestedHitObjects.OfType<DrawableOsuHitObject>())
            {
                // Skip nested objects that are already judged.
                if (nested.Judged)
                    continue;

                // Stop the process when a nested object is reached that can't be hit before the current time.
                if (nested.HitObject.StartTime > Time.Current)
                    break;

                if (allTicksInRange)
                    nested.HitForcefully();
                else
                    nested.MissForcefully();
            }

            // If all ticks were hit so far, enable tracking the full extent.
            // If any ticks were missed, assume tracking would've broken at some point, and should only activate if the cursor is within the slider ball.
            // For the second case, this may be the last chance we have to enable tracking before other objects get judged, otherwise the same would normally happen via Update().
            updateTracking(allTicksInRange || IsMouseInFollowArea(false));
        }

        public void TryJudgeNestedObject(DrawableOsuHitObject nestedObject, double timeOffset)
        {
            bool useHistory = judgingLive || Clock is FrameStabilityContainer { ReplayUsesInputTime: true, IsRewinding: false };
            double earliest = nestedObject.HitObject.StartTime;
            switch (nestedObject)
            {
                case DrawableSliderRepeat:
                case DrawableSliderTick:
                    if (timeOffset < 0)
                        return;

                    break;

                case DrawableSliderTail:
                    if (timeOffset < SliderEventGenerator.TAIL_LENIENCY)
                        return;

                    // Ensure the tail can only activate after all previous ticks/repeats already have.
                    //
                    // This covers the edge case where the lenience may allow the tail to activate before
                    // the last tick, changing ordering of score/combo awarding.
                    var lastTick = slider.NestedHitObjects.LastOrDefault(o => o.HitObject is SliderTick || o.HitObject is SliderRepeat);
                    if (lastTick?.Judged == false)
                        return;

                    if (useHistory)
                        earliest = Math.Max(earliest + SliderEventGenerator.TAIL_LENIENCY, lastTick?.HitObject.StartTime ?? double.NegativeInfinity);
                    break;

                default:
                    return;
            }

            if (!slider.HeadCircle.Judged)
                return;

            double delay = (Clock as FrameStabilityContainer)?.AutomaticExpiryDelay ?? 0;
            bool following = Tracking;
            bool continuous = Clock is FrameStabilityContainer { ReplayInputHandler: not null } replay
                ? replay.ReplayUsesContinuousInput && !replay.IsRewinding
                : LatencyLab.Current is { UsesEventTime: true } play && play.Has(LatencyMode.ContinuousInput);
            if (useHistory || (continuous && timeOffset >= 0))
            {
                // Do not credit re-entry after the tick or penalise a departure
                // after it. The history is newest first and starts at -infinity.
                double at = Math.Min(Time.Current, nestedObject.HitObject.StartTime);
                foreach (var sample in slider.Result.TrackingHistory)
                {
                    if (sample.time > at) continue;
                    following = sample.tracking;
                    // For a tail, tracking at any point in its lenient interval
                    // counts. A release just after it opened must not erase that.
                    if (following || sample.time <= earliest) break;
                }
            }

            if (following)
                nestedObject.HitForcefully();
            else if (timeOffset >= delay)
                nestedObject.MissForcefully();
        }

        /// <summary>
        /// Whether the mouse is currently in the follow area.
        /// </summary>
        /// <param name="expanded">Whether to test against the maximum area of the follow circle.</param>
        public bool IsMouseInFollowArea(bool expanded) => inFollowArea(expanded, Time.Current);

        private bool inFollowArea(bool expanded, double time)
        {
            if (screenSpaceMousePosition is not Vector2 pos)
                return false;

            float radius = getFollowRadius(expanded);

            double followProgress = Math.Clamp((time - slider.HitObject.StartTime) / slider.HitObject.Duration, 0, 1);
            Vector2 followCirclePosition = slider.HitObject.CurvePositionAt(followProgress);
            Vector2 mousePositionInSlider = slider.ToLocalSpace(pos) - slider.OriginPosition;

            return (mousePositionInSlider - followCirclePosition).LengthSquared <= radius * radius;
        }

        /// <summary>
        /// Retrieves the radius of the follow area.
        /// </summary>
        /// <param name="expanded">Whether to return the maximum area of the follow circle.</param>
        private float getFollowRadius(bool expanded)
        {
            float radius = (float)slider.HitObject.Radius;

            if (expanded)
                radius *= DrawableSliderBall.FOLLOW_AREA;

            return radius;
        }

        /// <summary>
        /// Updates the tracking state.
        /// </summary>
        /// <param name="isValidTrackingPosition">Whether the current mouse position is valid to begin tracking.</param>
        private void updateTracking(bool isValidTrackingPosition)
        {
            if (gameplayClock?.IsRewinding == true)
            {
                nextLiveCheckpoint = 0;
                sampledTailOpening = false;
                lastCheckpointTime = double.NegativeInfinity;
                var trackingHistory = slider.Result.TrackingHistory;
                while (trackingHistory.TryPeek(out var historyEntry) && Time.Current < historyEntry.time)
                    trackingHistory.Pop();

                Debug.Assert(trackingHistory.Count > 0);

                Tracking = trackingHistory.Peek().tracking;
                return;
            }

            // Catch-up frames can precede several already-dispatched inputs. Do
            // not overwrite their history with the last key state in the batch.
            if (judgingLive && slider.Result.TrackingHistory.Peek().time > Time.Current)
                return;

            // from the point at which the head circle is hit, this will be non-null.
            // it may be null if the head circle was missed.
            OsuAction? headCircleHitAction = getInitialHitAction();

            if (headCircleHitAction == null)
                timeToAcceptAnyKeyAfter = null;

            // if the head circle was hit with a specific key, tracking should only occur while that key is pressed.
            if (headCircleHitAction != null && timeToAcceptAnyKeyAfter == null)
            {
                var otherKey = headCircleHitAction == OsuAction.RightButton ? OsuAction.LeftButton : OsuAction.RightButton;

                // we can start accepting any key once all other keys have been released in the previous frame.
                if (!lastPressedActions.Contains(otherKey))
                    timeToAcceptAnyKeyAfter = Time.Current;
            }

            if (slider.OsuActionInputManager == null)
                return;

            lastPressedActions.Clear();
            bool validTrackingAction = false;

            foreach (OsuAction action in slider.OsuActionInputManager.PressedActions)
            {
                if (isValidTrackingAction(action))
                    validTrackingAction = true;

                lastPressedActions.Add(action);
            }

            lastActionValid = validTrackingAction;
            setTracking(Time.Current,
                // even in an edge case where current time has exceeded the slider's time, we may not have finished judging.
                // we don't want to potentially update from Tracking=true to Tracking=false at this point.
                (!slider.AllJudged || Time.Current <= slider.HitObject.GetEndTime())
                // in valid position range
                && isValidTrackingPosition
                // valid action
                && validTrackingAction);
        }

        private void setTracking(double time, bool tracking)
        {
            if (Tracking == tracking) return;
            Tracking = tracking;
            slider.Result.TrackingHistory.Push((time, tracking));
        }

        private OsuAction? getInitialHitAction() => slider.HeadCircle?.HitAction;

        /// <summary>
        /// Check whether a given user input is a valid tracking action.
        /// </summary>
        private bool isValidTrackingAction(OsuAction action)
        {
            OsuAction? hitAction = getInitialHitAction();

            // if the head circle was hit, we may not yet be allowed to accept any key, so we must use the initial hit action.
            if (hitAction.HasValue && (!timeToAcceptAnyKeyAfter.HasValue || Time.Current <= timeToAcceptAnyKeyAfter.Value))
                return action == hitAction;

            return action == OsuAction.LeftButton || action == OsuAction.RightButton;
        }

        private void resetState(DrawableHitObject obj)
        {
            nextLiveCheckpoint = 0;
            sampledTailOpening = false;
            lastCheckpointTime = double.NegativeInfinity;
            lastActionValid = false;
            Tracking = false;
            timeToAcceptAnyKeyAfter = null;
            lastPressedActions.Clear();
            screenSpaceMousePosition = null;
        }

        protected override void Dispose(bool isDisposing)
        {
            base.Dispose(isDisposing);

            slider.HitObjectApplied -= resetState;
        }
    }
}
