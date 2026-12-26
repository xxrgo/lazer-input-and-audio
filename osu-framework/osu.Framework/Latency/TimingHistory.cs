// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace osu.Framework.Latency
{
    /// <summary>
    /// Optional, in-memory measurements for one play. Only Stopwatch stamps cross threads.
    /// Each uninterrupted stretch has its own frame links so a pause cannot become a slow frame.
    /// </summary>
    public sealed class TimingHistory
    {
        internal const int ButtonCapacity = 256;
        internal const int SoundCapacity = 512;

        private readonly Frame[] slowest = new Frame[3];
        private readonly Button[] hits = new Button[ButtonCapacity];
        private readonly long[] submitted = new long[ButtonCapacity];
        private readonly long[] requested = new long[SoundCapacity];
        private readonly long[] mixed = new long[SoundCapacity];
        private long nextSound;
        private int hitCount;
        private int timeouts;
        private readonly TimeSpan initialPauses = GC.GetTotalPauseDuration();

        // Update owns input dispatch and completed results. Never store the button or object identity.
        internal struct Button
        {
            public long Captured, Dispatched, Judged, Scored, Sound;
            public long Requested, Mixed, Updated, Submitted;
        }

        internal Button Current;
        internal long LongestUpdate { get; private set; }

        public bool HasSamples => LongestUpdate > 0 || hitCount > 0 || Volatile.Read(ref timeouts) > 0;

        internal void Complete(Button input)
        {
            if (input.Captured <= 0 || input.Scored < input.Dispatched || input.Dispatched < input.Captured) return;

            int index = hitCount++ % ButtonCapacity;
            Interlocked.Exchange(ref submitted[index], -hitCount);
            hits[index] = input;
        }

        // Either Update or the judgement worker can request the first layer. Negative ids
        // reserve a slot, so a late mixer callback cannot overwrite a newer measurement.
        internal long Request(long now)
        {
            long id = Interlocked.Increment(ref nextSound);
            int index = (int)(id % SoundCapacity);
            Interlocked.Exchange(ref mixed[index], -id);
            requested[index] = now;
            return id;
        }

        internal void Mixed(long id, long now)
        {
            if (id > 0)
                Interlocked.CompareExchange(ref mixed[id % SoundCapacity], now, -id);
        }

        internal Button SlowestHit
        {
            get
            {
                Button worst = default;
                for (int i = 0; i < Math.Min(hits.Length, hitCount); i++)
                {
                    ref readonly var hit = ref hits[i];
                    if (hit.Scored - hit.Captured > worst.Scored - worst.Captured)
                    {
                        worst = hit;
                        worst.Submitted = Math.Max(0, Volatile.Read(ref submitted[i]));
                    }
                }

                if (worst.Sound > 0 && nextSound - worst.Sound < SoundCapacity)
                {
                    int index = (int)(worst.Sound % SoundCapacity);
                    worst.Requested = requested[index];
                    worst.Mixed = Math.Max(0, Volatile.Read(ref mixed[index]));
                }

                return worst;
            }
        }

        internal readonly record struct Frame(long Duration, long Wait, long Acquire, long Draw, long Swap, long Update, long UpdateAge)
        {
            // Update may overlap a renderer wait. Never add the two or infer a GC pause from a gap.
            public string LongestStage
            {
                get
                {
                    long gap = Duration - Wait - Acquire - Draw - Swap;
                    long longest = Math.Max(Math.Max(Wait, Acquire), Math.Max(Draw, Swap));
                    if (gap >= longest) return "unknown";
                    if (longest == Wait) return "renderer wait";
                    if (longest == Acquire) return "waiting for update";
                    return longest == Draw ? "draw" : "swap";
                }
            }
        }

        internal sealed class Frames(TimingHistory history)
        {
            // The same triple-buffer handoff that publishes the draw nodes publishes these values.
            private readonly (long Duration, long End, int Hits)[] updates = new (long, long, int)[3];
            private int updatedHits = history.hitCount;
            private int submittedHits = history.hitCount;
            private long previousSwap;
            private long rendererWait;
            private long bufferWait;

            public void Update(int index, long start, long end)
            {
                long duration = end - start;
                updatedHits = Math.Max(updatedHits, history.hitCount - ButtonCapacity);
                while (updatedHits < history.hitCount)
                    history.hits[updatedHits++ % ButtonCapacity].Updated = end;
                updates[index] = (duration, end, updatedHits);
                history.LongestUpdate = Math.Max(history.LongestUpdate, duration);
            }

            // A stalled update can span multiple read attempts. Count each measured
            // wait once, without inventing a submission or including time between retries.
            public void NoBuffer(long start, long ready, long end)
            {
                recordWait(start, ready, end);
                Interlocked.Increment(ref history.timeouts);
            }

            private void recordWait(long start, long ready, long end)
            {
                if (previousSwap == 0) previousSwap = start;
                rendererWait += ready - start;
                bufferWait += end - ready;
            }

            public void Submit(int index, long start, long ready, long acquired, long submit, long end)
            {
                recordWait(start, ready, acquired);
                long interval = end - previousSwap;
                previousSwap = end;
                var update = updates[index];
                // A newer draw buffer also contains the hits from updates skipped by Draw.
                submittedHits = Math.Max(submittedHits, update.Hits - ButtonCapacity);
                while (submittedHits < update.Hits)
                {
                    int slot = submittedHits++ % ButtonCapacity;
                    Interlocked.CompareExchange(ref history.submitted[slot], submit, -submittedHits);
                }

                history.add(new Frame(interval, rendererWait, bufferWait, submit - acquired, end - submit,
                    update.Duration, update.End > 0 ? submit - update.End : 0));
                rendererWait = bufferWait = 0;
            }
        }

        // One draw thread writes. A final swap can overlap the post-play snapshot.
        private void add(Frame frame)
        {
            if (frame.Duration <= slowest[^1].Duration) return;

            lock (slowest)
            {
                int i = slowest.Length - 1;
                while (i > 0 && frame.Duration > slowest[i - 1].Duration)
                {
                    slowest[i] = slowest[i - 1];
                    i--;
                }
                slowest[i] = frame;
            }
        }

        internal Frame[] SlowestFrames
        {
            get
            {
                lock (slowest)
                    return (Frame[])slowest.Clone();
            }
        }

        /// <summary>Call after detaching input. Snapshot process-wide pauses before queuing the formatting work.</summary>
        public Task<string> DescribeAsync()
        {
            var paused = GC.GetTotalPauseDuration() - initialPauses;
            return Task.Run(() => Describe(paused));
        }

        internal string Describe(TimeSpan paused = default)
        {
            var text = new StringBuilder();
            text.Append($"Last recorded play · longest update {ms(LongestUpdate)}");
            text.Append($"\nGC pauses across the whole play {paused.TotalMilliseconds:0.###} ms");
            int retries = Volatile.Read(ref timeouts);
            if (retries > 0)
                text.Append($"\n{retries} draw buffer timeout{(retries == 1 ? "" : "s")}");
            foreach (var frame in SlowestFrames)
            {
                if (frame.Duration == 0) break;
                text.Append($"\n{ms(frame.Duration)} frame · longest stage {frame.LongestStage}");
                text.Append($"\nUpdate {ms(frame.Update)} · renderer wait {ms(frame.Wait)} · waiting for update {ms(frame.Acquire)} · draw {ms(frame.Draw)} · swap {ms(frame.Swap)}");
                text.Append($"\nAge of update at submission {ms(frame.UpdateAge)}");
            }

            var hit = SlowestHit;
            if (hitCount > 0)
            {
                text.Append($"\nSlowest of the last {Math.Min(hitCount, hits.Length)} scored inputs, measured from capture");
                text.Append($"\nDispatch {since(hit.Dispatched)} · judgement {since(hit.Judged)} · score {since(hit.Scored)}");
                text.Append($"\nSound request {since(hit.Requested)} · first mix {since(hit.Mixed)}");
                text.Append($"\nUpdate complete {since(hit.Updated)} · frame submitted {since(hit.Submitted)}");
            }

            return text.ToString();

            string since(long stamp) => stamp >= hit.Captured ? ms(stamp - hit.Captured) : "unknown";
            static string ms(long ticks) => ticks > 0 ? $"{TimingStatistics.Elapsed(0, ticks):0.###} ms" : "unknown";
        }
    }
}
