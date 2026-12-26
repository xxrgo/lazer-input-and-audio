// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using System.Globalization;
using System.Threading;

namespace osu.Framework.Latency
{
    /// <summary>
    /// Profiles can change between plays. A live session keeps its mode until it exits.
    /// </summary>
    public static class LatencyLab
    {
        private static volatile LatencyMode mode;
        public static LatencyMode Mode => mode;
        private static volatile bool playbackActive;

        // Covers breaks, replay playback and rulesets without a live input reader.
        public static bool PlaybackActive
        {
            get => playbackActive || Current != null;
            set => playbackActive = value;
        }

        public static bool UsesEventTime => (Mode & (LatencyMode.EventTime | LatencyMode.IndependentJudgement)) != 0;
        public static float RequestedPeriodMs { get; private set; } = 1;

        public static void Configure(LatencyMode mode)
        {
            LatencyLab.mode = mode & LatencyMode.All;
            if (float.TryParse(Environment.GetEnvironmentVariable("OSU_TEST_AUDIO_PERIOD_MS"), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out float period) && period is >= 1 and <= 20)
                RequestedPeriodMs = period;
        }

        public static bool Has(LatencyMode feature) => (Mode & feature) == feature;

        public static bool Select(LatencyMode next)
        {
            if (PlaybackActive) return false;
            mode = next & LatencyMode.All;
            return true;
        }

        private static GameplayTimeline? current;
        public static GameplayTimeline? Current => Volatile.Read(ref current);

        public static GameplayTimeline BeginPlay(TimingHistory? history = null)
        {
            var play = new GameplayTimeline(Mode, default, default, history);
            Interlocked.Exchange(ref current, play)?.Close();
            return play;
        }

        public static void EndPlay(GameplayTimeline? play)
        {
            if (play == null) return;

            Interlocked.CompareExchange(ref current, null, play);
            play.Close();
        }
    }
}
