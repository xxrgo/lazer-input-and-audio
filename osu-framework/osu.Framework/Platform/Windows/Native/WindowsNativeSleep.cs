// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace osu.Framework.Platform.Windows.Native
{
    internal class WindowsNativeSleep : INativeSleep
    {
        private IntPtr waitableTimer;

        public WindowsNativeSleep()
        {
            createWaitableTimer();
        }

        private void createWaitableTimer()
        {
            try
            {
                // Attempt to use CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, only available since Windows 10, version 1803.
                waitableTimer = Execution.CreateWaitableTimerEx(IntPtr.Zero, null,
                    Execution.CreateWaitableTimerFlags.CREATE_WAITABLE_TIMER_MANUAL_RESET | Execution.CreateWaitableTimerFlags.CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, Execution.TIMER_ALL_ACCESS);

                if (waitableTimer == IntPtr.Zero)
                {
                    // Fall back to a more supported version. This is still far more accurate than Thread.Sleep.
                    waitableTimer = Execution.CreateWaitableTimerEx(IntPtr.Zero, null, Execution.CreateWaitableTimerFlags.CREATE_WAITABLE_TIMER_MANUAL_RESET, Execution.TIMER_ALL_ACCESS);
                }
            }
            catch
            {
                // Any kind of unexpected exception should fall back to Thread.Sleep.
            }
        }

        [DllImport("kernel32.dll", ExactSpelling = true)]
        private static extern unsafe uint WaitForMultipleObjects(uint count, nint* handles, bool waitAll, uint timeout);

        public bool Sleep(TimeSpan duration) => Sleep(duration, null);

        internal unsafe bool Sleep(TimeSpan duration, AutoResetEvent? wake)
        {
            if (waitableTimer == IntPtr.Zero) return false;

            // Not sure if we want to fall back to Thread.Sleep on failure here, needs further investigation.
            if (Execution.SetWaitableTimerEx(waitableTimer, Execution.CreateFileTime(duration), 0, null, 0, IntPtr.Zero, 0))
            {
                if (wake != null)
                {
                    // An input or sample request can preempt the timer.
                    nint* handles = stackalloc nint[2] { wake.SafeWaitHandle.DangerousGetHandle(), waitableTimer };
                    return WaitForMultipleObjects(2, handles, false, uint.MaxValue) != uint.MaxValue;
                }

                Execution.WaitForSingleObject(waitableTimer, Execution.INFINITE);
                return true;
            }

            return false;
        }

        public void Dispose()
        {
            if (waitableTimer != IntPtr.Zero)
            {
                Execution.CloseHandle(waitableTimer);
                waitableTimer = IntPtr.Zero;
            }
        }
    }
}
