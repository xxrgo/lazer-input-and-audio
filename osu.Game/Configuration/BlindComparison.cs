// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using System.Collections.Generic;
using osu.Framework.Latency;

namespace osu.Game.Configuration
{
    internal enum BlindStage
    {
        First,
        Second,
        Vote,
        Finished
    }

    internal enum BlindChoice
    {
        First,
        Second,
        Same
    }

    internal readonly record struct BlindRound(bool MixFirst, BlindChoice Choice)
    {
        public bool? PreferredMix => Choice == BlindChoice.Same ? null : (Choice == BlindChoice.First) == MixFirst;
    }

    /// <summary>
    /// One local preference test. The order and votes never enter the settings store.
    /// </summary>
    internal sealed class BlindComparison : IDisposable
    {
        public const int Rounds = 5;

        // Reopening a driver can give away the assignment or silence other apps.
        private const LatencyMode device = LatencyMode.AudioBuffer | LatencyMode.NegotiateOutput | LatencyMode.AsioOutput;

        private readonly LatencyMode original;
        private readonly LatencyMode baseline;
        private readonly LatencyMode mix;
        private readonly BlindRound[] rounds = new BlindRound[Rounds];
        private Action? onFinish;
        private bool running;

        public int Round { get; private set; } = 1;
        public BlindStage Stage { get; private set; }
        public IReadOnlyList<BlindRound>? Result => Stage == BlindStage.Finished ? rounds : null;

        public static bool CanCompare(LatencyMode saved)
        {
            // There is no autoplay in a live trial. Don't offer a comparison with only inactive changes.
            var changes = saved & ~(device | LatencyMode.ScheduleKeysounds);
            if (!saved.HasFlag(LatencyMode.IndependentJudgement)) changes &= ~LatencyMode.DirectHitsounds;
            if (!saved.HasFlag(LatencyMode.FrameTimeline)) changes &= ~LatencyMode.HoldClockOnGap;
            return changes != LatencyMode.Stock;
        }

        public BlindComparison(LatencyMode selected, LatencyMode saved, Action onFinish)
        {
            original = selected;
            baseline = selected & device;
            mix = baseline | (saved & ~device);
            this.onFinish = onFinish;

            // Balance practice and fatigue effects. Randomise which profile goes first in the odd round.
            Array.Fill(rounds, new BlindRound(true, default), 0, Rounds / 2 + Random.Shared.Next(2));
            Random.Shared.Shuffle(rounds);
        }

        public bool StartSample()
        {
            if (onFinish == null || running || Stage is not (BlindStage.First or BlindStage.Second))
                return false;

            bool useMix = (Stage == BlindStage.First) == rounds[Round - 1].MixFirst;
            running = LatencyLab.Select(useMix ? mix : baseline);
            return running;
        }

        public bool FinishSample(bool completed)
        {
            if (!running || !LatencyLab.Select(original))
                return false;

            running = false;
            if (completed)
                Stage = Stage == BlindStage.First ? BlindStage.Second : BlindStage.Vote;
            return true;
        }

        public bool RepeatPair()
        {
            if (onFinish == null || Stage != BlindStage.Vote) return false;
            Stage = BlindStage.First;
            return true;
        }

        public bool Vote(BlindChoice choice)
        {
            if (onFinish == null || Stage != BlindStage.Vote) return false;

            rounds[Round - 1] = rounds[Round - 1] with { Choice = choice };

            if (Round == Rounds)
            {
                Stage = BlindStage.Finished;
                Dispose();
            }
            else
            {
                Round++;
                Stage = BlindStage.First;
            }

            return true;
        }

        public void Dispose()
        {
            running = false;
            var finish = onFinish;
            onFinish = null;
            finish?.Invoke();
        }
    }
}
