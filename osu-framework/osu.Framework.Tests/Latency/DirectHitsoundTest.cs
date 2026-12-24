// Licensed under the MIT Licence. See LICENCE at the repository root.

using System.Diagnostics;
using System.Threading;
using NUnit.Framework;
using osu.Framework.Audio.Sample;
using osu.Framework.Input.StateChanges;
using osu.Framework.Latency;
using osuTK;
using osuTK.Input;

namespace osu.Framework.Tests.Latency
{
    [TestFixture]
    [NonParallelizable]
    public class DirectHitsoundTest
    {
        private readonly long start = Stopwatch.Frequency;
        private GameplayTimeline play = null!;
        private GameplayTimeline.JudgementWorker<DirectHitsound> worker = null!;
        private DirectHitsound sound = null!;
        private int starts;

        [SetUp]
        public void SetUp()
        {
            play = new GameplayTimeline(LatencyMode.IndependentJudgement | LatencyMode.DirectHitsounds, Vector2.Zero, new Vector2(640, 480));
            play.Clock.Anchor(start, 1000, 1);
            worker = new GameplayTimeline.JudgementWorker<DirectHitsound>(play, static s => s);
            starts = 0;
            sound = prepare();
        }

        private DirectHitsound prepare()
        {
            var sample = new SampleVirtual { OnPlay = _ => Interlocked.Increment(ref starts) };
            return new DirectHitsound([sample.GetChannel()]);
        }

        [TearDown]
        public void TearDown()
        {
            play.Close();
            SampleTiming.Wake.Reset();
        }

        private void waitForAnswer() => Assert.That(SpinWait.SpinUntil(() => worker.Ready, 5000), Is.True);

        [TestCase(true)]
        [TestCase(false)]
        public void WithdrawalStopsQueuedSoundsAndDoesNotRearmOldInput(bool detached)
        {
            worker.Publish((_, results) => results[0] = sound);
            play.Enqueue(new KeyboardKeyInput(Key.Z, true), InputOrigin.Keyboard, start);
            waitForAnswer();
            Assert.That(starts, Is.EqualTo(1));
            if (detached) play.Drain();
            worker.Publish(null);
            Assert.That(sound.Cancelled, Is.True);

            var fresh = prepare();
            worker.Publish((_, results) => results[0] = fresh);
            play.Enqueue(new KeyboardKeyInput(Key.Z, false), InputOrigin.Keyboard, start + 1);
            waitForAnswer();
            Assert.That(starts, Is.EqualTo(1));
        }

        [Test]
        public void EarlierMotionWithdrawsTheOldTargetWithoutStartingAnotherVoice()
        {
            var other = prepare();
            worker.Publish((buttons, results) => results[0] = buttons[0].Position.X == 0 ? sound : other);
            play.Enqueue(new KeyboardKeyInput(Key.Z, true), InputOrigin.Keyboard, start + 2);
            waitForAnswer();
            play.Enqueue(new MousePositionAbsoluteInput { Position = new Vector2(200) }, InputOrigin.Pen, start + 2);
            waitForAnswer();
            Assert.That(sound.Cancelled, Is.True);
            Assert.That(starts, Is.EqualTo(1));
            Assert.That(other.Ticks, Is.Zero);
        }

        [Test]
        public void ReplacedClockAndUnpublishedInputsStayWithDispatch()
        {
            play.Enqueue(new KeyboardKeyInput(Key.Z, true), InputOrigin.Keyboard, start);
            worker.Publish((_, results) => results[0] = sound);
            play.Enqueue(new KeyboardKeyInput(Key.Z, false), InputOrigin.Keyboard, start + 1);
            waitForAnswer();
            Assert.That(starts, Is.Zero);

            play.Drain();
            play.Clock.Anchor(start + 4, 1200, 1.5);
            worker.Publish((_, results) => results[0] = sound);
            play.Enqueue(new KeyboardKeyInput(Key.X, true), InputOrigin.Keyboard, start + 3);
            waitForAnswer();
            Assert.That(starts, Is.Zero);
        }

        [Test]
        public void DispatchOvertakingTheWorkerCannotTriggerALateSound()
        {
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            worker.Publish((_, results) =>
            {
                entered.Set();
                release.Wait(5000);
                results[0] = sound;
            });
            play.Enqueue(new KeyboardKeyInput(Key.Z, true), InputOrigin.Keyboard, start);
            try
            {
                Assert.That(entered.Wait(5000), Is.True);
                play.Drain();
                Assert.That(sound.Consume(), Is.False);
            }
            finally
            {
                release.Set();
            }

            worker.Publish((_, _) => { });
            play.Enqueue(new KeyboardKeyInput(Key.Z, false), InputOrigin.Keyboard, start + 1);
            waitForAnswer();
            Assert.That(starts, Is.Zero);
        }

        [Test]
        public void HandoffBeforeAdoptionStopsTheVoice()
        {
            worker.Publish((_, results) => results[0] = sound);
            play.Enqueue(new KeyboardKeyInput(Key.Z, true), InputOrigin.Keyboard, start);
            waitForAnswer();
            play.Drain();
            play.Close();
            Assert.That(sound.Cancelled, Is.True);
            Assert.That(sound.Consume(), Is.False);
        }
    }
}
