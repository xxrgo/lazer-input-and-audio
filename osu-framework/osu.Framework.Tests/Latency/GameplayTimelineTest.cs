// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using System.Diagnostics;
using NUnit.Framework;
using osu.Framework.Input.StateChanges;
using osu.Framework.Input.StateChanges.Events;
using osu.Framework.Input.States;
using osu.Framework.Latency;
using osuTK;
using Key = osuTK.Input.Key;

namespace osu.Framework.Tests.Latency
{
    [TestFixture]
    public class GameplayTimelineTest
    {
        private static readonly Vector2 outside = new Vector2(20, 50);
        private static readonly Vector2 centre = new Vector2(50, 50);

        private static GameplayTimeline create(LatencyMode mode = LatencyMode.All) => new GameplayTimeline(mode, outside, new Vector2(100));

        private static void move(GameplayTimeline play, Vector2 point, long at, InputOrigin origin = InputOrigin.Pen) =>
            play.Enqueue(new MousePositionAbsoluteInput { Position = point }, origin, at);

        private static void tap(GameplayTimeline play, long at, bool down = true) =>
            play.Enqueue(new KeyboardKeyInput(Key.Z, down), InputOrigin.Keyboard, at);

        [TestCase(9, false)]
        [TestCase(10, true)]
        [TestCase(11, true)]
        [TestCase(12, false)]
        public void FlickFitsInOneFrame(long keyTime, bool expected)
        {
            var play = create();
            tap(play, keyTime);
            move(play, centre, 10);
            move(play, outside, 12);
            Vector2 cursor = outside;
            int presses = 0;

            foreach (var sample in play.Drain())
            {
                if (sample.Change is MousePositionAbsoluteInput position)
                    cursor = position.Position;
                if (sample.Change is KeyboardKeyInput)
                {
                    Assert.That(cursor == centre, Is.EqualTo(expected));
                    presses++;
                }
            }

            Assert.That(presses, Is.EqualTo(1));
            Assert.That(play.Latest.Position, Is.EqualTo(outside));
            Assert.That(play.Latest.Ticks, Is.EqualTo(12));
        }

        [Test]
        public void RenderingCanReadAheadWithoutConsumingFutureMotion()
        {
            var play = create();
            move(play, centre, 10);
            tap(play, 11);
            var pending = play.Drain();

            move(play, outside, 15);
            Assert.That(play.Latest.Position, Is.EqualTo(outside));
            Assert.That(play.Latest.Ticks, Is.EqualTo(15));
            Assert.That(pending.Count, Is.EqualTo(2));
            Assert.That(((MousePositionAbsoluteInput)pending[0].Change).Position, Is.EqualTo(centre));
            Assert.That(pending[1].Ticks, Is.EqualTo(11));
            Assert.That(play.Drain().Count, Is.EqualTo(1));
            Assert.That(play.Drain(), Is.Empty);
        }

        [Test]
        public void OlderPositionCanCompleteATapWithoutPullingBackTheVisual()
        {
            var play = create();
            move(play, outside, 12);
            tap(play, 11);
            move(play, centre, 10);
            Assert.That(play.Latest.Ticks, Is.EqualTo(12));
            Assert.That(play.Latest.Position, Is.EqualTo(outside));
            var ordered = play.Drain();
            Assert.That(ordered[0].Ticks, Is.EqualTo(10));
            Assert.That(ordered[1].Ticks, Is.EqualTo(11));
            Assert.That(ordered[2].Ticks, Is.EqualTo(12));
        }

        [Test]
        public void TabletOwnsMotionUntilDebounceExpires()
        {
            var play = create();
            move(play, centre, 10, InputOrigin.Tablet);
            move(play, outside, 11, InputOrigin.Mouse);
            Assert.That(play.Latest.Position, Is.EqualTo(centre));
            play.Enqueue(new MousePositionRelativeInput { Delta = new Vector2(75, -4) }, InputOrigin.Mouse, Stopwatch.Frequency);
            Assert.That(play.Latest.Position, Is.EqualTo(new Vector2(99, 46)));
            Assert.That(play.Drain().Count, Is.EqualTo(2));
        }

        [Test]
        public void PreserveSequenceWithinTimestamp()
        {
            var play = create();
            tap(play, 100, true);
            tap(play, 100, false);
            move(play, centre, 100);
            var events = play.Drain();
            Assert.That(events[0].Change, Is.InstanceOf<MousePositionAbsoluteInput>());
            Assert.That(events[1].Sequence, Is.LessThan(events[2].Sequence));
        }

        [Test]
        public void OrderingCanBeComparedWithHandlerOrder()
        {
            var play = create(LatencyMode.LateCursor);
            move(play, centre, 10);
            tap(play, 11);
            Assert.That(play.Drain()[0].Change, Is.InstanceOf<KeyboardKeyInput>());
        }

        [TestCase(1d, 3d)]
        [TestCase(1.5d, 4.5d)]
        public void InputTimesStayDistinctAcrossAStall(double rate, double gap)
        {
            var clock = new InputTimeMap();
            long t = Stopwatch.Frequency;
            clock.Anchor(t, 1500, rate);
            clock.Anchor(t + t / 100, 1500 + 10 * rate, rate);
            Assert.That(clock.At(t + t * 4 / 1000) - clock.At(t + t / 1000), Is.EqualTo(gap).Within(0.001));
        }

        [Test]
        public void OldEventsKeepTheirClockSegment()
        {
            var clock = new InputTimeMap();
            long t = Stopwatch.Frequency;
            clock.Anchor(t, -50, 1);
            clock.Anchor(2 * t, 950, 1.5);
            clock.Anchor(3 * t, 2450, 0);
            clock.Anchor(4 * t, 8000, 1);
            Assert.That(clock.At(t + t / 2), Is.EqualTo(450).Within(0.001));
            Assert.That(clock.At(2 * t + t / 2), Is.EqualTo(1700).Within(0.001));
            Assert.That(clock.At(3 * t + t / 2), Is.EqualTo(2450).Within(0.001));
            Assert.That(clock.At(4 * t), Is.EqualTo(8000));
        }

        [TestCase(false, false)]
        [TestCase(true, true)]
        public void DispatchReadsStateAtPressAndDrawReadsFuture(bool ordered, bool shouldHit)
        {
            var play = create(ordered ? LatencyMode.All : LatencyMode.LateCursor);
            var state = new InputState(new MouseState { IsPositionValid = true, Position = outside });
            var receiver = new Observer(play);
            long t = Stopwatch.GetTimestamp();
            long ms = Stopwatch.Frequency / 1000;
            play.Clock.Anchor(t, 2000, 1.5);
            move(play, centre, t + 2 * ms);
            tap(play, t + 3 * ms);
            move(play, outside, t + 4 * ms);
            tap(play, t + 7 * ms, false);
            foreach (var e in play.Drain())
                play.Apply(e, state, receiver);

            Assert.That(receiver.OnTarget, Is.EqualTo(shouldHit));
            Assert.That(receiver.SeenAtPress, Is.EqualTo(outside));
            Assert.That(receiver.PressTime, Is.EqualTo(2004.5).Within(0.002));
            Assert.That(receiver.ReleaseTime, Is.EqualTo(2010.5).Within(0.002));
            Assert.That(play.EventTicks, Is.Zero);
            Assert.That(state.Mouse.Position, Is.EqualTo(outside));
            Assert.That(state.Keyboard.Keys.HasAnyButtonPressed, Is.False);
        }

        [Test]
        public void ClosedTimelineCannotReceiveLatePackets()
        {
            var play = create();
            move(play, centre, 22);
            play.Close();
            Assert.That(play.Enqueue(new KeyboardKeyInput(Key.X, true), InputOrigin.Keyboard, 30), Is.False);
            Assert.That(play.IsLive, Is.False);
            Assert.That(play.Drain(), Is.Empty);
        }

        [Test]
        [NonParallelizable]
        public void OnlyButtonEdgesWakeGameplay()
        {
            var play = create(LatencyMode.EventOrder | LatencyMode.WakeOnInput);
            GameplayTimeline.InputReady.Reset();
            for (int i = 1; i <= 8000; i++)
                move(play, i % 2 == 0 ? outside : centre, i);
            Assert.That(GameplayTimeline.InputReady.WaitOne(0), Is.False);
            tap(play, 8001);
            Assert.That(GameplayTimeline.InputReady.WaitOne(0), Is.True);
            Assert.That(play.Drain()[^1].Change, Is.TypeOf<KeyboardKeyInput>());
            tap(play, 8002, false);
            Assert.That(GameplayTimeline.InputReady.WaitOne(0), Is.True);
            play.Enqueue(new MouseButtonInput(osuTK.Input.MouseButton.Left, true), InputOrigin.Mouse, 8003);
            Assert.That(GameplayTimeline.InputReady.WaitOne(0), Is.True);
            tap(create(LatencyMode.EventOrder), 8004);
            Assert.That(GameplayTimeline.InputReady.WaitOne(0), Is.False);
        }

        [Test]
        public void DisplayOnlyUsesOriginalQueue()
        {
            var display = create(LatencyMode.LateCursor);
            Assert.That(display.UsesMergedQueue, Is.False);
            bool consumed = display.Enqueue(new MousePositionAbsoluteInput { Position = centre }, InputOrigin.Pen, 35, observeOnly: true);
            Assert.That(consumed, Is.False);
            Assert.That(display.Latest.Position, Is.EqualTo(centre));
            Assert.That(display.Drain(), Is.Empty);
        }

        [Test]
        public void CaptureHandoffDoesNotLeaveHeldInputs()
        {
            var play = create();
            var state = new InputState();
            var observer = new Observer(play);
            state.Keyboard.Keys.SetPressed(Key.X, true);
            state.Mouse.Buttons.SetPressed(osuTK.Input.MouseButton.Left, true);
            GameplayTimeline.ReleaseForHandoff(state, observer);
            Assert.That(state.Keyboard.Keys.HasAnyButtonPressed, Is.False);
            Assert.That(state.Mouse.Buttons.HasAnyButtonPressed, Is.False);
            Assert.That(play.EventTicks, Is.Zero);
        }

        [Test]
        public void DrawingModeCannotAffectGameplayOrderOrExpiry()
        {
            var late = create(LatencyMode.All);
            var regular = create(LatencyMode.All & ~LatencyMode.LateCursor);
            long start = Stopwatch.Frequency;
            long ms = Stopwatch.Frequency / 1000;
            foreach (var mode in new[] { late, regular })
            {
                move(mode, centre, start);
                tap(mode, start + ms);
                move(mode, outside, start + 2 * ms);
            }

            var updated = regular.Drain();
            var drawn = late.Drain();
            Assert.That(updated.Count, Is.EqualTo(3));
            Assert.That(drawn.Count, Is.EqualTo(updated.Count));
            for (int n = 0; n < updated.Count; n++)
            {
                Assert.That(updated[n].Ticks, Is.EqualTo(drawn[n].Ticks));
                Assert.That(updated[n].Change.GetType(), Is.EqualTo(drawn[n].Change.GetType()));
            }
            Assert.That(regular.Latest, Is.EqualTo(late.Latest));
        }

        [Test]
        public void NextUpdateCanReceiveAnEarlierKeyWithoutMakingTheCursorWait()
        {
            long t = Stopwatch.Frequency;
            long ms = t / 1000;
            var play = create();
            move(play, centre, t);
            move(play, outside, t + 2 * ms);
            var state = new InputState(new MouseState { Position = outside });
            var receiver = new Observer(play);
            var immediate = play.Drain();
            Assert.That(immediate.Count, Is.EqualTo(2));
            foreach (var sample in immediate)
                play.Apply(sample, state, receiver);
            Assert.That(play.Latest.Position, Is.EqualTo(outside));

            tap(play, t + ms);
            var batch = play.Drain();
            Assert.That(batch.Count, Is.EqualTo(1));
            play.Apply(batch[0], state, receiver);
            Assert.That(receiver.OnTarget, Is.True);
            Assert.That(state.Mouse.Position, Is.EqualTo(outside));
            Assert.That(GameplayTimeline.HistoricalPosition, Is.Null);
            Assert.That(play.Drain(), Is.Empty);
        }

        private sealed class Observer(GameplayTimeline play) : IInputStateChangeHandler
        {
            public bool OnTarget;
            public Vector2 SeenAtPress;
            public double PressTime;
            public double ReleaseTime;

            public void HandleInputStateChange(InputStateChangeEvent input)
            {
                if (input is not ButtonStateChangeEvent<Key> key)
                    return;

                if (key.Kind == ButtonStateChangeKind.Pressed)
                {
                    OnTarget = (GameplayTimeline.HistoricalPosition ?? input.State.Mouse.Position) == centre;
                    SeenAtPress = play.Latest.Position;
                    PressTime = play.Clock.At(play.EventTicks);
                }
                else
                    ReleaseTime = play.Clock.At(play.EventTicks);
            }
        }
    }
}
