// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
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
    /// HitObject references are identity tokens only. Drawables, bindables and
    /// score remain on Update. Audio can receive a prepared one-shot channel.
    /// </summary>
    public abstract class LiveJudgement
    {
        public sealed record Decision(HitObject Target, double Time, HitResult Result)
        {
            internal DirectHitsound? Sound { get; set; }
        }

        protected internal abstract void Judge(ReadOnlySpan<GameplayButton> buttons, Span<Decision?> results);

        public readonly struct Target
        {
            public readonly HitObject Object;
            public readonly double StartTime;
            public readonly HitWindows Windows;
            public readonly double Deadline;
            private readonly DirectHitsound? sound;

            internal Target(HitObject hitObject, SnapshotWindows windows, double delay, double windowScale, DirectHitsound? sound)
            {
                Object = hitObject;
                StartTime = hitObject.StartTime;
                Windows = windows;
                Deadline = StartTime + (windows.LastHit + delay) * windowScale;
                this.sound = sound;
            }

            public Decision At(double time, HitResult result) =>
                new Decision(Object, time, result) { Sound = result.IsHit() ? sound : null };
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
            internal Func<GameplayTimeline.JudgementWorker<Decision>.Evaluate>? CaptureKeys;
            internal bool ReduceWork;
            private SnapshotWindows? lastWindows;
            public bool KeysChangeTargets { get; set; }
            internal bool Direct;
            public event Action? BeforeButton;
            public event Action? ButtonProcessed;
            internal bool HasButtonListeners => ButtonProcessed != null;

            public Target Capture(DrawableHitObject drawable, double windowScale = 1, bool isRelease = false)
            {
                double delay = (drawable.Clock as FrameStabilityContainer)?.AutomaticExpiryDelay ?? 0;
                var sound = Direct && !isRelease && !drawable.Judged ? drawable.PrepareDirectHitsound() : null;
                var windows = drawable.HitObject.HitWindows;
                if (!ReduceWork || lastWindows == null || !lastWindows.Matches(windows))
                    lastWindows = new SnapshotWindows(windows);
                var target = new Target(drawable.HitObject, lastWindows, delay, windowScale, sound);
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
        internal sealed class SnapshotWindows : HitWindows
        {
            private readonly double[] windows = new double[(int)HitResult.Perfect + 1];

            public SnapshotWindows(HitWindows source)
            {
                for (HitResult r = HitResult.Miss; r <= HitResult.Perfect; r++)
                    windows[(int)r] = source.IsHitResultAllowed(r) ? source.WindowFor(r) : -1;
            }

            // Adjacent notes commonly have equal values, but mods can give a
            // single note different windows. Never share on type alone.
            public bool Matches(HitWindows source)
            {
                for (HitResult r = HitResult.Miss; r <= HitResult.Perfect; r++)
                {
                    if (windows[(int)r] != (source.IsHitResultAllowed(r) ? source.WindowFor(r) : -1))
                        return false;
                }
                return true;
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
            private bool directAvailable;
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
                bool direct = play.Has(LatencyMode.DirectHitsounds) && DirectHitsound.Supported && play == LatencyLab.Current &&
                              !ruleset.FrameStableClock.IsCatchingUp.Value && !ruleset.IsPaused.Value && !ruleset.HasReplayLoaded.Value;
                if (running && !dirty && projection == matrix && rate == currentRate && directAvailable == direct &&
                    frame?.BindingsChanged?.Invoke() != true)
                {
                    if (worker == null || dispatchVersion == worker.DispatchVersion) return;

                    // A release or an empty tap often changes only the held keys.
                    // The worker reuses the immutable targets and resets its own
                    // simulation for the new batch.
                    if (frame is { ReduceWork: true, KeysChangeTargets: false, CaptureKeys: { } refresh })
                    {
                        worker.Publish(refresh());
                        dispatchVersion = worker.DispatchVersion;
                        return;
                    }
                }

                running = true;
                dirty = false;
                projection = matrix;
                rate = currentRate;
                directAvailable = direct;
                frame = new Frame { Direct = direct, ReduceWork = play.Has(LatencyMode.ReduceGameplayWork) };
                var snapshot = ruleset.CreateLiveJudgement(frame);
                if (snapshot != null)
                {
                    frame.Sort();
                    worker ??= new GameplayTimeline.JudgementWorker<Decision>(play, static decision => decision.Sound);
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
        private readonly ImmutableArray<InputKey> initial;
        private readonly HashSet<InputKey> held = [];
        private readonly bool canPlayDirect;

        protected LiveJudgement(RulesetInputManager<TAction> manager, Frame frame)
            : this(manager.GameplayBindings, KeyCombination.FromInputState(manager.CurrentState).Keys, manager.MouseDisabled)
        {
            var bindingsAtCapture = manager.GameplayBindings;
            bool disabledAtCapture = manager.MouseDisabled;
            bool checkDirect = frame.Direct;
            frame.Direct = checkDirect && canPlayDirect && manager.AllowsDirectHitsounds;
            bool direct = frame.Direct;
            frame.BindingsChanged = () => manager.GameplayBindings != bindingsAtCapture || manager.MouseDisabled != disabledAtCapture ||
                                          (checkDirect && canPlayDirect && direct != manager.AllowsDirectHitsounds);
            if (frame.ReduceWork)
                frame.CaptureKeys = () => withKeys(KeyCombination.FromInputState(manager.CurrentState).Keys);
        }

        protected LiveJudgement(IEnumerable<IKeyBinding> mappings, IEnumerable<InputKey> pressed, bool disableMouse)
        {
            bindings = new Dictionary<InputKey, TAction>();
            canPlayDirect = true;
            foreach (var mapping in mappings)
            {
                // Chords, virtual modifiers and non-pointer devices stay with
                // KeyBindingContainer. Never infer an action from a default key.
                var keys = mapping.KeyCombination.Keys;
                if (keys.Length > 1)
                    canPlayDirect = false;
                if (keys.Length != 1 || keys[0] == InputKey.None || keys[0] > InputKey.MouseLastButton)
                    continue;
                if (disableMouse && keys[0] >= InputKey.FirstMouseButton)
                    continue;
                var action = mapping.GetAction<TAction>();
                if (!bindings.TryAdd(keys[0], action) && !EqualityComparer<TAction>.Default.Equals(action, bindings[keys[0]]))
                    canPlayDirect = false;
            }

            initial = pressed.ToImmutableArray();
        }

        private GameplayTimeline.JudgementWorker<Decision>.Evaluate withKeys(ImmutableArray<InputKey> keys)
            => (buttons, results) => judge(buttons, results, keys);

        protected internal sealed override void Judge(ReadOnlySpan<GameplayButton> buttons, Span<Decision?> results)
            => judge(buttons, results, initial);

        private void judge(ReadOnlySpan<GameplayButton> buttons, Span<Decision?> results, ImmutableArray<InputKey> pressed)
        {
            // A late packet can cause the same snapshot to be evaluated again.
            Reset();
            held.Clear();
            bool direct = canPlayDirect;
            foreach (var key in pressed)
            {
                if (KeyCombination.IsModifierKey(key)) direct = false;
                if (bindings.ContainsKey(key)) held.Add(key);
            }

            for (int i = 0; i < buttons.Length; i++)
            {
                var button = buttons[i];
                if (button.Pressed && button.Key is not (>= InputKey.A and <= InputKey.Number9 or InputKey.Space))
                    direct = false;
                if (!bindings.TryGetValue(button.Key, out var action))
                {
                    // An overlay shortcut or modifier can intercept later actions.
                    if (button.Pressed) direct = false;
                    continue;
                }

                if (button.Pressed ? !held.Add(button.Key) : !held.Remove(button.Key))
                    continue;

                // Both rulesets use SimultaneousBindingMode.Unique. An alternate
                // binding for a held action produces neither a press nor a release.
                if (anotherKeyHeld(button.Key, action)) continue;
                var decision = Judge(button, action);
                if (decision != null && (!direct || !button.Pressed))
                    decision.Sound = null;
                results[i] = decision;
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
