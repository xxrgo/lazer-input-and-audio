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
            new(LatencyMode.NativeInput, pointer, "Read Windows input on a separate thread",
                "Read keys and mouse input even when the window is busy. The built-in tablet driver keeps its own input path."),
            new(LatencyMode.AbsoluteTablet, pointer, "Keep the tablet’s mapped area",
                "Use the pen position exactly as reported by the tablet driver. Mouse sensitivity stays the same."),
            new(LatencyMode.EventOrder, pointer, "Match taps to cursor position",
                "Judge a flick where the cursor was when you tapped, even if it has already moved away."),
            new(LatencyMode.LateCursor, pointer, "Draw the latest cursor position",
                "Check the cursor again just before drawing it. This only affects what you see."),
            new(LatencyMode.ContinuousInput, pointer, "Track sliders between updates",
                "Check the follow circle on each movement. Recording those movements can make replays larger."),

            new(LatencyMode.EventTime, timing, "Use press and release times",
                "Keep the spacing between presses and releases that arrive in the same game update."),
            new(LatencyMode.WakeOnInput, timing, "Wake gameplay on a tap",
                "Let a key or button interrupt the wait for the next update in multithreaded mode."),
            new(LatencyMode.ExpiryGuard, timing, "Delay automatic misses by 4 ms",
                "Wait up to 4 ms before marking a miss. Taps and cursor movement are processed immediately."),
            new(LatencyMode.IndependentJudgement, timing, "Judge hits on a separate thread",
                "Use tap times during slow updates in osu! and osu!mania. Unsupported inputs and mods use normal judgement."),
            new(LatencyMode.MultimediaScheduling, timing, "Prioritise gameplay threads on Windows",
                "Use MMCSS to give the separate input and judgement threads priority during play."),

            new(LatencyMode.IndependentUpdate, frames, "Separate updates from drawing",
                "Keep gameplay running through slow frames. Targets at least 1,000 updates per second and can use more CPU."),
            new(LatencyMode.UncapGameplay, frames, "Remove the 1,000 FPS limit during play",
                "With Frame limiter set to Unlimited, let drawing and updates run as fast as possible. Can increase power use and stutter."),
            new(LatencyMode.ReduceGameplayWork, frames, "Reduce background work during play",
                "Skip idle overlays and avoid rebuilding input state while keys are held."),
            new(LatencyMode.FramePacing, frames, "Keep frame pacing after a hitch",
                "Keep the frame cap steady after a hitch instead of drawing a burst of frames to catch up."),
            new(LatencyMode.PreciseFrameWait, frames, "Fine-tune the frame limiter",
                "Wake slightly early to reduce uneven frame spacing. This uses more CPU."),

            new(LatencyMode.AudioBuffer, Output, "Request a custom audio period",
                "Requests 1 ms by default. Windows can round this up. Repeated dropouts restore the device default."),
            new(LatencyMode.NegotiateOutput, Output, "Try exclusive audio on Windows",
                "Compare WASAPI modes and keep exclusive only if faster. This can silence other apps. Requires legacy audio off."),
            new(LatencyMode.AsioOutput, Output, "Use ASIO on Windows",
                "Requires an ASIO driver and bassasio.dll 1.4.3. Takes priority over exclusive WASAPI and can silence other apps."),
            new(LatencyMode.DetectPeriod, Output, "Detect the audio buffer period",
                "Estimate delay from the size of the audio blocks while the output queue is being measured."),
            new(LatencyMode.DeviceDelay, Output, "Measure audio output delay",
                "Use the typical amount of queued audio in place of the fixed Windows correction. Your offset stays the same."),
            new(LatencyMode.RatePreparation, Output, "Prepare music in advance",
                "Process speed and pitch changes before the audio device needs them. Hitsounds skip this extra buffer."),

            new(LatencyMode.FrameTimeline, clock, "Track playback by sample count",
                "Count the audio frames sent to the device so a late audio callback moves the song clock less."),
            new(LatencyMode.MusicClock, clock, "Smooth the song clock",
                "Correct small differences between the song and gameplay gradually so notes move steadily."),
            new(LatencyMode.HoldClockOnGap, clock, "Keep the clock steady across missing timestamps",
                "When tracking by sample count, bridge brief gaps in the audio timing data."),
            new(LatencyMode.ConfirmJumps, clock, "Double-check clock jumps",
                "Wait for a second reading before accepting a jump over 40 ms. Skips and retries still work immediately."),

            new(LatencyMode.ImmediateSamples, samples, "Wake audio on a hit",
                "Let hitsounds interrupt the audio thread’s wait for its next update."),
            new(LatencyMode.PreloadSamples, samples, "Preload hitsounds",
                "Prepare samples as notes appear to reduce first-hit delay."),
            new(LatencyMode.DirectHitsounds, samples, "Play hitsounds from the judgement thread",
                "Start simple keyboard hitsounds before the next update. Requires separate hit judgement and multithreaded mode."),
            new(LatencyMode.ScheduleKeysounds, samples, "Time automatic hitsounds precisely",
                "Keep Autoplay and Cinema hitsounds evenly spaced. Your own taps still play immediately."),
            new(LatencyMode.ScheduledSamples, samples, "Time storyboard sounds precisely",
                "Start scheduled sounds within an audio block so fast, evenly spaced sounds stay in rhythm.")
        ];
    }
}
