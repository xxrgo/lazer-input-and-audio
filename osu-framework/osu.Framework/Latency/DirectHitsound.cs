// Licensed under the MIT Licence. See LICENCE at the repository root.

using System.Diagnostics;
using System.Threading;
using osu.Framework.Audio.Sample;
using osu.Framework.Development;
using osu.Framework.Platform;

namespace osu.Framework.Latency
{
    /// <summary>
    /// One hitsound, prepared on Update. Only the judgement worker can start
    /// the channels. Normal dispatch either adopts them or cancels the start.
    /// </summary>
    public sealed class DirectHitsound
    {
        private const int available = 0;
        private const int started = 1;
        private const int consumed = 2;
        private const int cancelled = 3;

        private readonly SampleChannel[] channels;
        private int state;
        private GameplayTimeline? owner;
        internal GameplayTimeline? Owner => owner;
        internal long Sequence { get; private set; }
        internal long Ticks { get; private set; }
        internal long SoundId { get; private set; }

        // In single-thread mode Update is also the mixer. Do not allocate a
        // native channel for a potential hit which may never be played.
        public static bool Supported => ThreadSafety.ExecutionMode != ExecutionMode.SingleThread;
        public bool Cancelled => Volatile.Read(ref state) == cancelled;

        public DirectHitsound(SampleChannel[] channels)
        {
            this.channels = channels;
        }

        internal bool Reserve(GameplayTimeline play, GameplayButton button)
        {
            if (Volatile.Read(ref state) != available || owner != null)
                return false;

            owner = play;
            Sequence = button.Sequence;
            Ticks = button.Ticks;
            return true;
        }

        internal void Start()
        {
            // Publish the measurement with the state transition. A cancelled ticket is never adopted.
            if (owner?.History is { } history && SoundId == 0)
                SoundId = history.Request(Stopwatch.GetTimestamp());
            if (owner?.IsLive != true || Interlocked.CompareExchange(ref state, started, available) != available)
                return;

            foreach (var channel in channels)
            {
                if (Cancelled) break;
                if (channel is SampleChannelBass bass)
                    bass.PlayDirect(this);
                else
                    channel.Play();
            }
            SampleTiming.Wake.Set();
        }

        public bool Consume()
        {
            if (owner != null && owner.IsDispatching(Sequence))
            {
                // If dispatch won the race, close the ticket before requesting
                // normal playback. A late worker cannot also start the sample.
                if (Interlocked.CompareExchange(ref state, cancelled, available) == available)
                    return false;
                if (Interlocked.CompareExchange(ref state, consumed, started) != started)
                    return false;
                if (owner.History is { } history && history.Current.Sound == 0)
                    history.Current.Sound = SoundId;
                return true;
            }

            Cancel();
            return false;
        }

        public void Cancel()
        {
            if (Interlocked.CompareExchange(ref state, cancelled, available) == available)
                return;

            if (Interlocked.CompareExchange(ref state, cancelled, started) == started)
            {
                foreach (var channel in channels)
                    channel.Stop();
            }
        }
    }
}
