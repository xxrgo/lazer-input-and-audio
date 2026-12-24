// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System.Diagnostics;
using System.Linq;
using osu.Framework.Allocation;
using osu.Framework.Latency;
using osu.Game.Audio;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects.Drawables;
using osu.Game.Rulesets.UI;
using osu.Game.Screens.Play;

namespace osu.Game.Skinning
{
    public partial class PausableSkinnableSound
    {
        [Resolved]
        private GameplayClockContainer? gameplayClock { get; set; }

        [Resolved]
        private GameplayState? gameplay { get; set; }

        [Resolved]
        private DrawableRuleset? drawableRuleset { get; set; }

        [Resolved]
        private DrawableHitObject? sampleOwner { get; set; }

        private SampleSchedule schedule;

        protected override void UpdateAfterChildren()
        {
            base.UpdateAfterChildren();

            if (sampleOwner is not IAutoplaySample source || Looping || Samples.Length == 0)
                return;

            if (!LatencyLab.Has(LatencyMode.ScheduleKeysounds) || sampleOwner.Judged || gameplay is not { HasCompleted: false } ||
                Clock is not FrameStabilityContainer { FrameStablePlayback: true, ReplayInputHandler: not null })
            {
                cancelScheduledSample();
                return;
            }

            double start = sampleOwner.HitObject.StartTime;
            if (Time.Current >= start || (!schedule.Pending && start - Time.Current > Clock.Rate * SampleSchedule.MAX_LEAD))
                return;

            TryScheduleSample(start, source);
        }

        internal bool TryScheduleSample(double start, IAutoplaySample? source = null)
        {
            if (samplePlaybackDisabled.Value || !Clock.IsRunning || Clock.Rate <= 0 || Time.Elapsed < 0 ||
                gameplayClock is { IsRewinding: true } or { IsPaused.Value: true } ||
                OutputTimeline.Device is not { } output || output.Snapshot is not { Ready: true } block)
            {
                cancelScheduledSample();
                return false;
            }

            // A frame-stable replay may be stepping through several historical slices
            // of one update. Project from the actual track reading, never a slice.
            double time = gameplayClock?.CurrentTime ?? Time.Current;
            double rate = gameplayClock?.Rate ?? Clock.Rate;
            if (schedule.Matches(output, start, rate, block))
                return true;

            cancelScheduledSample();

            long now = Stopwatch.GetTimestamp();
            double remaining = SampleSchedule.Remaining(start - time, rate, gameplayClock?.SampleTicks ?? 0, now, block);
            if (remaining == 0 || !CanSchedule)
                return false;

            if (source != null)
            {
                // The attached replay can differ from the score being accumulated
                // by the player. Only inspect the frames feeding this ruleset.
                if (drawableRuleset?.ReplayScore?.Replay is not { } replay || !drawableRuleset.Mods.Any(m => m is ModAutoplay))
                    return false;

                int index = SampleSchedule.FindFrame(replay, start);
                if (index < 0 || source.GetAutoplayBalance(this, index == 0 ? null : replay.Frames[index - 1], replay.Frames[index]) is not double balance)
                    return false;

                Balance.Value = balance;
            }

            if (RequestedPlaying)
                Stop();

            SampleTiming.Schedule(remaining, base.Play, now);
            RequestedPlaying = true;
            schedule.Set(output, start, rate, now + (long)(remaining * Stopwatch.Frequency / 1000));
            if (gameplayClock != null)
                gameplayClock.OnSeek += cancelScheduledSample;
            return true;
        }

        internal bool ConsumeScheduledSample()
        {
            if (!schedule.Consume())
                return false;

            if (gameplayClock != null)
                gameplayClock.OnSeek -= cancelScheduledSample;
            return true;
        }

        private void cancelScheduledSample()
        {
            if (schedule.Pending)
                Stop();
        }

        internal override void OnSamplesChanging()
        {
            cancelDirect();
            cancelScheduledSample();
        }

        protected override void SkinChanged(ISkinSource skin)
        {
            OnSamplesChanging();
            base.SkinChanged(skin);
        }

        protected override void Dispose(bool isDisposing)
        {
            OnSamplesChanging();
            base.Dispose(isDisposing);
        }
    }
}
