// Licensed under the MIT Licence. See LICENCE at the repository root.

using System.Collections.Generic;
using osu.Framework.Latency;

namespace osu.Game.Overlays.Settings.Sections
{
    internal sealed record LatencyOption(LatencyMode Bit, string Group, string Title, string Description)
    {
        private const string pointer = "Cursor";
        private const string timing = "Hit timing";
        private const string frames = "Frame pacing";
        public const string Output = "Audio output";
        private const string clock = "Song clock";
        private const string samples = "Hitsounds";

        public static IReadOnlyList<LatencyOption> All { get; } =
        [
            new(LatencyMode.NativeInput, pointer, "Windows raw input thread",
                "Read mouse and keyboard events while the window thread is busy. Built-in tablet input keeps its own driver."),
            new(LatencyMode.AbsoluteTablet, pointer, "Use the tablet’s mapped area",
                "Skip extra sensitivity scaling for absolute pen positions. Relative mouse sensitivity stays the same."),
            new(LatencyMode.EventOrder, pointer, "Match taps to cursor position",
                "On a fast flick, use the last position at or before the tap, even if you’ve already moved away."),
            new(LatencyMode.LateCursor, pointer, "Draw the latest cursor position",
                "Read the cursor again just before drawing it. This changes only what you see."),
            new(LatencyMode.ContinuousInput, pointer, "Track sliders between updates",
                "Check the slider path on each movement. Saving the extra positions makes replays larger."),

            new(LatencyMode.EventTime, timing, "Use press and release timestamps",
                "Keep the timing between close taps and hold releases when several arrive in one update."),
            new(LatencyMode.WakeOnInput, timing, "Wake gameplay on a tap",
                "In multithreaded mode, wake the update thread on key and button changes. Movement alone doesn’t interrupt the limiter."),
            new(LatencyMode.ExpiryGuard, timing, "Defer automatic misses by 4 ms",
                "Allow for events still in transit. Hit windows, cursor movement and successful hits stay unchanged."),

            new(LatencyMode.IndependentUpdate, frames, "Separate gameplay from drawing",
                "Keep updating during slow frames. Targets at least 1,000 updates per second and can increase CPU use."),
            new(LatencyMode.FramePacing, frames, "Skip missed frame deadlines",
                "Avoid a burst of short frames after a hitch when using a frame limiter."),
            new(LatencyMode.PreciseFrameWait, frames, "Compensate for late timer wakes",
                "Wake the draw thread slightly early and spin for the last part of a capped frame. Uses more CPU."),

            new(LatencyMode.AudioBuffer, Output, "Request a shorter WASAPI buffer",
                "Reopen the device with a shorter period. Repeated dropouts restore the device default."),
            new(LatencyMode.DetectPeriod, Output, "Detect the active buffer period",
                "Windows may round up the request. Use the observed period until a queue measurement is available."),
            new(LatencyMode.DeviceDelay, Output, "Pin the measured queue delay",
                "Replace the fixed Windows correction with the median of 64 queue readings after 64 warm-up callbacks."),
            new(LatencyMode.RatePreparation, Output, "Prepare speed and pitch changes ahead",
                "Reopen the music mixer and prepare 8–50 ms of music to reduce stutters. Live hitsounds bypass this queue."),

            new(LatencyMode.FrameTimeline, clock, "Time playback by sample count",
                "Use rendered audio frames to estimate when a block starts, even if the callback wakes up late."),
            new(LatencyMode.MusicClock, clock, "Steer the song clock",
                "Correct small differences from playback gradually so uneven audio readings don’t shake the playfield."),
            new(LatencyMode.ConfirmJumps, clock, "Confirm sudden clock jumps",
                "Check jumps over 40 ms against another audio reading. Skips and retries still take effect immediately."),

            new(LatencyMode.ImmediateSamples, samples, "Wake audio on hit",
                "Wake the audio thread when a hitsound is queued to reduce tap-to-sound delay."),
            new(LatencyMode.ScheduledSamples, samples, "Align storyboard samples",
                "Start scheduled sounds at the right point inside the audio buffer to keep evenly spaced sounds in time.")
        ];
    }
}
