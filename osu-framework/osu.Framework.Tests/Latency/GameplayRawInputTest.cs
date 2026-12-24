// Licensed under the MIT Licence. See LICENCE at the repository root.

using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using NUnit.Framework;
using osu.Framework.Input.StateChanges;
using osu.Framework.Input.StateChanges.Events;
using osu.Framework.Input.States;
using osu.Framework.Latency;
using osu.Framework.Platform.Windows;
using osu.Framework.Platform.Windows.Native;
using osuTK.Input;

namespace osu.Framework.Tests.Latency
{
    [TestFixture]
    public class GameplayRawInputTest
    {
        [Test]
        public void RegistrationCanCompleteAfterTheWindowReturns()
        {
            int checks = 0;
            Assert.That(GameplayRawInput.WaitForRelease(() => ++checks >= 3, () => false), Is.True);
            Assert.That(checks, Is.EqualTo(3));

            checks = 0;
            Assert.That(GameplayRawInput.WaitForRelease(() => ++checks > 99, () => true), Is.False);
            Assert.That(checks, Is.EqualTo(1));
            Assert.That(GameplayRawInput.WaitForRelease(() => false, () => false), Is.False);
        }

        [TestCase(0x2c, 0x59, false, Key.Z)]
        [TestCase(0x2d, 0x58, false, Key.X)]
        [TestCase(0x1d, 0x11, false, Key.ControlLeft)]
        [TestCase(0x1d, 0x11, true, Key.ControlRight)]
        [TestCase(0x1c, 0x0d, true, Key.KeypadEnter)]
        [TestCase(0x1c, 0x0d, false, Key.Enter)]
        [TestCase(0x37, 0x2c, true, Key.PrintScreen)]
        [TestCase(0x2c, 255, false, Key.Unknown)]
        public void PhysicalBindings(int scan, int key, bool extended, Key expected)
        {
            Assert.That(GameplayRawInput.TranslateKey((ushort)scan, (ushort)key, extended, true), Is.EqualTo(expected));
        }

        [Test]
        public void PacketOffsets()
        {
            Assert.That(Marshal.SizeOf<RawInputData>(), Is.EqualTo(Marshal.SizeOf<RawInputHeader>() + 24));
            Assert.That(Marshal.OffsetOf<RawMouse>(nameof(RawMouse.ButtonFlags)).ToInt32(), Is.EqualTo(4));
            Assert.That(Marshal.OffsetOf<RawMouse>(nameof(RawMouse.LastX)).ToInt32(), Is.EqualTo(12));
            Assert.That(Marshal.OffsetOf<RawMouse>(nameof(RawMouse.LastY)).ToInt32(), Is.EqualTo(16));
            Assert.That(Marshal.OffsetOf<RawKeyboard>(nameof(RawKeyboard.VirtualKey)).ToInt32(), Is.EqualTo(6));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void TwoEdgesInOnePacketReturnToTheOriginalState(bool held)
        {
            var play = new GameplayTimeline(LatencyMode.EventOrder, default, osuTK.Vector2.One);
            var state = new InputState();
            state.Mouse.Buttons.SetPressed(MouseButton.Left, held);
            var recorder = new ButtonRecorder();

            GameplayRawInput.EnqueueButtons(play, RawMouseButtons.LeftDown | RawMouseButtons.LeftUp, 123);
            foreach (var change in play.Drain())
                play.Apply(change, state, recorder);

            Assert.That(recorder.States, Is.EqualTo(new[] { !held, held }));
        }

        private sealed class ButtonRecorder : IInputStateChangeHandler
        {
            public readonly List<bool> States = [];

            public void HandleInputStateChange(InputStateChangeEvent e) => States.Add(e.State.Mouse.Buttons.IsPressed(MouseButton.Left));
        }

        [Test]
        public void PrimaryAndVirtualDesktop()
        {
            var primary = GameplayRawInput.MapAbsolute(16384, 16384, new Rectangle(0, 0, 1920, 1080), new Point(-100, -50), 1);
            Assert.That(primary.X, Is.EqualTo(16384.0 * 1920 / 65535 - 100).Within(.001));
            Assert.That(primary.Y, Is.EqualTo(16384.0 * 1080 / 65535 - 50).Within(.001));
            var multi = GameplayRawInput.MapAbsolute(32768, 65535, new Rectangle(-1920, 0, 3840, 1080), new Point(-100, -50), 1);
            Assert.That(multi.X, Is.EqualTo(-100 + 1920.0 / 65535).Within(.001));
            Assert.That(multi.Y, Is.EqualTo(1030).Within(.001));
        }
    }
}
