// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using osu.Framework.Input.StateChanges;
using osu.Framework.Input.StateChanges.Events;
using osu.Framework.Input.States;
using osu.Framework.Testing;
using osu.Framework.Timing;
using osu.Game.Input.Handlers;
using osu.Game.Replays;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Objects.Drawables;
using osu.Game.Rulesets.Osu;
using osu.Game.Rulesets.Osu.Replays;
using osu.Game.Rulesets.Scoring;
using osu.Game.Rulesets.UI;
using osu.Game.Tests.Visual;
using osu.Game.Tests.Visual.Gameplay;
using osuTK;

namespace osu.Game.Tests.NonVisual
{
    [HeadlessTest]
    [NonParallelizable]
    public partial class GameplayLookupTest : OsuTestScene
    {
        [Test]
        public void AliveOrderTracksMembershipAndStartTime()
        {
            HitObjectContainer container = null!;
            var clock = new ManualClock { CurrentTime = 500 };
            var objects = Enumerable.Range(0, 20).Select(i => new TestObject(new HitObject { StartTime = 2000 - i / 2 * 10 })).ToArray();
            IEnumerable<DrawableHitObject> query = null!;

            AddStep("add tied and out-of-order objects", () =>
            {
                Child = container = new HitObjectContainer { Clock = new FramedClock(clock) };
                query = container.AliveObjects;
                foreach (var item in objects)
                    container.Add(item);
            });
            AddUntilStep("all alive", () => container.AliveEntries.Count == objects.Length);
            AddStep("check order during edits", () =>
            {
                var ordered = container.AliveEntries.Values.OrderBy(d => d.HitObject.StartTime).ToArray();
                Assert.That(query, Is.EqualTo(ordered));
                measure("alive objects", () =>
                {
                    int count = 0;
                    foreach (var _ in container.AliveObjects) count++;
                    return count;
                }, objects.Length);
                using var it = query.GetEnumerator();
                Assert.That(it.MoveNext(), Is.True);
                objects[0].HitObject.StartTime = 1500;
                Assert.That(query.First(), Is.SameAs(objects[0]));
                for (int i = 1; i < ordered.Length; ++i)
                {
                    Assert.That(it.MoveNext(), Is.True);
                    Assert.That(it.Current, Is.SameAs(ordered[i]));
                }

                container.Remove(objects[1]);
                Assert.That(query, Does.Not.Contain(objects[1]));
                clock.CurrentTime = -20000;
            });
            AddUntilStep("rewind removes objects", () => !query.Any());
            AddStep("return to active time", () => clock.CurrentTime = 500);
            AddUntilStep("same entries active again", () => container.AliveEntries.Count == objects.Length - 1);
            AddAssert("ties still follow lifetime order", () => query.SequenceEqual(container.AliveEntries.Values.OrderBy(d => d.HitObject.StartTime)));
        }

        [Test]
        public void KeysoundUsesFirstFutureDescendantInStableOrder()
        {
            AddStep("check nested keysounds", () =>
            {
                using var container = new HitObjectContainer();
                var clock = new ManualClock { CurrentTime = 100 };
                var first = new HitObject { StartTime = 120 };
                var parent = new SampleObject { StartTime = 100, HitWindows = new DefaultHitWindows() };
                parent.HitWindows.SetDifficulty(5);
                parent.Add(new SampleObject { StartTime = 90 }.Add(first));
                parent.Add(new HitObject { StartTime = 120 });
                parent.Add(new HitObject { StartTime = 100 });
                parent.Add(new HitObject { StartTime = 150 });
                container.Add(new HitObjectLifetimeEntry(parent));
                using var source = new TestSceneGameplaySampleTriggerSource.TestGameplaySampleTriggerSource(container) { Clock = new FramedClock(clock) };
                source.Clock.ProcessFrame();
                Assert.That(source.GetMostValidObject(), Is.SameAs(first));
                measure("nested keysound", () => source.GetMostValidObject() == first ? 1 : 0, 1);
                clock.CurrentTime = 120;
                source.Clock.ProcessFrame();
                Assert.That(source.GetMostValidObject(), Is.SameAs(parent.NestedHitObjects[^1]));
                clock.CurrentTime = 150;
                source.Clock.ProcessFrame();
                Assert.That(source.GetMostValidObject(), Is.SameAs(parent));
            });
        }

        [Test]
        public void RepeatedReplayInputsKeepOldEventsAndDeliverTransitions()
        {
            AddStep("interpolate, press, release and rewind", () =>
            {
                var replay = new Replay();
                replay.Frames.Add(new OsuReplayFrame(100, Vector2.One, OsuAction.LeftButton));
                replay.Frames.Add(new OsuReplayFrame(200, Vector2.One * 3));
                using var handler = new OsuFramedReplayInputHandler(replay) { GamefieldToScreenSpace = p => p };
                var state = new RulesetInputManagerInputState<OsuAction>(new InputState());
                var sink = new Sink();
                var inputs = new List<IInput>();

                int collect()
                {
                    inputs.Clear();
                    handler.CollectPendingInputs(inputs);
                    foreach (var input in inputs)
                        input.Apply(state, sink);
                    return inputs.Count;
                }

                handler.SetFrameFromTime(0);
                collect();
                measure("replay lead-in", collect, 2);
                handler.SetFrameFromTime(100);
                collect();
                var held = (ReplayInputHandler.ReplayState<OsuAction>)inputs[1];
                var start = (MousePositionAbsoluteInput)inputs[0];
                handler.SetFrameFromTime(150);
                measure("repeated replay dispatch", collect, 2);
                Assert.That(state.Mouse.Position, Is.EqualTo(Vector2.One * 2));
                handler.SetFrameFromTime(200);
                collect();
                handler.SetFrameFromTime(150);
                collect();
                Assert.That(start.Position, Is.EqualTo(Vector2.One));
                Assert.That(held.PressedActions, Is.EqualTo(new[] { OsuAction.LeftButton }));
                Assert.That(sink.Presses, Is.EqualTo(2));
                Assert.That(sink.Releases, Is.EqualTo(1));
                Assert.That(sink.Events, Is.EqualTo(2006));
            });
        }

        private static void measure(string name, Func<int> sample, int expected)
        {
            Assert.That(sample(), Is.EqualTo(expected));
            int total = 0;
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; ++i)
                total += sample();
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.That(total, Is.EqualTo(1000 * expected));
            TestContext.Out.WriteLine($"{name}: {bytes / 1000d} B/call");
        }

        private sealed partial class TestObject(HitObject obj) : DrawableHitObject(obj);

        private sealed class SampleObject : HitObject
        {
            public SampleObject Add(HitObject obj)
            {
                AddNested(obj);
                return this;
            }
        }

        private sealed class Sink : IInputStateChangeHandler
        {
            public int Presses, Releases, Events;

            public void HandleInputStateChange(InputStateChangeEvent change)
            {
                if (change is not ReplayInputHandler.ReplayStateChangeEvent<OsuAction> e) return;
                Presses += e.PressedActions.Length;
                Releases += e.ReleasedActions.Length;
                Events++;
            }
        }
    }
}
