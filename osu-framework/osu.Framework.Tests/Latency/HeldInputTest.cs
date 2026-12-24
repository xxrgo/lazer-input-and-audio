// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using System.Collections.Generic;
using NUnit.Framework;
using osu.Framework.Input;
using osu.Framework.Input.StateChanges;
using osu.Framework.Input.StateChanges.Events;
using osu.Framework.Input.States;
using osu.Framework.Latency;
using osuTK.Input;
using JoystickButton = osu.Framework.Input.JoystickButton;

namespace osu.Framework.Tests.Latency
{
    [TestFixture]
    [NonParallelizable]
    public class HeldInputTest : IInputStateChangeHandler
    {
        private LatencyMode previous;
        private readonly List<Type> events = [];

        [SetUp]
        public void SetUp()
        {
            previous = LatencyLab.Mode;
            events.Clear();
        }

        [TearDown]
        public void TearDown()
        {
            LatencyLab.EndPlay(LatencyLab.Current);
            LatencyLab.Configure(previous);
        }

        void IInputStateChangeHandler.HandleInputStateChange(InputStateChangeEvent input) => events.Add(input.GetType());

        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void HoldingDoesNotBuildChangeLists(bool withPointer, bool intercepted)
        {
            var local = new InputState();
            var parent = new InputState();
            foreach (var state in new[] { local, parent })
            {
                state.Keyboard.Keys.Add(Key.D);
                state.Keyboard.Keys.Add(Key.F);
                if (withPointer)
                    state.Mouse.Buttons.Add(MouseButton.Left);
            }

            // The parent can have additional keys which never reached gameplay.
            if (intercepted)
                parent.Keyboard.Keys.Add(Key.ShiftLeft);

            long measure(LatencyMode mode)
            {
                LatencyLab.Configure(mode);
                var play = LatencyLab.BeginPlay();
                PassThroughInputManager.SyncReleasedInputs(parent, local, this);
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 1000; i++)
                    PassThroughInputManager.SyncReleasedInputs(parent, local, this);
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                LatencyLab.EndPlay(play);
                return allocated;
            }

            long baseline = measure(LatencyMode.Stock);
            long reduced = measure(LatencyMode.ReduceGameplayWork);
            TestContext.WriteLine($"Release sync per 1000 updates, {baseline} bytes before and {reduced} after.");
            Assert.That(events, Is.Empty);
            Assert.That(local.Keyboard.Keys.IsPressed(Key.ShiftLeft), Is.False);
            Assert.That(reduced, Is.Zero);
        }

        [Test]
        public void ReconciliationKeepsReleaseOrderAndNeverInventsPresses()
        {
            var parent = new InputState();
            parent.Keyboard.Keys.Add(Key.D);
            parent.Keyboard.Keys.Add(Key.K);

            static InputState held()
            {
                var state = new InputState();
                state.Keyboard.Keys.Add(Key.D);
                state.Keyboard.Keys.Add(Key.F);
                state.Mouse.Buttons.Add(MouseButton.Left);
                state.Touch.ActiveSources.Add(TouchSource.Touch1);
                state.Joystick.Buttons.Add(JoystickButton.Button1);
                state.Midi.Keys.Add(MidiKey.A0);
                state.Tablet.PenButtons.Add(TabletPenButton.Primary);
                state.Tablet.AuxiliaryButtons.Add(TabletAuxiliaryButton.Button1);

                return state;
            }

            var state = held();
            var before = held();
            PassThroughInputManager.SyncReleasedInputs(parent, before, this);
            var expected = events.ToArray();
            Assert.That(expected, Has.Length.EqualTo(7));
            events.Clear();
            LatencyLab.Configure(LatencyMode.ReduceGameplayWork);
            LatencyLab.BeginPlay();
            PassThroughInputManager.SyncReleasedInputs(parent, state, this);
            PassThroughInputManager.SyncReleasedInputs(parent, state, this);
            Assert.That(events, Is.EqualTo(expected));
            Assert.That(state.Keyboard.Keys, Is.EquivalentTo(new[] { Key.D }));
            PassThroughInputManager.SyncReleasedInputs(null, state, this);
            Assert.That(state.Keyboard.Keys.HasAnyButtonPressed, Is.False);

            // Any single missing release must wake reconciliation by itself.
            foreach (var release in new Action<InputState>[]
                     {
                         s => s.Keyboard.Keys.SetPressed(Key.F, false),
                         s => s.Mouse.Buttons.SetPressed(MouseButton.Left, false),
                         s => s.Touch.ActiveSources.SetPressed(TouchSource.Touch1, false),
                         s => s.Joystick.Buttons.SetPressed(JoystickButton.Button1, false),
                         s => s.Midi.Keys.SetPressed(MidiKey.A0, false),
                         s => s.Tablet.PenButtons.SetPressed(TabletPenButton.Primary, false),
                         s => s.Tablet.AuxiliaryButtons.SetPressed(TabletAuxiliaryButton.Button1, false)
                     })
            {
                events.Clear();
                parent = held();
                release(parent);
                PassThroughInputManager.SyncReleasedInputs(parent, held(), this);
                Assert.That(events, Has.Count.EqualTo(1));
            }
        }
    }
}
