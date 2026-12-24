// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using osu.Framework.Input.Bindings;
using osu.Framework.Latency;
using osu.Game.Rulesets.Judgements;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Objects.Drawables;
using osu.Game.Rulesets.Scoring;
using osuTK;

namespace osu.Game.Rulesets.UI
{
    /// <summary>
    /// A ruleset snapshot built on Update and evaluated on the input judgement thread.
    /// HitObject references are identity tokens only. Drawables, bindables, score and
    /// sample playback remain exclusively on the normal ruleset dispatch path.
    /// </summary>
    public abstract class LiveJudgement
    {
        public sealed record Decision(HitObject Target, double Time, HitResult Result);

        protected internal abstract void Judge(ReadOnlySpan<GameplayButton> buttons, Span<Decision?> results);

        public readonly struct Target
        {
            public readonly HitObject Object;
            public readonly double StartTime;
            public readonly HitWindows Windows;
            public readonly double Deadline;

            internal Target(HitObject hitObject, double delay, double windowScale)
            {
                Object = hitObject;
                StartTime = hitObject.StartTime;
                var windows = new SnapshotWindows(hitObject.HitWindows);
                Windows = windows;
                Deadline = StartTime + (windows.LastHit + delay) * windowScale;
            }
        }

        /// <summary>
        /// The update side of a snapshot. These callbacks and active drawable
        /// references never cross the worker boundary.
        /// </summary>
        public sealed class Frame
        {
            private readonly List<(double time, int order, DrawableHitObject drawable, HitObject target)> deadlines = [];
            private int nextDeadline;
            internal Func<bool>? BindingsChanged;
            public event Action? BeforeButton;
            public event Action? ButtonProcessed;
            internal bool HasButtonListeners => ButtonProcessed != null;

            public Target Capture(DrawableHitObject drawable, double windowScale = 1)
            {
                double delay = (drawable.Clock as FrameStabilityContainer)?.AutomaticExpiryDelay ?? 0;
                var target = new Target(drawable.HitObject, delay, windowScale);
                CheckAfter(drawable, target.Deadline);
                return target;
            }

            // Checkpoints that occur before a later tap have to reach the score
            // processor first. The drawable still owns its ordinary result effects.
            public void CheckAfter(DrawableHitObject drawable, double time)
            {
                if (!drawable.Judged)
                    deadlines.Add((time, deadlines.Count, drawable, drawable.HitObject));
            }

            internal void Sort() => deadlines.Sort(static (a, b) => a.time == b.time ? a.order.CompareTo(b.order) : a.time.CompareTo(b.time));

            internal void AdvanceTo(double time, GameplayTimeline play)
            {
                BeforeButton?.Invoke();
                if (nextDeadline == deadlines.Count || deadlines[nextDeadline].time >= time) return;

                // A short slider can end before its head expires. Revisit blocked
                // ticks and tails once if another result just made them eligible.
                if (applyDue())
                    applyDue();

                bool applyDue()
                {
                    bool unlocked = false;
                    for (int i = nextDeadline; i < deadlines.Count && deadlines[i].time < time && play.IsLive; i++)
                    {
                        var entry = deadlines[i];
                        if (entry.drawable.IsAlive && entry.drawable.HitObject == entry.target && !entry.drawable.Judged)
                        {
                            if (!entry.drawable.UpdateResult(false)) continue;
                            if (i > nextDeadline) unlocked = true;
                        }

                        if (i == nextDeadline) nextDeadline++;
                    }
                    return unlocked;
                }
            }

            internal void ProcessButton() => ButtonProcessed?.Invoke();
        }

        // Retain the ruleset's actual post-mod windows and HitWindows.ResultFor
        // semantics without reading mutable difficulty or rate on another thread.
        private sealed class SnapshotWindows : HitWindows
        {
            private readonly double[] windows = new double[(int)HitResult.Perfect + 1];

            public SnapshotWindows(HitWindows source)
            {
                for (HitResult r = HitResult.Miss; r <= HitResult.Perfect; r++)
                    windows[(int)r] = source.IsHitResultAllowed(r) ? source.WindowFor(r) : -1;
            }

            public double LastHit => WindowFor(LowestSuccessfulHitResult());
            public override bool IsHitResultAllowed(HitResult result) => result >= HitResult.Miss && result <= HitResult.Perfect && windows[(int)result] >= 0;
            public override double WindowFor(HitResult result) => windows[(int)result];
            public override void SetDifficulty(double difficulty) => throw new NotSupportedException();
        }

        internal sealed class Session : IDisposable
        {
            private readonly DrawableRuleset ruleset;
            private readonly GameplayTimeline play;
            private GameplayTimeline.JudgementWorker<Decision>? worker;
            private long dispatchVersion;
            private Matrix3 projection;
            private double rate;
            private bool dirty = true;
            private bool running;
            private bool awaitingDecision;
            private Frame? frame;

            public bool Active => running && frame != null && play.IsLive;
            internal bool RecordSliderMotion => Active && frame!.HasButtonListeners;
            internal bool Ready => worker?.Ready == true;
            internal int Consumed { get; private set; }

            public Session(DrawableRuleset ruleset, GameplayTimeline play)
            {
                this.ruleset = ruleset;
                this.play = play;
                ruleset.Playfield.HitObjectUsageBegan += invalidate;
                ruleset.Playfield.HitObjectUsageFinished += invalidate;
                ruleset.NewResult += invalidate;
                ruleset.RevertResult += invalidate;
            }

            private void invalidate(HitObject _) => dirty = true;
            private void invalidate(JudgementResult _)
            {
                dirty = true;
                // A binding that the snapshot could not model can still score.
                // Its successors must see the actual notelock and hold state.
                // Automatic deadlines run before dispatch, and forced misses
                // from a confirmed hit arrive after TryConsume.
                if (awaitingDecision)
                {
                    awaitingDecision = false;
                    worker?.Publish(null);
                }
            }

            public void Refresh(bool active)
            {
                if (!play.IsLive) return;

                if (!active)
                {
                    if (running)
                        worker?.Publish(null);
                    running = false;
                    return;
                }

                var matrix = ruleset.Playfield.HitObjectContainer.DrawInfo.MatrixInverse;
                double currentRate = ruleset.FrameStableClock.Rate;
                if (running && !dirty && projection == matrix && rate == currentRate &&
                    dispatchVersion == (worker?.DispatchVersion ?? 0) && frame?.BindingsChanged?.Invoke() != true)
                    return;

                running = true;
                dirty = false;
                projection = matrix;
                rate = currentRate;
                frame = new Frame();
                var snapshot = ruleset.CreateLiveJudgement(frame);
                if (snapshot != null)
                {
                    frame.Sort();
                    worker ??= new GameplayTimeline.JudgementWorker<Decision>(play);
                    worker.Publish(snapshot.Judge);
                    dispatchVersion = worker.DispatchVersion;
                }
                else
                {
                    frame = null;
                    worker?.Publish(null);
                }
            }

            // A long update can straddle an automatic miss and a subsequent
            // press. Expire the old receptor before it can swallow the press.
            public void BeginInput(double time)
            {
                if (Active && play.EventTicks != 0)
                    frame!.AdvanceTo(time, play);

                // Ordinary handlers run before the merged queue and can also
                // change the targets of already-prepared strokes.
                awaitingDecision = Active;
            }

            public void EndInput()
            {
                awaitingDecision = false;
                if (Active && play.EventTicks != 0)
                    frame!.ProcessButton();
            }

            public bool TryConsume(HitObject target, double time, out HitResult result)
            {
                result = HitResult.None;
                if (worker?.Current is not { } decision || decision.Target != target || time != decision.Time)
                    return false;

                result = decision.Result;
                worker.Consume();
                awaitingDecision = false;
                Consumed++;
                return true;
            }

            public void Dispose()
            {
                running = false;
                frame = null;
                ruleset.Playfield.HitObjectUsageBegan -= invalidate;
                ruleset.Playfield.HitObjectUsageFinished -= invalidate;
                ruleset.NewResult -= invalidate;
                ruleset.RevertResult -= invalidate;
                worker?.Dispose();
                worker = null;
            }
        }
    }

    public abstract class LiveJudgement<TAction> : LiveJudgement where TAction : struct
    {
        private readonly Dictionary<InputKey, TAction> bindings;
        private readonly HashSet<InputKey> initial;
        private readonly HashSet<InputKey> held = [];

        protected LiveJudgement(RulesetInputManager<TAction> manager, Frame frame)
            : this(manager.GameplayBindings, KeyCombination.FromInputState(manager.CurrentState).Keys, manager.MouseDisabled)
        {
            var bindingsAtCapture = manager.GameplayBindings;
            bool disabledAtCapture = manager.MouseDisabled;
            frame.BindingsChanged = () => manager.GameplayBindings != bindingsAtCapture || manager.MouseDisabled != disabledAtCapture;
        }

        protected LiveJudgement(IEnumerable<IKeyBinding> mappings, IEnumerable<InputKey> pressed, bool disableMouse)
        {
            bindings = new Dictionary<InputKey, TAction>();
            foreach (var mapping in mappings)
            {
                // Chords, virtual modifiers and non-pointer devices stay with
                // KeyBindingContainer. Never infer an action from a default key.
                var keys = mapping.KeyCombination.Keys;
                if (keys.Length != 1 || keys[0] == InputKey.None || keys[0] > InputKey.MouseLastButton)
                    continue;
                if (disableMouse && keys[0] >= InputKey.FirstMouseButton)
                    continue;
                bindings.TryAdd(keys[0], mapping.GetAction<TAction>());
            }

            initial = pressed.Where(bindings.ContainsKey).ToHashSet();
        }

        protected internal sealed override void Judge(ReadOnlySpan<GameplayButton> buttons, Span<Decision?> results)
        {
            // A late packet can cause the same snapshot to be evaluated again.
            Reset();
            held.Clear();
            held.UnionWith(initial);
            for (int i = 0; i < buttons.Length; i++)
            {
                var button = buttons[i];
                if (!bindings.TryGetValue(button.Key, out var action))
                    continue;

                if (button.Pressed ? !held.Add(button.Key) : !held.Remove(button.Key))
                    continue;

                // Both rulesets use SimultaneousBindingMode.Unique. An alternate
                // binding for a held action produces neither a press nor a release.
                if (anotherKeyHeld(button.Key, action)) continue;
                results[i] = Judge(button, action);
            }
        }

        private bool anotherKeyHeld(InputKey changed, TAction action)
        {
            foreach (var key in held)
                if (key != changed && EqualityComparer<TAction>.Default.Equals(bindings[key], action))
                    return true;
            return false;
        }

        protected abstract void Reset();
        protected abstract Decision? Judge(GameplayButton button, TAction action);
    }
}
