// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using System.Collections.Generic;
using System.Threading;
using osu.Framework.Input.Bindings;
using osu.Framework.Input.StateChanges;
using osu.Framework.Logging;
using osu.Framework.Platform.Windows;
using osuTK;

namespace osu.Framework.Latency
{
    public readonly record struct GameplayButton(InputKey Key, bool Pressed, Vector2 Position, double Time, long Sequence);

    public sealed partial class GameplayTimeline
    {
        private CursorSample drainedPosition;
        private volatile IJudge? judge;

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

            // Only the update thread consumes the detached results.
            private Batch? current;
            private int index;

            public long DispatchVersion { get; private set; }

            public JudgementWorker(GameplayTimeline play)
            {
                this.play = play;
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
                lock (play.gate)
                {
                    if (play.judge != this || failed) return;

                    // Withdrawing the snapshot also disarms any detached answers
                    // and rejects in-flight work. The original inputs remain intact.
                    if (evaluate == null)
                        current = null;
                    snapshot = evaluate;
                    invalidate();
                }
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
                    DispatchVersion++;
                current = ready;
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
                    index++;
            }

            void IJudge.Finish(long sequence)
            {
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
                        if (collect(packets, buttons, seed, min, max))
                        {
                            batch = new Batch(buttons.ToArray(), new T?[buttons.Count]);
                            evaluate(batch.Buttons, batch.Results);
                        }

                        lock (play.gate)
                        {
                            if (play.judge != this || !play.IsLive) return;
                            if (revision != version) continue;
                            ready = batch;
                            if (play.Has(LatencyMode.WakeOnInput))
                                InputReady.Set();
                        }
                    }
                }
                catch (Exception ex)
                {
                    lock (play.gate)
                    {
                        failed = true;
                        ready = null;
                    }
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
                        buttons.Add(new GameplayButton(packet.Key, packet.Pressed, position, play.Clock.At(packet.Ticks), packet.Sequence));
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
            }

            private sealed record Batch(GameplayButton[] Buttons, T?[] Results);
        }
    }
}
