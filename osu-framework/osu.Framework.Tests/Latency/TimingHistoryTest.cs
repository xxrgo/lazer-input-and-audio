// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using System.Diagnostics;
using NUnit.Framework;
using osu.Framework.Latency;

namespace osu.Framework.Tests.Latency
{
    [TestFixture]
    public class TimingHistoryTest
    {
        [TestCase(40, 0, 0, 0, 0, "unknown")]
        [TestCase(0, 40, 0, 0, 0, "renderer wait")]
        [TestCase(0, 0, 40, 0, 0, "waiting for update")]
        [TestCase(0, 0, 0, 40, 0, "draw")]
        [TestCase(0, 0, 0, 0, 40, "swap")]
        public void SeparatesStages(int gap, int renderer, int updateWait, int draw, int swap, string expected)
        {
            var history = new TimingHistory();
            var frames = new TimingHistory.Frames(history);
            frames.Submit(0, 1, 2, 3, 4, 5);
            long start = 6 + gap;
            long ready = start + 1 + renderer;
            long acquired = ready + 1 + updateWait;
            long submit = acquired + 1 + draw;
            frames.Update(1, ready - 2, acquired);
            frames.Submit(1, start, ready, acquired, submit, submit + 1 + swap);
            var worst = history.SlowestFrames[0];
            Assert.That(worst.LongestStage, Is.EqualTo(expected));
            Assert.That(worst.Duration, Is.EqualTo(45));
            Assert.That(worst.Draw, Is.EqualTo(1 + draw));
        }

        [Test]
        public void TimeoutsRemainPartOfTheNextFrameWait()
        {
            var history = new TimingHistory();
            var frames = new TimingHistory.Frames(history);
            frames.Submit(0, 1, 2, 3, 4, 5);
            frames.NoBuffer(6, 8, 108);
            frames.NoBuffer(109, 110, 210);
            frames.Update(1, 6, 260);
            frames.Submit(1, 211, 212, 261, 263, 264);
            frames.Submit(0, 264, 265, 266, 267, 268);

            var slowest = history.SlowestFrames;
            Assert.That(slowest[0].Duration, Is.EqualTo(259));
            Assert.That(slowest[0].Wait, Is.EqualTo(4));
            Assert.That(slowest[0].Acquire, Is.EqualTo(249));
            Assert.That(slowest[0].LongestStage, Is.EqualTo("waiting for update"));
            Assert.That(slowest[1].Acquire, Is.EqualTo(1));
        }

        [Test]
        public void UnfinishedWaitDoesNotLeakIntoResumedPlay()
        {
            var history = new TimingHistory();
            new TimingHistory.Frames(history).NoBuffer(1, 2, 102);
            Assert.That(history.HasSamples, Is.True);
            Assert.That(history.Describe(), Does.Contain("1 draw buffer timeout"));
            var resumed = new TimingHistory.Frames(history);
            resumed.Submit(0, 1000, 1001, 1002, 1003, 1004);
            Assert.That(history.SlowestFrames[0].Duration, Is.EqualTo(4));
            Assert.That(history.SlowestFrames[0].Acquire, Is.EqualTo(1));
        }

        [Test]
        public void UpdatesAreMatchedByDrawBufferAndBreaksDoNotBecomeHitches()
        {
            var history = new TimingHistory();
            var frames = new TimingHistory.Frames(history);
            frames.Update(0, 50, 90);
            frames.Update(1, 91, 92);
            frames.Submit(0, 80, 85, 95, 97, 98);
            new TimingHistory.Frames(history).Submit(1, 9000, 9001, 9002, 9003, 9004);
            var slowest = history.SlowestFrames;
            Assert.That(slowest[0].Update, Is.EqualTo(40));
            Assert.That(slowest[0].Duration, Is.EqualTo(18));
            Assert.That(slowest[1].Update, Is.Zero);
            Assert.That(history.LongestUpdate, Is.EqualTo(40));
            Assert.That(history.Describe(), Does.Contain("unknown"));
        }

        [Test]
        public void FirstSubmissionFollowsTheNewestCompletedUpdate()
        {
            var history = new TimingHistory();
            var frames = new TimingHistory.Frames(history);
            frames.Update(0, 5, 9);
            history.Complete(new TimingHistory.Button { Captured = 10, Dispatched = 20, Scored = 21 });
            frames.Update(1, 19, 25);
            frames.Submit(0, 10, 11, 12, 27, 28);
            Assert.That(history.SlowestHit.Submitted, Is.Zero);
            frames.Update(2, 26, 29);
            frames.Submit(2, 29, 30, 31, 33, 34);
            frames.Update(0, 33, 35);
            frames.Submit(0, 35, 36, 37, 39, 40);
            Assert.That(history.SlowestHit.Submitted, Is.EqualTo(33));
            Assert.That(history.SlowestHit.Updated, Is.EqualTo(25));
            Assert.That(history.SlowestFrames[0].UpdateAge, Is.EqualTo(18));
            string report = history.Describe();
            Assert.That(report, Does.Contain("Age of update at submission"));
            Assert.That(report, Does.Contain("frame submitted"));
        }

        [Test]
        public void NeverAttributeAnOldPlayToANewSubmission()
        {
            var history = new TimingHistory();
            history.Complete(new TimingHistory.Button { Captured = 1, Dispatched = 2, Scored = 3 });
            var resumed = new TimingHistory.Frames(history);
            resumed.Update(0, 20, 22);
            resumed.Submit(0, 20, 21, 23, 25, 26);
            Assert.That(history.SlowestHit.Submitted, Is.Zero);
            Assert.That(history.SlowestHit.Updated, Is.Zero);
        }

        [Test]
        public void LateCallbackCannotClaimAnotherSoundAndOnlyTheFirstMixCounts()
        {
            var history = new TimingHistory();
            long previous = history.Request(1);
            long current = 0;
            for (int i = 0; i < TimingHistory.SoundCapacity; ++i)
                current = history.Request(30);
            history.Mixed(previous, 35);
            history.Complete(new TimingHistory.Button { Captured = 20, Dispatched = 60, Judged = 25, Scored = 63, Sound = current });
            Assert.That(history.SlowestHit.Requested, Is.EqualTo(30));
            Assert.That(history.SlowestHit.Mixed, Is.Zero);
            history.Mixed(current, 45);
            history.Mixed(current, 46);
            Assert.That(history.SlowestHit.Mixed, Is.EqualTo(45));
            Assert.That(history.SlowestHit.Judged, Is.EqualTo(25));
        }

        [Test]
        public void MissingOrOutOfOrderInputStampsDoNotProduceAnApparentHit()
        {
            var history = new TimingHistory();
            history.Complete(new TimingHistory.Button { Dispatched = 2, Scored = 3 });
            history.Complete(new TimingHistory.Button { Captured = 2, Dispatched = 1, Scored = 3 });
            history.Complete(new TimingHistory.Button { Captured = 1, Dispatched = 3, Scored = 2 });
            history.Complete(new TimingHistory.Button { Captured = 1, Dispatched = 2 });
            Assert.That(history.HasSamples, Is.False);
            Assert.That(history.SlowestHit.Captured, Is.Zero);
        }

        [Test]
        public void DropsOldInputsAndKeepsOnlyTheSlowestFrames()
        {
            var history = new TimingHistory();
            var frames = new TimingHistory.Frames(history);
            history.Complete(new TimingHistory.Button { Captured = 1, Dispatched = 99, Scored = 100 });
            for (int i = 0; i < TimingHistory.ButtonCapacity; ++i)
            {
                history.Complete(new TimingHistory.Button { Captured = 101, Dispatched = 102, Scored = 104 });
                long start = 1000L * (i + 1);
                frames.Submit(1, start, start + 1, start + 2, start + 3, start + 4 + i);
            }
            Assert.That(history.SlowestHit.Captured, Is.EqualTo(101));
            Assert.That(history.SlowestFrames, Has.Length.EqualTo(3));
            Assert.That(history.SlowestFrames[0].Duration, Is.GreaterThanOrEqualTo(history.SlowestFrames[1].Duration));
        }

        [Test]
        [Explicit("Offline cost of frame markers without rendering, mixing or input")]
        public void MeasureFrameMarkers()
        {
            const int batches = 200;
            const int frames = 1000;
            var samples = new double[2, batches];
            var off = new GameplayTimeline(LatencyMode.Stock, default, default);
            var on = new GameplayTimeline(LatencyMode.Stock, default, default, new TimingHistory());
            for (int i = -20; i < batches; ++i)
            {
                for (int j = 0; j < 2; ++j)
                {
                    int mode = (i & 1) ^ j;
                    var play = mode == 0 ? off : on;
                    long allocated = GC.GetAllocatedBytesForCurrentThread();
                    long start = Stopwatch.GetTimestamp();
                    for (int k = 0; k < frames; k++)
                        mark(play, k % 3);
                    var duration = Stopwatch.GetElapsedTime(start);
                    long bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
                    if (i < 0) continue;
                    Assert.That(bytes, Is.Zero);
                    samples[mode, i] = duration.TotalNanoseconds / frames;
                }
            }

            for (int mode = 0; mode < 2; ++mode)
            {
                var row = new double[batches];
                for (int i = 0; i < batches; ++i)
                    row[i] = samples[mode, i];
                Array.Sort(row);
                TestContext.Out.WriteLine($"markers={mode} ns/frame batch median={(row[99] + row[100]) / 2:F1} p99={row[197]:F1} max={row[^1]:F1}");
            }

            static void mark(GameplayTimeline play, int index)
            {
                var markers = play.Frames;
                markers?.Update(index, Stopwatch.GetTimestamp(), Stopwatch.GetTimestamp());
                markers?.Submit(index, Stopwatch.GetTimestamp(), Stopwatch.GetTimestamp(), Stopwatch.GetTimestamp(),
                    Stopwatch.GetTimestamp(), Stopwatch.GetTimestamp());
            }
        }

        [Test]
        public void RecordingReusesStorage()
        {
            var history = new TimingHistory();
            var frames = new TimingHistory.Frames(history);
            append(1);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 2; i <= 10000; ++i) append(i);
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.That(bytes, Is.Zero);

            void append(int i)
            {
                long start = Stopwatch.Frequency + i * 10L;
                frames.Update(1, start, start + 2);
                frames.Submit(1, start, start + 1, start + 2, start + 3, start + 4);
                long id = history.Request(start + 1);
                history.Mixed(id, start + 2);
                history.Complete(new TimingHistory.Button { Captured = start, Dispatched = start + 1, Scored = start + 3, Sound = id });
            }
        }
    }
}
