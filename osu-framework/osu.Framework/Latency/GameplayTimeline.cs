// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using osu.Framework.Input;
using osu.Framework.Input.Handlers;
using osu.Framework.Input.StateChanges;
using osu.Framework.Input.States;
using osuTK;

namespace osu.Framework.Latency
{
    internal enum InputOrigin
    {
        Keyboard,
        Tablet,
        Pen,
        Mouse
    }

    public readonly record struct CursorSample(Vector2 Position, long Ticks, long Sequence);

    internal readonly record struct CapturedInput(IInput Change, InputOrigin Origin, long Ticks, long Sequence, InputHandler? Handler)
    {
        public bool IsMotion => Change is MousePositionAbsoluteInput or MousePositionRelativeInput;
    }

    /// <summary>
    /// A single play's live input. The producer publishes the most recent position to draw
    /// while the update thread owns the batch it just detached. Draw never drains the queue.
    /// </summary>
    public sealed partial class GameplayTimeline
    {
        private const LatencyMode mergedInput = LatencyMode.NativeInput | LatencyMode.EventOrder | LatencyMode.IndependentJudgement;

        private readonly Lock gate = new Lock();
        private List<CapturedInput> pending = new List<CapturedInput>(128);
        private List<CapturedInput> consuming = new List<CapturedInput>(128);
        private CursorSample latest;
        private long sequence;
        private Vector2 minimum;
        private Vector2 maximum;
        private InputOrigin pointerSource = InputOrigin.Mouse;
        private long lastMotion;
        // The update thread alone owns this history. It is never a waiting queue.
        private readonly CursorSample[] history = new CursorSample[256];
        private int historyNext;
        private int historyCount;
        private volatile bool accepting;
        private volatile bool closed;
        private volatile bool native;

        [ThreadStatic]
        private static GameplayTimeline? dispatchOwner;

        [ThreadStatic]
        private static CapturedInput dispatch;

        [ThreadStatic]
        private static Vector2? historicalPosition;

        [ThreadStatic]
        private static double? eventTime;

        public static Vector2? HistoricalPosition => historicalPosition;

        public LatencyMode Mode { get; }
        public long AppliedMotionTicks { get; private set; }
        public TimingStatistics? Statistics { get; } = TimingStatistics.Enabled ? new TimingStatistics() : null;
        internal TimingHistory? History { get; }
        internal TimingHistory.Frames? Frames { get; }

        public InputTimeMap Clock { get; } = new InputTimeMap();

        public bool Has(LatencyMode feature) => (Mode & feature) == feature;
        public bool UsesEventTime => (Mode & (LatencyMode.EventTime | LatencyMode.IndependentJudgement)) != 0;
        public bool UsesEventOrder => (Mode & (LatencyMode.EventOrder | LatencyMode.IndependentJudgement)) != 0;
        internal bool UsesMergedQueue => (Mode & mergedInput) != 0;
        internal bool UsesTimeline => UsesMergedQueue || Has(LatencyMode.LateCursor);
        internal bool Accepting => accepting && !closed;
        internal bool Native { get => native; set => native = value; }
        public bool IsLive => !closed;
        internal static readonly AutoResetEvent InputReady = new AutoResetEvent(false);
        public long EventTicks => dispatchOwner == this ? dispatch.Ticks : 0;
        private bool guardInputTime => Has(LatencyMode.FrameTimeline | LatencyMode.HoldClockOnGap);
        public double? EventTime => EventTicks > 0 && Clock.Ready
            ? eventTime ??= Clock.At(dispatch.Ticks, guardInputTime)
            : null;

        public CursorSample Latest
        {
            get
            {
                lock (gate)
                    return latest;
            }
        }

        internal GameplayTimeline(LatencyMode mode, Vector2 start, Vector2 size, TimingHistory? history = null)
        {
            Mode = mode;
            History = history;
            if (history != null)
                Frames = new TimingHistory.Frames(history);
            if (size.X > 0 && size.Y > 0)
                SetBounds(start, Vector2.Zero, size);
        }

        internal void SetBounds(Vector2 seed, Vector2 min, Vector2 size)
        {
            lock (gate)
            {
                if (closed || size.X < 1 || size.Y < 1) return;

                Vector2 max = min + size - Vector2.One;
                if (minimum != min || maximum != max)
                    judge?.Invalidate();
                minimum = min;
                maximum = max;
                if (!accepting)
                {
                    latest = new CursorSample(Vector2.Clamp(seed, minimum, maximum), 0, 0);
                    drainedPosition = latest;
                    remember(latest);
                    accepting = true;
                }
                else
                    latest = latest with { Position = Vector2.Clamp(latest.Position, minimum, maximum) };
            }
        }

        internal void Close()
        {
            IJudge? previous;
            lock (gate)
            {
                closed = true;
                accepting = false;
                pending.Clear();
                previous = judge;
            }
            previous?.Dispose();
        }

        // The old capture window can disappear before a physical release reaches
        // either reader. Clear the framework state only, before processing the new queue.
        internal static void ReleaseForHandoff(InputState state, IInputStateChangeHandler handler)
        {
            if (state.Keyboard.Keys.HasAnyButtonPressed)
                new KeyboardKeyInput(null, state.Keyboard.Keys).Apply(state, handler);
            if (state.Mouse.Buttons.HasAnyButtonPressed)
                new MouseButtonInput(new ButtonStates<osuTK.Input.MouseButton>(), state.Mouse.Buttons).Apply(state, handler);
        }

        internal bool Enqueue(IInput change, InputOrigin origin, long ticks, InputHandler? handler = null, bool observeOnly = false)
        {
            lock (gate)
            {
                if (!Accepting)
                    return false;

                var input = new CapturedInput(change, origin, ticks, ++sequence, handler);
                if (input.IsMotion)
                {
                    // Preserve o!f's tablet > pen > mouse priority and its 50 ms hand-off.
                    if (origin > pointerSource && ticks - lastMotion < Stopwatch.Frequency / 20)
                        return !observeOnly;

                    // A producer can be preempted between capture and publication.
                    // Keep a late absolute packet for tap ordering, without moving
                    // the visual cursor backwards to an older point.
                    if (ticks >= lastMotion || change is MousePositionRelativeInput)
                    {
                        pointerSource = origin;
                        lastMotion = Math.Max(lastMotion, ticks);
                        Vector2 position = change is MousePositionAbsoluteInput absolute
                            ? absolute.Position
                            : latest.Position + ((MousePositionRelativeInput)change).Delta;

                        latest = new CursorSample(Vector2.Clamp(position, minimum, maximum), lastMotion, sequence);
                    }
                }

                if (observeOnly) return false;
                pending.Add(input);
                if (judge?.Notify(input) != true)
                    NotifyUpdate(change);
                return true;
            }
        }

        internal void NotifyUpdate(IInput input)
        {
            // Publish before waking. Continuous pen and mouse movement must not
            // turn an 8 kHz polling rate into 8,000 full scene updates per second.
            if (Has(LatencyMode.WakeOnInput) && input is KeyboardKeyInput or MouseButtonInput)
                InputReady.Set();
        }

        internal List<CapturedInput> Drain()
        {
            consuming.Clear();
            lock (gate)
            {
                judge?.Detach();
                (consuming, pending) = (pending, consuming);
            }

            if (consuming.Count > 1)
                consuming.Sort(UsesEventOrder ? compareTime : compareHandler);

            return consuming;
        }

        private void remember(CursorSample sample)
        {
            history[historyNext] = sample;
            historyNext = (historyNext + 1) % history.Length;
            if (historyCount < history.Length) historyCount++;
        }

        private CursorSample? positionAt(long ticks)
        {
            CursorSample? best = null;
            for (int i = 1; i <= historyCount; i++)
            {
                ref readonly var entry = ref history[(historyNext + history.Length - i) % history.Length];
                if (entry.Ticks <= ticks && (best == null || entry.Ticks > best.Value.Ticks))
                    best = entry;
            }

            return best;
        }

        private static int compareTime(CapturedInput a, CapturedInput b)
            => compareTime(a.Ticks, a.IsMotion, a.Sequence, b.Ticks, b.IsMotion, b.Sequence);

        private static int compareTime(long ticks, bool motion, long seq, long otherTicks, bool otherMotion, long otherSeq)
        {
            int byTime = ticks.CompareTo(otherTicks);
            if (byTime != 0) return byTime;
            if (motion != otherMotion) return motion ? -1 : 1;
            return seq.CompareTo(otherSeq);
        }

        private static int compareHandler(CapturedInput a, CapturedInput b)
        {
            int byOrigin = ((int)a.Origin).CompareTo((int)b.Origin);
            return byOrigin != 0 ? byOrigin : a.Sequence.CompareTo(b.Sequence);
        }

        // o!f forwards a state change through nested managers and key bindings synchronously.
        // Scope the stamp to that call so repeats, other hosts and replays cannot inherit it.
        internal void Apply(CapturedInput input, InputState state, IInputStateChangeHandler handler)
        {
            // A callback earlier in this batch can end the play or seek.
            if (closed) return;

            var previous = dispatchOwner;
            var last = dispatch;
            var previousPosition = historicalPosition;
            var previousTime = eventTime;
            dispatchOwner = this;
            dispatch = input;
            historicalPosition = null;
            eventTime = null;
            try
            {
                // Never defer motion. A producer resuming after another update
                // can still deliver a button stamped before the current cursor.
                if (UsesEventOrder && input.Ticks < AppliedMotionTicks)
                {
                    if (input.Change is MousePositionAbsoluteInput old)
                    {
                        remember(new CursorSample(old.Position, input.Ticks, input.Sequence));
                        return;
                    }

                    if (input.Change is KeyboardKeyInput or MouseButtonInput)
                    {
                        historicalPosition = positionAt(input.Ticks)?.Position;
                    }
                }

                if (input.Change is KeyboardKeyInput or MouseButtonInput)
                    Statistics?.Button(input.Ticks);
                if (History != null && input.Change is KeyboardKeyInput or MouseButtonInput)
                    measureDispatch(input, state, handler);
                else
                    input.Change.Apply(state, handler);
                if (input.IsMotion)
                {
                    AppliedMotionTicks = input.Ticks;
                    if (UsesEventOrder)
                    {
                        var sample = new CursorSample(state.Mouse.Position, input.Ticks, input.Sequence);
                        remember(sample);
                        if (Has(LatencyMode.IndependentJudgement))
                        {
                            lock (gate)
                            {
                                drainedPosition = sample;
                                judge?.Invalidate();
                            }
                        }
                    }
                }
            }
            finally
            {
                judge?.Finish(input.Sequence);
                eventTime = previousTime;
                historicalPosition = previousPosition;
                dispatch = last;
                dispatchOwner = previous;
            }
        }

        private void measureDispatch(CapturedInput input, InputState state, IInputStateChangeHandler handler)
        {
            var previous = History!.Current;
            History.Current = new TimingHistory.Button { Captured = input.Ticks, Dispatched = Stopwatch.GetTimestamp() };
            try
            {
                input.Change.Apply(state, handler);
            }
            finally
            {
                if (!closed)
                    History.Complete(History.Current);
                History.Current = previous;
            }
        }

        public void RecordHit()
        {
            if (History != null && dispatchOwner == this && History.Current.Judged == 0)
                History.Current.Judged = Stopwatch.GetTimestamp();
        }

        public void RecordScore()
        {
            if (History != null && dispatchOwner == this && History.Current.Scored == 0)
                History.Current.Scored = Stopwatch.GetTimestamp();
        }

        internal static void RecordSampleRequest()
        {
            if (dispatchOwner?.History is { } history && history.Current.Captured > 0 && history.Current.Sound == 0 && SampleTiming.Target == 0)
                history.Current.Sound = history.Request(Stopwatch.GetTimestamp());
        }
    }
}
