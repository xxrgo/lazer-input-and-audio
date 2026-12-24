// Licensed under the MIT Licence. See LICENCE at the repository root.

using osuTK.Input;

namespace osu.Framework.Platform.Windows
{
    internal sealed partial class GameplayRawInput
    {
        // Keep the physical key used by the SDL scancode bindings, even on non-US layouts.
        private static readonly Key[] numberRow = [Key.Number1, Key.Number2, Key.Number3, Key.Number4, Key.Number5, Key.Number6, Key.Number7, Key.Number8, Key.Number9, Key.Number0];
        private static readonly Key[] upperRow = [Key.Q, Key.W, Key.E, Key.R, Key.T, Key.Y, Key.U, Key.I, Key.O, Key.P];
        private static readonly Key[] homeRow = [Key.A, Key.S, Key.D, Key.F, Key.G, Key.H, Key.J, Key.K, Key.L];
        private static readonly Key[] lowerRow = [Key.Z, Key.X, Key.C, Key.V, Key.B, Key.N, Key.M];

        internal static Key TranslateKey(ushort scan, ushort vkey, bool extended, bool numLock)
        {
            if (vkey == 255) return Key.Unknown;
            if (vkey == 0x13) return Key.Pause;
            if (vkey == 0x2c) return Key.PrintScreen;
            if (vkey is >= 0x70 and <= 0x87) return Key.F1 + (vkey - 0x70);

            if (extended)
            {
                return scan switch
                {
                    0x1c => Key.KeypadEnter,
                    0x1d => Key.ControlRight,
                    0x35 => Key.KeypadDivide,
                    0x38 => Key.AltRight,
                    0x47 => Key.Home,
                    0x48 => Key.Up,
                    0x49 => Key.PageUp,
                    0x4b => Key.Left,
                    0x4d => Key.Right,
                    0x4f => Key.End,
                    0x50 => Key.Down,
                    0x51 => Key.PageDown,
                    0x52 => Key.Insert,
                    0x53 => Key.Delete,
                    0x5b => Key.WinLeft,
                    0x5c => Key.WinRight,
                    0x5d => Key.Menu,
                    0x20 => Key.Mute,
                    0x30 => Key.VolumeUp,
                    0x2e => Key.VolumeDown,
                    0x22 => Key.PlayPause,
                    0x10 => Key.TrackPrevious,
                    0x19 => Key.TrackNext,
                    0x24 => Key.Stop,
                    _ => Key.Unknown
                };
            }

            return scan switch
            {
                1 => Key.Escape,
                >= 2 and <= 11 => numberRow[scan - 2],
                0x0c => Key.Minus,
                0x0d => Key.Plus,
                0x0e => Key.BackSpace,
                0x0f => Key.Tab,
                >= 0x10 and <= 0x19 => upperRow[scan - 0x10],
                0x1a => Key.BracketLeft,
                0x1b => Key.BracketRight,
                0x1c => Key.Enter,
                0x1d => Key.ControlLeft,
                >= 0x1e and <= 0x26 => homeRow[scan - 0x1e],
                0x27 => Key.Semicolon,
                0x28 => Key.Quote,
                0x29 => Key.Tilde,
                0x2a => Key.ShiftLeft,
                0x2b => Key.BackSlash,
                >= 0x2c and <= 0x32 => lowerRow[scan - 0x2c],
                0x33 => Key.Comma,
                0x34 => Key.Period,
                0x35 => Key.Slash,
                0x36 => Key.ShiftRight,
                0x37 => Key.KeypadMultiply,
                0x38 => Key.AltLeft,
                0x39 => Key.Space,
                0x3a => Key.CapsLock,
                0x45 => Key.NumLock,
                0x46 => Key.ScrollLock,
                0x47 => numLock ? Key.Keypad7 : Key.Home,
                0x48 => numLock ? Key.Keypad8 : Key.Up,
                0x49 => numLock ? Key.Keypad9 : Key.PageUp,
                0x4a => Key.KeypadMinus,
                0x4b => numLock ? Key.Keypad4 : Key.Left,
                0x4c => numLock ? Key.Keypad5 : Key.Clear,
                0x4d => numLock ? Key.Keypad6 : Key.Right,
                0x4e => Key.KeypadPlus,
                0x4f => numLock ? Key.Keypad1 : Key.End,
                0x50 => numLock ? Key.Keypad2 : Key.Down,
                0x51 => numLock ? Key.Keypad3 : Key.PageDown,
                0x52 => numLock ? Key.Keypad0 : Key.Insert,
                0x53 => numLock ? Key.KeypadDecimal : Key.Delete,
                0x56 => Key.NonUSBackSlash,
                _ when vkey is >= 0x41 and <= 0x5a => Key.A + (vkey - 0x41),
                _ => Key.Unknown,
            };
        }
    }
}
