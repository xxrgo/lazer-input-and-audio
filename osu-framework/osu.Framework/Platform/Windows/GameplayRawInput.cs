// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.CompilerServices;
using System.Threading;
using osu.Framework.Input;
using osu.Framework.Input.StateChanges;
using osu.Framework.Input.States;
using osu.Framework.Latency;
using osu.Framework.Logging;
using osu.Framework.Platform.Windows.Native;
using osuTK;
using osuTK.Input;
using WinInput = osu.Framework.Platform.Windows.Native.Input;

namespace osu.Framework.Platform.Windows
{
    /// <summary>
    /// A message-only foreground Raw Input target. No global hooks, background
    /// tracking, system key suppression, cursor warps or access to drawables.
    /// </summary>
    internal sealed partial class GameplayRawInput : IDisposable
    {
        private readonly GameplayTimeline play;
        private readonly nint gameWindow;
        private readonly bool rawMouse;
        private readonly float sensitivity;
        private readonly float penSensitivity;
        private readonly Thread reader;
        private readonly ManualResetEvent stopEvent = new ManualResetEvent(false);
        private volatile bool stopping;
        private static readonly MouseButton[] buttons = [MouseButton.Left, MouseButton.Right, MouseButton.Middle, MouseButton.Button1, MouseButton.Button2];
        private static readonly int deviceSize = Unsafe.SizeOf<RawInputDevice>();
        private Point? lastPosition;
        private Rectangle primary;
        private Rectangle desktop;
        private Point origin;
        private long nextGeometry;
        private string? failure;

        public GameplayRawInput(GameplayTimeline play, nint window, bool rawMouse, float sensitivity, float penSensitivity)
        {
            this.play = play;
            gameWindow = window;
            this.rawMouse = rawMouse;
            this.sensitivity = sensitivity;
            this.penSensitivity = play.Has(LatencyMode.AbsoluteTablet) ? 1 : penSensitivity;
            reader = new Thread(read) { IsBackground = true, Name = "Gameplay raw input", Priority = ThreadPriority.AboveNormal };
        }

        public bool HasExited => !reader.IsAlive;
        public void Start() => reader.Start();

        private void read()
        {
            nint target = 0;
            bool registered = false;
            try
            {
                // ScreenToClient and GetCursorPos must agree with the game window
                // on scaled and mixed-DPI monitors. Only this worker is affected.
                if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 14393))
                {
                    nint context = GetWindowDpiAwarenessContext(gameWindow);
                    if (context != 0) SetThreadDpiAwarenessContext(context);
                }

                target = CreateWindowExW(0, "STATIC", null, 0, 0, 0, 0, 0, -3, 0, 0, 0);
                if (target == 0)
                {
                    failure = "message window";
                    return;
                }

                // SDL changes its raw registrations asynchronously. Continue taking
                // framework events until both classes are free, without blocking SDL.
                if (!WaitForRelease(canRegister, () => stopEvent.WaitOne(1)))
                {
                    failure = "another raw input owner";
                    return;
                }
                if (stopping || !play.IsLive) return;

                var devices = new[] { device(HIDUsage.Keyboard, target), device(HIDUsage.Mouse, target) };
                registered = WinInput.RegisterRawInputDevices(devices, devices.Length, deviceSize);
                if (!registered)
                {
                    failure = "device registration";
                    return;
                }

                using var scheduling = MultimediaScheduling.TryEnter(play.Mode);
                play.Native = true;
                nint stopHandle = stopEvent.SafeWaitHandle.DangerousGetHandle();
                while (!stopping && play.IsLive)
                {
                    // Mouse packets wake immediately. Ink/system-cursor mode also polls at 1 ms.
                    uint result = MsgWaitForMultipleObjectsEx(1, in stopHandle, rawMouse ? uint.MaxValue : 1u, 0x04ff, 0x0004);
                    if (result == 0 || result == uint.MaxValue) break;

                    while (!stopping && PeekMessageW(out var message, 0, 0, 0, 1))
                    {
                        if (message.Id == WinInput.WM_INPUT && message.Window == target && GetForegroundWindow() == gameWindow)
                            readPacket(message.LParam);

                        // Includes DefWindowProc's cleanup for foreground WM_INPUT.
                        DispatchMessageW(in message);
                    }

                    if (!rawMouse && GetForegroundWindow() == gameWindow)
                        pollCursor(Stopwatch.GetTimestamp());
                }
            }
            catch (Exception ex)
            {
                failure = ex.GetType().Name;
                Logger.Error(ex, "Native input stopped. Reverting to the framework handlers.");
            }
            finally
            {
                play.Native = false;
                if (!stopping && play.IsLive && failure != null)
                    Logger.Log($"Native input unavailable ({failure}). Using framework handlers.", LoggingTarget.Input, LogLevel.Important);
                if (registered)
                    unregisterOwned(target);
                if (target != 0)
                    DestroyWindow(target);
            }
        }

        private static RawInputDevice device(HIDUsage usage, nint target) => new RawInputDevice
        {
            UsagePage = HIDUsagePage.Generic,
            Usage = usage,
            WindowHandle = target,
            Flags = target == 0 ? RawInputDeviceFlags.Remove : RawInputDeviceFlags.None
        };

        private static RawInputDevice[]? registrations()
        {
            uint n = 0;
            if (GetRegisteredRawInputDevices(null, ref n, (uint)deviceSize) == uint.MaxValue || n > 4096)
                return null;
            if (n == 0) return [];

            var devices = new RawInputDevice[n];
            return GetRegisteredRawInputDevices(devices, ref n, (uint)deviceSize) == uint.MaxValue ? null : devices;
        }

        internal static bool WaitForRelease(Func<bool> available, Func<bool> cancelled)
        {
            for (int i = 0; i < 32; i++)
            {
                if (available()) return true;
                if (cancelled()) return false;
            }

            return false;
        }

        private static bool canRegister()
        {
            var devices = registrations();
            if (devices == null) return false;
            foreach (var existing in devices)
                if (existing.UsagePage == HIDUsagePage.Generic && existing.Usage is HIDUsage.Keyboard or HIDUsage.Mouse)
                    return false;
            return true;
        }

        private static void unregisterOwned(nint target)
        {
            foreach (var existing in registrations() ?? [])
            {
                if (existing.WindowHandle == target && existing.UsagePage == HIDUsagePage.Generic && existing.Usage is HIDUsage.Keyboard or HIDUsage.Mouse)
                    WinInput.RegisterRawInputDevices([device(existing.Usage, 0)], 1, deviceSize);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void readPacket(nint handle)
        {
            int size = Unsafe.SizeOf<RawInputData>();
            int headerSize = Unsafe.SizeOf<RawInputHeader>();
            int got = WinInput.GetRawInputData(handle, RawInputCommand.Input, out var packet, ref size, headerSize);
            long ticks = Stopwatch.GetTimestamp();
            if (got < headerSize) return;

            if (packet.Header.Type == RawInputType.Keyboard && got >= headerSize + Unsafe.SizeOf<RawKeyboard>())
            {
                var data = packet.Keyboard;
                uint scan = data.MakeCode == 0 ? MapVirtualKeyW(data.VirtualKey, 4) : data.MakeCode;
                bool extended = (data.Flags & 2) != 0 || (scan & 0xff00) == 0xe000;
                bool numLock = scan is >= 0x47 and <= 0x53 && (GetKeyState(0x90) & 1) != 0;
                Key key = TranslateKey((ushort)(scan & 0xff), data.VirtualKey, extended, numLock);
                if (key != Key.Unknown)
                    play.Enqueue(new KeyboardKeyInput(key, (data.Flags & 1) == 0), InputOrigin.Keyboard, ticks);
            }
            else if (packet.Header.Type == RawInputType.Mouse && got >= headerSize + Unsafe.SizeOf<RawMouse>() && !WinInput.IsTouchEvent(packet.Mouse.ExtraInformation))
                mouse(in packet.Mouse, ticks);
        }

        private void mouse(in RawMouse data, long ticks)
        {
            bool absolute = (data.Flags & RawMouseFlags.MoveAbsolute) != 0;
            if (!rawMouse)
                pollCursor(ticks);
            else if (absolute)
            {
                if (ticks >= nextGeometry)
                {
                    primary = new Rectangle(0, 0, WinInput.GetSystemMetrics(0), WinInput.GetSystemMetrics(1));
                    desktop = WinInput.VirtualScreenRect;
                    origin = default;
                    ScreenToClient(gameWindow, ref origin);
                    nextGeometry = ticks + Stopwatch.Frequency / 50;
                }

                Rectangle area = (data.Flags & RawMouseFlags.VirtualDesktop) != 0 ? desktop : primary;
                var pos = MapAbsolute(data.LastX, data.LastY, area, origin, penSensitivity);
                play.Enqueue(new MousePositionAbsoluteInputFromPen { Position = pos, DeviceType = TabletPenDeviceType.Indirect }, InputOrigin.Pen, ticks);
            }
            else if (data.LastX != 0 || data.LastY != 0)
                play.Enqueue(new MousePositionRelativeInput { Delta = new Vector2(data.LastX, data.LastY) * sensitivity }, InputOrigin.Mouse, ticks);

            EnqueueButtons(play, data.ButtonFlags, ticks);
        }

        internal static void EnqueueButtons(GameplayTimeline play, RawMouseButtons flags, long ticks)
        {
            for (int i = 0; flags != 0 && i < buttons.Length; i++, flags = (RawMouseButtons)((int)flags >> 2))
            {
                int edges = (int)flags & 3;
                if (edges == 0) continue;
                MouseButtonInput change = edges == 3 ? new ButtonCycle(buttons[i]) : new MouseButtonInput(buttons[i], edges == 1);
                play.Enqueue(change, InputOrigin.Mouse, ticks);
            }
        }

        // Both flags can arrive in one packet. A held button must be released first.
        private sealed class ButtonCycle(MouseButton button) : MouseButtonInput([])
        {
            public override void Apply(InputState state, IInputStateChangeHandler handler)
            {
                bool held = state.Mouse.Buttons.IsPressed(button);
                Entries = [new(button, !held), new(button, held)];
                base.Apply(state, handler);
            }
        }

        internal static Vector2 MapAbsolute(int x, int y, Rectangle area, Point origin, float scale)
        {
            var size = new Vector2(area.Width, area.Height);
            var local = new Vector2(x * (area.Width / 65535f), y * (area.Height / 65535f));
            if (scale != 1)
                local += (local - size / 2) * (scale - 1);

            return new Vector2(area.Left + origin.X, area.Top + origin.Y) + local;
        }

        private void pollCursor(long ticks)
        {
            if (!GetCursorPos(out var p) || !ScreenToClient(gameWindow, ref p) || p == lastPosition)
                return;

            lastPosition = p;
            play.Enqueue(new MousePositionAbsoluteInput { Position = new Vector2(p.X, p.Y) }, InputOrigin.Mouse, ticks);
        }

        public void Dispose()
        {
            stopping = true;
            stopEvent.Set();
            reader.Join();
            stopEvent.Dispose();
        }
    }
}
