// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using osu.Framework.Input.Bindings;
using osu.Framework.Input.StateChanges;
using osu.Framework.Logging;
using osu.Framework.Platform.Windows;
using osuTK;

namespace osu.Framework.Latency
{
    public readonly record struct GameplayButton(InputKey Key, bool Pressed, Vector2 Position, double Time, long Sequence, long Ticks = 0);

    public sealed partial class GameplayTimeline
    {
        private CursorSample drainedPosition;
        private volatile IJudge? judge;
        internal bool IsDispatching(long id) => dispatchOwner == this && dispatch.Sequence == id;

        private interface IJudge : IDisposable
        {
            bool Notify(CapturedInput input);
            void Invalidate();
            void Detach();
            void Finish(long sequence);
        }

        /// <summary>
        /// Evaluates the pending strokes against the last published ruleset snapshot, even
        /// when Update is stalled. Only a matching, completed batch may be consumed, during
        /// normal binding dispatch. Update never waits for a decision or dispatches twice.
        /// </summary>
        public sealed class JudgementWorker<T> : IJudge where T : class
        {
            public delegate void Evaluate(ReadOnlySpan<GameplayButton> buttons, Span<T?> results);

            private readonly GameplayTimeline play;
            private readonly AutoResetEvent wake = new AutoResetEvent(false);
            private readonly Thread thread;
            private Evaluate? snapshot;
            private long revision;
            private long latestButton;
            private Batch? ready;
            private volatile bool failed;
            private readonly Func<T, DirectHitsound?>? soundFor;
            private Dictionary<long, DirectHitsound> pendingSounds = [];
            private Dictionary<long, DirectHitsound> dispatchSounds = [];
            private long lastSoundSequence;
            private bool awaitingFrame;

            // Only the update thread consumes the detached results.
            private Batch? current;
            private long readyAt;
            private long currentAt;
            private int index;

            public long DispatchVersion { get; private set; }

            public JudgementWorker(GameplayTimeline play, Func<T, DirectHitsound?>? soundFor = null)
            {
                this.play = play;
                if (play.Has(LatencyMode.DirectHitsounds))
                    this.soundFor = soundFor;
                thread = new Thread(run) { Name = "Gameplay judgement", IsBackground = true };
                lock (play.gate)
                {
                    if (!play.IsLive || !play.Has(LatencyMode.IndependentJudgement) || play.judge != null)
                        throw new InvalidOperationException("A judgement worker requires its own live play.");

                    thread.Start();
                    play.judge = this;
                }
            }

            public void Publish(Evaluate? evaluate)
            {
                Dictionary<long, DirectHitsound>? withdrawn = null;
                lock (play.gate)
                {
                    if (play.judge != this || failed) return;

                    // Keys already waiting when the ruleset became available
                    // may still be dispatched. Don't play them retroactively.
                    if (snapshot == null)
                        lastSoundSequence = play.sequence;

                    // Withdrawing the snapshot also disarms any detached answers
                    // and rejects in-flight work. The original inputs remain intact.
                    if (evaluate == null)
                    {
                        current = null;
                        withdrawn = withdrawPending();
                    }
                    awaitingFrame = false;
                    snapshot = evaluate;
                    invalidate();
                }

                cancel(withdrawn);
                // Unexpected grades invalidate the remaining predictions during
                // dispatch. Keep matching voices until each input is handled,
                // or a subsequent valid hit could play the same sound twice.
                if (evaluate == null && dispatchOwner != play)
                    cancel(dispatchSounds);
            }

            // Caller holds the capture gate. Stop channels only after releasing it.
            private Dictionary<long, DirectHitsound>? withdrawPending()
            {
                if (pendingSounds.Count == 0) return null;
                var withdrawn = pendingSounds;
                pendingSounds = [];
                return withdrawn;
            }

            private static void cancel(Dictionary<long, DirectHitsound>? sounds)
            {
                if (sounds == null) return;
                foreach (var sound in sounds.Values)
                    sound.Cancel();
                sounds.Clear();
            }

            bool IJudge.Notify(CapturedInput input)
            {
                if (failed || snapshot == null) return false;

                if (input.Change is KeyboardKeyInput or MouseButtonInput)
                    latestButton = Math.Max(latestButton, input.Ticks);
                else if (!input.IsMotion || input.Ticks > latestButton)
                    return false;

                // An earlier motion (including ties) or an additional button may
                // change the entire order. Never reuse the old per-button answers.
                invalidate();
                return true;
            }

            private void invalidate()
            {
                revision++;
                ready = null;
                if (latestButton > 0 && snapshot != null)
                    wake.Set();
            }

            void IJudge.Invalidate()
            {
                if (latestButton > 0)
                    invalidate();
            }

            public bool Ready
            {
                get
                {
                    lock (play.gate)
                        return ready != null;
                }
            }

            void IJudge.Detach()
            {
                if (latestButton > 0)
                {
                    (dispatchSounds, pendingSounds) = (pendingSounds, dispatchSounds);
                    pendingSounds.Clear();
                    DispatchVersion++;
                    // Input behind this batch may depend on how it was bound.
                    // Don't sound that input until Update republishes key state.
                    awaitingFrame = true;
                }
                current = ready;
                currentAt = readyAt;
                index = 0;
                latestButton = 0;
                ready = null;
                revision++;
            }

            public T? Current => current != null && index < current.Buttons.Length && !failed && play.IsLive && play.judge == this &&
                                 dispatchOwner == play && dispatch.Sequence == current.Buttons[index].Sequence
                ? current.Results[index]
                : null;

            public void Consume()
            {
                if (Current != null)
                {
                    // Only time the decision that actually survived binding and target validation.
                    if (play.History is { } history && history.Current.Judged == 0)
                        history.Current.Judged = currentAt;
                    index++;
                }
            }

            void IJudge.Finish(long sequence)
            {
                // A key can be intercepted before reaching the ruleset. A sound
                // already adopted by PlaySamples ignores cancellation.
                if (dispatchSounds.Count > 0 && dispatchSounds.Remove(sequence, out var triggered))
                    triggered.Cancel();

                if (current == null || index >= current.Buttons.Length || current.Buttons[index].Sequence != sequence)
                    return;

                // If gameplay didn't receive a predicted action (e.g. UI captured
                // it), the state used for subsequent strokes is no longer valid.
                if (current.Results[index++] != null)
                    current = null;
            }

            private void run()
            {
                try
                {
                    using var scheduling = MultimediaScheduling.TryEnter(play.Mode);
                    var packets = new List<Packet>(128);
                    var buttons = new List<GameplayButton>(16);

                    while (wake.WaitOne())
                    {
                        Evaluate evaluate;
                        long version;
                        CursorSample seed;
                        Vector2 min;
                        Vector2 max;
                        lock (play.gate)
                        {
                            if (play.judge != this || !play.IsLive) return;
                            if (latestButton == 0 || snapshot == null) continue;

                            evaluate = snapshot;
                            version = revision;
                            seed = play.drainedPosition;
                            min = play.minimum;
                            max = play.maximum;
                            packets.Clear();
                            // The update thread can detach and apply the queue while
                            // we work. Copy values only, including mutable button cycles.
                            foreach (var input in play.pending)
                            {
                                if (input.Ticks > latestButton) continue;
                                if (Packet.Copy(input) is not { } packet)
                                {
                                    packets.Clear();
                                    break;
                                }
                                packets.Add(packet);
                            }
                        }

                        packets.Sort(static (a, b) => compareTime(a.Ticks, a.Motion, a.Sequence, b.Ticks, b.Motion, b.Sequence));
                        buttons.Clear();
                        Batch? batch = null;
                        long evaluated = 0;
                        if (collect(packets, buttons, seed, min, max))
                        {
                            batch = new Batch(buttons.ToArray(), new T?[buttons.Count]);
                            evaluate(batch.Buttons, batch.Results);
                            if (play.History != null)
                                evaluated = Stopwatch.GetTimestamp();
                            if (soundFor != null)
                                playHitsounds(batch, version);
                        }

                        lock (play.gate)
                        {
                            if (play.judge != this || !play.IsLive) return;
                            if (revision != version) continue;
                            // An unsupported packet invalidates predictions, but an
                            // earlier press may already be audible. Dispatch still
                            // adopts that exact voice or cancels it in Finish().
                            ready = batch;
                            readyAt = evaluated;
                            if (play.Has(LatencyMode.WakeOnInput))
                                InputReady.Set();
                        }
                    }
                }
                catch (Exception ex)
                {
                    Dictionary<long, DirectHitsound>? withdrawn;
                    lock (play.gate)
                    {
                        failed = true;
                        ready = null;
                        withdrawn = withdrawPending();
                    }
                    cancel(withdrawn);
                    Logger.Error(ex, "Using normal judgement for the remainder of this play.");
                }
            }

            private bool collect(List<Packet> packets, List<GameplayButton> buttons, CursorSample seed, Vector2 min, Vector2 max)
            {
                Vector2 position = seed.Position;
                foreach (var packet in packets)
                {
                    // Older packets need the update thread's history.
                    if (packet.Ticks < seed.Ticks) return false;
                    if (packet.Motion)
                        position = Vector2.Clamp(packet.Relative ? position + packet.Position : packet.Position, min, max);
                    else
                    {
                        double time = play.Clock.At(packet.Ticks);
                        // A pending batch can span two clock anchors. Project the
                        // same ordered times that dispatch will commit one by one.
                        if (play.guardInputTime && buttons.Count > 0)
                            time = Math.Max(time, buttons[^1].Time);
                        buttons.Add(new GameplayButton(packet.Key, packet.Pressed, position, time, packet.Sequence, packet.Ticks));
                    }
                }
                return buttons.Count > 0;
            }

            private readonly record struct Packet(long Ticks, long Sequence, InputKey Key, bool Pressed, Vector2 Position, bool Relative = false)
            {
                public bool Motion => Key == InputKey.None;

                public static Packet? Copy(CapturedInput input) => input.Change switch
                {
                    MousePositionAbsoluteInput a => new Packet(input.Ticks, input.Sequence, InputKey.None, false, a.Position),
                    MousePositionRelativeInput r => new Packet(input.Ticks, input.Sequence, InputKey.None, false, r.Delta, true),
                    KeyboardKeyInput { Entries.Length: 1 } k => new Packet(input.Ticks, input.Sequence, KeyCombination.FromKey(k.Entries[0].Button), k.Entries[0].IsPressed, default),
                    MouseButtonInput { Entries.Length: 1 } m => new Packet(input.Ticks, input.Sequence, KeyCombination.FromMouseButton(m.Entries[0].Button), m.Entries[0].IsPressed, default),
                    // Composite presses need the state at dispatch.
                    _ => null
                };
            }

            private void playHitsounds(Batch batch, long version)
            {
                for (int i = 0; i < batch.Buttons.Length; i++)
                {
                    var button = batch.Buttons[i];
                    if (!button.Pressed) continue;
                    var sound = batch.Results[i] is { } decision ? soundFor!(decision) : null;
                    DirectHitsound? withdrawn = null;

                    // Re-evaluation after a second button or late motion must not
                    // retrigger an earlier stroke, even if its target has changed.
                    lock (play.gate)
                    {
                        if (play.judge != this || !play.IsLive || revision != version || awaitingFrame) return;
                        if (button.Sequence <= lastSoundSequence)
                        {
                            if (!pendingSounds.TryGetValue(button.Sequence, out var previous) || previous == sound) continue;
                            withdrawn = previous;
                        }
                        else
                        {
                            if (sound == null || !play.Clock.IsCurrent(button.Ticks, button.Time) || !sound.Reserve(play, button))
                                continue;
                            lastSoundSequence = button.Sequence;
                            pendingSounds.Add(button.Sequence, sound);
                        }
                    }

                    // Never call into the audio system with the capture gate held.
                    if (withdrawn != null)
                        withdrawn.Cancel();
                    else
                        sound!.Start();
                }
            }

            public void Dispose()
            {
                lock (play.gate)
                {
                    if (play.judge != this) return;
                    play.judge = null;
                    snapshot = null;
                    ready = null;
                    wake.Set();
                }
                thread.Join();
                wake.Dispose();
                cancel(pendingSounds);
                cancel(dispatchSounds);
            }

            private sealed record Batch(GameplayButton[] Buttons, T?[] Results);
        }
    }
}
