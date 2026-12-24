// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using NUnit.Framework;
using osu.Framework.Input.Bindings;
using osu.Framework.Input.StateChanges;
using osu.Framework.Input.StateChanges.Events;
using osu.Framework.Input.States;
using osu.Framework.Latency;
using osuTK;
using osuTK.Input;

namespace osu.Framework.Tests.Latency
{
    [TestFixture]
    public class JudgementWorkerTest
    {
        private static long tick(int ms) => Stopwatch.Frequency + ms * Stopwatch.Frequency / 1000;

        private static GameplayTimeline create()
        {
            var play = new GameplayTimeline(LatencyMode.IndependentJudgement, Vector2.Zero, new Vector2(640, 480));
            play.Clock.Anchor(tick(0), 1000, 1.5);
            return play;
        }

        [Test]
        public void JudgementsAreReadyBeforeDispatchAndFollowTimestampOrder()
        {
            var play = create();
            Assert.That(play.UsesMergedQueue, Is.True);
            using var worker = new GameplayTimeline.JudgementWorker<Decision>(play);
            int update = Environment.CurrentManagedThreadId;
            worker.Publish(judge);
            play.Enqueue(new KeyboardKeyInput(Key.Z, true), InputOrigin.Keyboard, tick(2));
            play.Enqueue(new MousePositionAbsoluteInput { Position = new Vector2(50) }, InputOrigin.Pen, tick(2));
            play.Enqueue(new MousePositionRelativeInput { Delta = new Vector2(2) }, InputOrigin.Mouse, tick(3) + Stopwatch.Frequency / 20);
            play.Enqueue(new KeyboardKeyInput(Key.Z, false), InputOrigin.Keyboard, tick(5));

            Assert.That(SpinWait.SpinUntil(() => worker.Ready, 5000), Is.True);
            Assert.That(worker.Current, Is.Null);
            var handler = new Handler(worker);
            var state = new InputState();
            foreach (var e in play.Drain())
                play.Apply(e, state, handler);

            Assert.That(handler.Decisions, Has.Count.EqualTo(2));
            Assert.That(handler.Decisions[0].Thread, Is.Not.EqualTo(update));
            Assert.That(handler.Decisions[0].Button.Key, Is.EqualTo(InputKey.Z));
            Assert.That(handler.Decisions[0].Button.Position, Is.EqualTo(new Vector2(50)));
            Assert.That(handler.Decisions[0].Button.Time, Is.EqualTo(1003).Within(.001));
            Assert.That(handler.Decisions[1].Button.Time, Is.EqualTo(1007.5).Within(.001));
            Assert.That(handler.Decisions[1].Button.Pressed, Is.False);
            Assert.That(state.Mouse.Position, Is.EqualTo(new Vector2(52)));
            Assert.That(worker.Current, Is.Null);
            Assert.That(play.Drain(), Is.Empty);
        }

        [Test]
        public void DispatchNeverWaitsForAStalledWorkerOrReusesItsLateAnswer()
        {
            var play = create();
            using var started = new ManualResetEventSlim();
            using var resume = new ManualResetEventSlim();
            using var worker = new GameplayTimeline.JudgementWorker<Decision>(play);
            worker.Publish((buttons, results) =>
            {
                started.Set();
                resume.Wait(5000);
                judge(buttons, results);
            });
            var handler = new Handler(worker);
            var state = new InputState();
            try
            {
                play.Enqueue(new KeyboardKeyInput(Key.X, true), InputOrigin.Keyboard, tick(1));
                Assert.That(started.Wait(5000), Is.True);
                foreach (var e in play.Drain())
                    play.Apply(e, state, handler);
                Assert.That(handler.Decisions, Is.Empty);
                Assert.That(state.Keyboard.Keys.IsPressed(Key.X), Is.True);
            }
            finally
            {
                resume.Set();
            }

            worker.Publish(judge);
            play.Enqueue(new KeyboardKeyInput(Key.X, false), InputOrigin.Keyboard, tick(3));
            Assert.That(SpinWait.SpinUntil(() => worker.Ready, 5000), Is.True);
            foreach (var e in play.Drain())
                play.Apply(e, state, handler);
            Assert.That(handler.Decisions, Has.Count.EqualTo(1));
            Assert.That(handler.Decisions[0].Button.Pressed, Is.False);
            play.Close();
            Assert.That(play.Enqueue(new KeyboardKeyInput(Key.Z, true), InputOrigin.Keyboard, tick(4)), Is.False);
        }

        [Test]
        public void RejectedActionDiscardsDependentJudgementsOnly()
        {
            var play = create();
            using var worker = new GameplayTimeline.JudgementWorker<Decision>(play);
            worker.Publish(judge);
            var state = new InputState();
            // A repeat is filtered before the binding chain and can't confirm the prediction.
            state.Keyboard.Keys.SetPressed(Key.Z, true);
            var handler = new Handler(worker);
            play.Enqueue(new KeyboardKeyInput(Key.Z, true), InputOrigin.Keyboard, tick(1));
            play.Enqueue(new KeyboardKeyInput(Key.X, true), InputOrigin.Keyboard, tick(2));
            Assert.That(SpinWait.SpinUntil(() => worker.Ready, 5000), Is.True);
            foreach (var e in play.Drain())
                play.Apply(e, state, handler);
            Assert.That(state.Keyboard.Keys.IsPressed(Key.X), Is.True);
            Assert.That(handler.Decisions, Is.Empty);

            play.Enqueue(new KeyboardKeyInput(Key.X, false), InputOrigin.Keyboard, tick(3));
            Assert.That(SpinWait.SpinUntil(() => worker.Ready, 5000), Is.True);
            foreach (var e in play.Drain())
                play.Apply(e, state, handler);
            Assert.That(handler.Decisions, Has.Count.EqualTo(1));
        }

        [Test]
        public void MotionInThePreviousDispatchCanStillChangeTheNextTap()
        {
            var play = create();
            using var worker = new GameplayTimeline.JudgementWorker<Decision>(play);
            worker.Publish(judge);
            var state = new InputState();
            var handler = new Handler(worker);
            play.Enqueue(new MousePositionAbsoluteInput { Position = new Vector2(55) }, InputOrigin.Pen, tick(1));
            var motion = play.Drain()[0];
            play.Enqueue(new KeyboardKeyInput(Key.X, true), InputOrigin.Keyboard, tick(2));
            Assert.That(SpinWait.SpinUntil(() => worker.Ready, 5000), Is.True);
            play.Apply(motion, state, handler);
            Assert.That(SpinWait.SpinUntil(() => worker.Ready, 5000), Is.True);
            foreach (var e in play.Drain())
                play.Apply(e, state, handler);
            Assert.That(handler.Decisions[0].Button.Position, Is.EqualTo(new Vector2(55)));
        }

        [Test]
        public void ClosingBetweenPacketsCannotLeakTheRemainderIntoTheNextPlay()
        {
            var play = create();
            using var worker = new GameplayTimeline.JudgementWorker<Decision>(play);
            worker.Publish(judge);
            var state = new InputState();
            var handler = new Handler(worker);
            play.Enqueue(new KeyboardKeyInput(Key.D, true), InputOrigin.Keyboard, tick(1));
            play.Enqueue(new KeyboardKeyInput(Key.F, true), InputOrigin.Keyboard, tick(2));
            Assert.That(SpinWait.SpinUntil(() => worker.Ready, 5000), Is.True);
            var batch = play.Drain();
            play.Apply(batch[0], state, handler);
            play.Close();
            GameplayTimeline.ReleaseForHandoff(state, handler);
            play.Apply(batch[1], state, handler);
            Assert.That(state.Keyboard.Keys.HasAnyButtonPressed, Is.False);
            Assert.That(handler.Decisions, Has.Count.EqualTo(1));

            var next = create();
            using var second = new GameplayTimeline.JudgementWorker<Decision>(next);
            var after = new Handler(second);
            second.Publish(judge);
            next.Clock.Anchor(tick(0), 300, 0.5);
            next.Enqueue(new KeyboardKeyInput(Key.F, true), InputOrigin.Keyboard, tick(1));
            Assert.That(SpinWait.SpinUntil(() => second.Ready, 5000), Is.True);
            foreach (var e in next.Drain())
                next.Apply(e, state, after);
            Assert.That(after.Decisions[0].Button.Time, Is.EqualTo(300.5).Within(.001));
        }

        private sealed record Decision(GameplayButton Button, int Thread);

        private static void judge(ReadOnlySpan<GameplayButton> buttons, Span<Decision?> results)
        {
            for (int i = 0; i < buttons.Length; i++)
                results[i] = new Decision(buttons[i], Environment.CurrentManagedThreadId);
        }

        private sealed class Handler(GameplayTimeline.JudgementWorker<Decision> worker) : IInputStateChangeHandler
        {
            public readonly List<Decision> Decisions = [];

            public void HandleInputStateChange(InputStateChangeEvent change)
            {
                if (worker.Current is not { } decision) return;
                Decisions.Add(decision);
                worker.Consume();
                Assert.That(worker.Current, Is.Null);
            }
        }
    }
}
