// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using System.Collections.Generic;
using NUnit.Framework;
using osu.Framework.Graphics;
using osu.Framework.Input;
using osu.Framework.Input.Events;
using osu.Framework.Input.StateChanges;
using osu.Framework.Input.StateChanges.Events;
using osu.Framework.Input.States;
using osu.Framework.Lists;
using osuTK;

namespace osu.Framework.Tests.Latency
{
    [TestFixture]
    public partial class MousePositionDispatchTest
    {
        [Test]
        public void DirectDispatchKeepsEachMoveAndPreviousPosition()
        {
            using var manager = new DirectManager();
            var state = manager.CurrentState;
            var absolute = new MousePositionAbsoluteInput { Position = new Vector2(10, 20) };
            var relative = new MousePositionRelativeInput { Delta = new Vector2(3, -2) };

            relative.Apply(state, manager); // No valid position yet.
            absolute.Apply(state, manager);
            absolute.Apply(state, manager);
            relative.Apply(state, manager);
            absolute.Apply(state, manager);

            Assert.That(manager.Moves, Has.Count.EqualTo(3));
            Assert.That(manager.Moves[0], Is.Not.SameAs(manager.Moves[1]));
            Assert.That(manager.Moves[0].ScreenSpaceLastMousePosition, Is.EqualTo(absolute.Position));
            Assert.That(manager.Moves[1].ScreenSpaceLastMousePosition, Is.EqualTo(absolute.Position));
            Assert.That(manager.Moves[2].ScreenSpaceLastMousePosition, Is.EqualTo(absolute.Position + relative.Delta));
            Assert.That(state.Mouse.Position, Is.EqualTo(absolute.Position));
            Assert.That(state.Mouse.LastSource, Is.SameAs(absolute));
        }

        [Test]
        public void DerivedManagerCanRetainBothVirtualCallbacks()
        {
            using var manager = new DerivedManager();
            var absolute = new MousePositionAbsoluteInput { Position = Vector2.One };
            var relative = new MousePositionRelativeInput { Delta = Vector2.One };
            absolute.Apply(manager.CurrentState, manager);
            relative.Apply(manager.CurrentState, manager);
            relative.Apply(manager.CurrentState, manager);

            Assert.That(manager.Changes, Has.Count.EqualTo(3));
            Assert.That(manager.Positions, Is.EqualTo(manager.Changes));
            Assert.That(manager.Positions[0].Input, Is.SameAs(absolute));
            Assert.That(manager.Positions[1].Input, Is.SameAs(relative));
            Assert.That(manager.Positions[1].LastPosition, Is.EqualTo(Vector2.One));
            Assert.That(manager.Positions[2].LastPosition, Is.EqualTo(Vector2.One * 2));
            Assert.That(manager.Moves, Has.Count.EqualTo(3));
        }

        [Test]
        public void ExternalHandlerReceivesDistinctChangesWithOriginalInput()
        {
            var handler = new Observer();
            var state = new InputState();
            var absolute = new MousePositionAbsoluteInput { Position = new Vector2(20, 30) };
            var relative = new MousePositionRelativeInput { Delta = Vector2.One };
            ((IHasCaptureTimestamp)absolute).Ticks = 123;
            absolute.Apply(state, handler);
            relative.Apply(state, handler);

            Assert.That(handler.Changes, Has.Count.EqualTo(2));
            Assert.That(handler.Changes[0].State, Is.SameAs(state));
            Assert.That(handler.Changes[0].Input, Is.SameAs(absolute));
            Assert.That(((IHasCaptureTimestamp)handler.Changes[0].Input).Ticks, Is.EqualTo(123));
            Assert.That(handler.Changes[1].Input, Is.SameAs(relative));
            Assert.That(handler.Changes[1].LastPosition, Is.EqualTo(absolute.Position));
        }

        private sealed class Observer : IInputStateChangeHandler
        {
            public readonly List<MousePositionChangeEvent> Changes = [];

            public void HandleInputStateChange(InputStateChangeEvent inputStateChange)
                => Changes.Add((MousePositionChangeEvent)inputStateChange);
        }

        [Test]
        public void DirectDispatchAllocatesOnlyTheExposedMove()
        {
            using var manager = new DirectManager();
            var state = manager.CurrentState;
            var absolute = new MousePositionAbsoluteInput();
            var relative = new MousePositionRelativeInput { Delta = Vector2.One };
            absolute.Apply(state, manager);
            relative.Apply(state, manager);
            manager.Moves.Clear();

            const int count = 1000;
            manager.Moves.Capacity = count;
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < count; i++)
                manager.Moves.Add(new MouseMoveEvent(state, state.Mouse.Position));
            long expected = GC.GetAllocatedBytesForCurrentThread() - before;

            manager.Moves.Clear();
            before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < count / 2; i++)
            {
                absolute.Apply(state, manager);
                relative.Apply(state, manager);
            }
            long actual = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.That(manager.Moves, Has.Count.EqualTo(count));
            Assert.That(actual, Is.EqualTo(expected));
        }

        private partial class DirectManager : CustomInputManager
        {
            public readonly List<MouseMoveEvent> Moves = [];

            public DirectManager() => EnableDirectMousePositionHandling<DirectManager>();

            protected override bool PropagateBlockableEvent(SlimReadOnlyListWrapper<Drawable> drawables, UIEvent e)
            {
                Moves.Add((MouseMoveEvent)e);
                return false;
            }
        }

        private partial class DerivedManager : DirectManager
        {
            public readonly List<InputStateChangeEvent> Changes = [];
            public readonly List<MousePositionChangeEvent> Positions = [];

            public override void HandleInputStateChange(InputStateChangeEvent inputStateChange)
            {
                Changes.Add(inputStateChange);
                base.HandleInputStateChange(inputStateChange);
            }

            protected override void HandleMousePositionChange(MousePositionChangeEvent e)
            {
                Positions.Add(e);
                base.HandleMousePositionChange(e);
            }
        }
    }
}
