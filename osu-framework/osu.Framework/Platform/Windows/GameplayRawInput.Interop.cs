// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using System.Drawing;
using System.Runtime.InteropServices;
using osu.Framework.Platform.Windows.Native;

namespace osu.Framework.Platform.Windows
{
    internal sealed partial class GameplayRawInput
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Message
        {
            public nint Window;
            public uint Id;
            public nuint WParam;
            public nint LParam;
            public uint Time;
            public Point Point;
            public uint Private;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Packet
        {
            public RawInputHeader Header;
            public Payload Data;
        }

        // RAWMOUSE contains a DWORD-aligned button union after usFlags.
        [StructLayout(LayoutKind.Explicit, Size = 24)]
        internal struct Payload
        {
            [FieldOffset(0)] public RawMouseFlags MouseFlags;
            [FieldOffset(4)] public ushort Buttons;
            [FieldOffset(12)] public int X;
            [FieldOffset(16)] public int Y;
            [FieldOffset(20)] public uint ExtraInfo;
            [FieldOffset(0)] public ushort Scan;
            [FieldOffset(2)] public ushort KeyFlags;
            [FieldOffset(6)] public ushort VirtualKey;
        }

        [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        private static extern nint CreateWindowExW(uint exStyle, string className, string? name, uint style, int x, int y,
                                                   int width, int height, nint parent, nint menu, nint instance, nint param);

        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern bool DestroyWindow(nint hwnd);

        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern nint GetForegroundWindow();

        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern nint GetWindowDpiAwarenessContext(nint hwnd);

        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern nint SetThreadDpiAwarenessContext(nint context);

        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern uint MapVirtualKeyW(uint code, uint mapping);

        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern bool GetCursorPos(out Point point);

        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern bool ScreenToClient(nint window, ref Point point);

        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern short GetKeyState(int key);

        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern uint GetRawInputData(nint input, RawInputCommand command, out Packet packet, ref uint size, uint headerSize);

        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern uint GetRegisteredRawInputDevices([Out] RawInputDevice[]? devices, ref uint count, uint size);

        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern bool PeekMessageW(out Message message, nint window, uint first, uint last, uint remove);

        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern nint DispatchMessageW(in Message message);

        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern uint MsgWaitForMultipleObjectsEx(uint count, in nint handle, uint timeout, uint wakeMask, uint flags);
    }
}
