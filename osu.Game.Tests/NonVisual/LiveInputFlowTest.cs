// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using NUnit.Framework;
using osu.Framework.Input.Events;
using osu.Framework.Input.StateChanges;
using osu.Framework.Input.StateChanges.Events;
using osu.Framework.Input.States;
using osu.Framework.Latency;
using osu.Game.Rulesets.Mania;
using osu.Game.Rulesets.Mania.Replays;
using osu.Game.Rulesets.Mania.UI;
using osu.Game.Rulesets.Osu;
using osu.Game.Rulesets.Osu.Objects.Drawables;
using osu.Game.Rulesets.Osu.Replays;
using osu.Game.Rulesets.Osu.Scoring;
using osu.Game.Rulesets.Osu.UI;
using osu.Game.Rulesets.Replays;
using osu.Game.Rulesets.Scoring;
using osu.Game.Rulesets.UI;
using osu.Game.Scoring;
using osuTK;
using Key = osuTK.Input.Key;

namespace osu.Game.Tests.NonVisual
{
    // No game host, graphics context or physical input device.
    [TestFixture]
    public sealed partial class LiveInputFlowTest
    {
        private static readonly Vector2 centre = new Vector2(250, 200);
        private static readonly Vector2 outside = new Vector2(100, 200);
        private static long tick(double ms) => Stopwatch.Frequency + (long)Math.Round(ms * Stopwatch.Frequency / 1000);

        private sealed partial class Recorder() : OsuReplayRecorder(new Score())
        {
            public bool Backfill(List<ReplayFrame> frames, OsuReplayFrame action) => InsertEarlierAction(frames, action);

            public OsuReplayFrame Sample(Vector2 position, bool held) =>
                (OsuReplayFrame)HandleFrame(position, held ? [OsuAction.LeftButton] : [], null!);
        }

        private sealed partial class ManiaRecorder() : ManiaReplayRecorder(new Score())
        {
            public ReplayFrame Sample() => HandleFrame(Vector2.Zero, [ManiaAction.Key1], null!);
        }

        private sealed class Bridge(Recorder recorder, DrawableHitCircle.HitReceptor circle) : IInputStateChangeHandler
        {
            public readonly List<OsuReplayFrame> Replay = new List<OsuReplayFrame>();

            public void HandleInputStateChange(InputStateChangeEvent e)
            {
                if (e is MousePositionChangeEvent)
                    circle.IsHovered = circle.ReceivePositionalInputAt(e.State.Mouse.Position);
                if (e is not ButtonStateChangeEvent<Key> button)
                    return;

                if (button.Kind == ButtonStateChangeKind.Pressed)
                {
                    var press = new KeyBindingPressEvent<OsuAction>(button.State, OsuAction.LeftButton);
                    circle.OnPressed(press);
                    Replay.Add(recorder.Sample(GameplayTimeline.HistoricalPosition ?? press.ScreenSpaceMousePosition, true));
                }
                else
                {
                    var release = new KeyBindingReleaseEvent<OsuAction>(button.State, OsuAction.LeftButton);
                    circle.OnReleased(release);
                    Replay.Add(recorder.Sample(release.ScreenSpaceMousePosition, false));
                }
            }
        }

        [TestCase(0.5, false)]
        [TestCase(1.5, true)]
        [TestCase(2.5, false)]
        public void RapidFlickHasTheSameResultWithAndWithoutAStall(double pressMs, bool expected)
        {
            foreach (bool delayed in new[] { false, true })
            {
                var play = new GameplayTimeline(LatencyMode.All, outside, new Vector2(640, 480));
                play.Clock.Anchor(tick(0), 1000, 1.5);
                using var clock = new FrameStabilityContainer { LiveTimeline = play };
                var results = new List<HitResult>();
                var windows = new OsuHitWindows();
                windows.SetDifficulty(8);
                using var circle = new DrawableHitCircle.HitReceptor
                {
                    Position = centre,
                    CanBeHit = () => results.Count == 0,
                    Hit = () => results.Add(windows.ResultFor(clock.CurrentTime - 1002.25))
                };
                var state = new InputState(new MouseState { Position = outside });
                using var recorder = new Recorder { Clock = clock };
                var bridge = new Bridge(recorder, circle);
                var packets = new (double At, IInput Input)[]
                {
                    (1, new MousePositionAbsoluteInput { Position = centre }),
                    (pressMs, new KeyboardKeyInput(Key.Z, true)),
                    (2, new MousePositionAbsoluteInput { Position = outside }),
                    (pressMs + 3, new KeyboardKeyInput(Key.Z, false))
                };
                Array.Sort(packets, (a, b) => a.At.CompareTo(b.At));
                foreach (var packet in packets)
                {
                    play.Enqueue(packet.Input, packet.Input is KeyboardKeyInput ? InputOrigin.Keyboard : InputOrigin.Pen, tick(packet.At));
                    if (!delayed) deliver();
                }

                if (delayed)
                    play.Clock.Anchor(tick(15), 1022.5, 1.5);
                deliver();
                Assert.That(results.Count, Is.EqualTo(expected ? 1 : 0));
                if (expected) Assert.That(results[0], Is.EqualTo(HitResult.Great));
                Assert.That(bridge.Replay.Count, Is.EqualTo(2));
                Assert.That(bridge.Replay[0].Position, Is.EqualTo(expected ? centre : outside));
                Assert.That(bridge.Replay[0].Time, Is.EqualTo(1000 + pressMs * 1.5).Within(.001));
                Assert.That(bridge.Replay[0].Actions, Is.EqualTo(new[] { OsuAction.LeftButton }));
                Assert.That(bridge.Replay[1].Actions, Is.Empty);
                Assert.That(bridge.Replay[1].Time - bridge.Replay[0].Time, Is.EqualTo(4.5).Within(.001));
                Assert.That(play.Latest.Position, Is.EqualTo(outside));
                Assert.That(clock.CurrentTime, Is.Zero);

                void deliver()
                {
                    foreach (var packet in play.Drain())
                        play.Apply(packet, state, bridge);
                }
            }
        }

        [TestCase(1.5, true)]
        [TestCase(.5, false)]
        public void NoMotionWaitEvenIfButtonArrivesNextUpdate(double press, bool expected)
        {
            var play = new GameplayTimeline(LatencyMode.All, outside, new Vector2(640, 480));
            play.Clock.Anchor(tick(0), 1000, 1);
            using var clock = new FrameStabilityContainer { LiveTimeline = play };
            bool hit = false;
            using var circle = new DrawableHitCircle.HitReceptor { Position = centre, CanBeHit = () => true, Hit = () => hit = true };
            var state = new InputState(new MouseState { Position = outside });
            using var recorder = new Recorder { Clock = clock };
            var bridge = new Bridge(recorder, circle);
            play.Enqueue(new MousePositionAbsoluteInput { Position = centre }, InputOrigin.Pen, tick(1));
            play.Enqueue(new MousePositionAbsoluteInput { Position = outside }, InputOrigin.Pen, tick(2));
            foreach (var e in play.Drain()) play.Apply(e, state, bridge);
            Assert.That(play.AppliedMotionTicks, Is.EqualTo(tick(2)));
            Assert.That(circle.IsHovered, Is.False);

            play.Enqueue(new KeyboardKeyInput(Key.Z, true), InputOrigin.Keyboard, tick(press));
            foreach (var e in play.Drain()) play.Apply(e, state, bridge);
            Assert.That(hit, Is.EqualTo(expected));
            Assert.That(bridge.Replay[0].Position, Is.EqualTo(expected ? centre : outside));
            Assert.That(state.Mouse.Position, Is.EqualTo(outside));
            Assert.That(play.Latest.Position, Is.EqualTo(outside));

            var frames = new List<ReplayFrame> { new OsuReplayFrame(1000, outside), new OsuReplayFrame(1002, outside) };
            Assert.That(recorder.Backfill(frames, bridge.Replay[0]), Is.True);
            Assert.That(frames[1].Time, Is.EqualTo(1000 + press).Within(.001));
            Assert.That(((OsuReplayFrame)frames[2]).Actions, Contains.Item(OsuAction.LeftButton));
        }

        private sealed class ManiaBridge(ManiaRecorder recorder) : IInputStateChangeHandler
        {
            public List<ReplayFrame> Frames { get; } = [];

            public void HandleInputStateChange(InputStateChangeEvent e) => Frames.Add(recorder.Sample());
        }

        [TestCase(1, 3)]
        [TestCase(1.5, 4.5)]
        public void ManiaRollKeepsRealSpacingInOneUpdate(double rate, double expected)
        {
            var play = new GameplayTimeline(LatencyMode.All, outside, new Vector2(640, 480));
            play.Clock.Anchor(tick(0), 10, rate);
            using var clock = new FrameStabilityContainer { LiveTimeline = play };
            using var recorder = new ManiaRecorder { Clock = clock };
            var state = new InputState();
            var bridge = new ManiaBridge(recorder);
            play.Enqueue(new KeyboardKeyInput(Key.D, true), InputOrigin.Keyboard, tick(2));
            play.Enqueue(new KeyboardKeyInput(Key.F, true), InputOrigin.Keyboard, tick(5));
            play.Clock.Anchor(tick(15), 10 + rate * 15, rate);
            foreach (var packet in play.Drain()) play.Apply(packet, state, bridge);
            Assert.That(bridge.Frames.Count, Is.EqualTo(2));
            Assert.That(bridge.Frames[0], Is.TypeOf<ManiaReplayFrame>());
            Assert.That(bridge.Frames[1].Time - bridge.Frames[0].Time, Is.EqualTo(expected).Within(.001));
        }
    }
}
