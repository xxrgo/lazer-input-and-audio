// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;

namespace osu.Framework.Latency
{
    [Flags]
    public enum LatencyMode
    {
        Stock = 0,
        NativeInput = 1 << 0,
        AbsoluteTablet = 1 << 1,
        EventOrder = 1 << 2,
        LateCursor = 1 << 3,
        FramePacing = 1 << 4,
        EventTime = 1 << 5,
        IndependentUpdate = 1 << 6,
        ExpiryGuard = 1 << 7,
        ContinuousInput = 1 << 8,
        AudioBuffer = 1 << 9,
        DeviceDelay = 1 << 10,
        MusicClock = 1 << 11,
        RatePreparation = 1 << 12,
        ImmediateSamples = 1 << 13,
        ScheduledSamples = 1 << 14,
        DetectPeriod = 1 << 15,
        FrameTimeline = 1 << 16,
        ConfirmJumps = 1 << 17,
        WakeOnInput = 1 << 18,
        PreciseFrameWait = 1 << 19,
        IndependentJudgement = 1 << 20,
        MultimediaScheduling = 1 << 21,
        NegotiateOutput = 1 << 22,
        PreloadSamples = 1 << 23,
        ScheduleKeysounds = 1 << 24,
        DirectHitsounds = 1 << 25,
        HoldClockOnGap = 1 << 26,
        ReduceGameplayWork = 1 << 27,
        UncapGameplay = 1 << 28,
        AsioOutput = 1 << 29,
        All = (1 << 30) - 1
    }
}
