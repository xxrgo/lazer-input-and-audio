// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using System.Linq;
using NUnit.Framework;
using osu.Framework;
using osu.Framework.Latency;
using osu.Framework.Testing;
using osu.Game.Configuration;

namespace osu.Game.Tests.NonVisual
{
    [TestFixture]
    [NonParallelizable]
    public class BlindComparisonTest
    {
        private TemporaryNativeStorage storage = null!;
        private OsuConfigManager config = null!;
        private LatencyProfiles profiles = null!;

        [SetUp]
        public void SetUp()
        {
            storage = new TemporaryNativeStorage(Guid.NewGuid().ToString("N"));
            config = new OsuConfigManager(storage);
            profiles = new LatencyProfiles(config, RuntimeInfo.Platform.Windows);
        }

        [TearDown]
        public void TearDown()
        {
            LatencyLab.PlaybackActive = false;
            LatencyLab.Configure(LatencyMode.Stock);
            config.Dispose();
            storage.Dispose();
        }

        [TestCase(false)]
        [TestCase(true)]
        public void HiddenModesNeverBecomeSavedSettings(bool stock)
        {
            const LatencyMode mix = LatencyMode.EventTime | LatencyMode.IndependentJudgement | LatencyMode.DirectHitsounds;
            profiles.Select(mix);
            if (stock) profiles.Compare();
            LatencyMode original = profiles.Selected;
            config.SetValue(OsuSetting.RecordFrameTimings, true);
            var test = profiles.BeginBlindTest()!;
            Assert.That(profiles.BeginBlindTest(), Is.Null);
            Assert.That(test.Vote(BlindChoice.First), Is.False);
            Assert.That(test.StartSample(), Is.True);
            Assert.That(test.StartSample(), Is.False);
            var first = LatencyLab.Mode;
            Assert.That(first, Is.AnyOf(LatencyMode.Stock, mix));

            var player = new object();
            profiles.Enter(player);
            profiles.Select(LatencyMode.AsioOutput);
            profiles.SelectAsio("Unwanted driver", 64, 2);
            profiles.Compare();
            Assert.That(profiles.AsioDevice, Is.Empty);
            Assert.That(profiles.History, Is.Null);
            Assert.That(profiles.Selected, Is.EqualTo(original));
            Assert.That(profiles.Saved, Is.EqualTo(mix));
            Assert.That(LatencyLab.Mode, Is.EqualTo(first));
            Assert.That(test.FinishSample(true), Is.False);
            Assert.That(test.StartSample(), Is.False);
            profiles.Leave(player);
            Assert.That(test.FinishSample(false), Is.True);
            Assert.That(test.Stage, Is.EqualTo(BlindStage.First));
            Assert.That(test.StartSample(), Is.True);
            Assert.That(LatencyLab.Mode, Is.EqualTo(first));
            Assert.That(test.FinishSample(true), Is.True);
            Assert.That(test.Stage, Is.EqualTo(BlindStage.Second));
            Assert.That(test.FinishSample(true), Is.False);
            Assert.That(test.Vote(BlindChoice.Second), Is.False);
            Assert.That(test.StartSample(), Is.True);
            Assert.That(LatencyLab.Mode, Is.EqualTo(first == mix ? LatencyMode.Stock : mix));
            test.Dispose();
            Assert.That(profiles.BlindTesting, Is.False);
            Assert.That(test.StartSample(), Is.False);
            Assert.That(LatencyLab.Mode, Is.EqualTo(original));
            Assert.That(profiles.LastTiming, Is.Null);
            Assert.That(config.Get<bool>(OsuSetting.RecordFrameTimings), Is.True);
            Assert.That(config.Get<int>(OsuSetting.InputTimingSelection), Is.EqualTo((int)(original & ~LatencyMode.DirectHitsounds)));
            Assert.That(config.Get<int>(OsuSetting.InputTimingExtraSelection), Is.EqualTo((int)(original & LatencyMode.DirectHitsounds)));
            profiles.Compare();
            Assert.That(profiles.Selected, Is.EqualTo(stock ? mix : LatencyMode.Stock));
        }

        [Test]
        public void CounterbalancedPairsHideTheResultUntilTheLastVote()
        {
            const LatencyMode mix = LatencyMode.EventTime;
            profiles.Select(mix);
            using var test = profiles.BeginBlindTest()!;
            int firstMix = 0;

            for (int round = 1; round <= BlindComparison.Rounds; round++)
            {
                Assert.That(test.Round, Is.EqualTo(round));
                Assert.That(test.Result, Is.Null);
                Assert.That(test.StartSample(), Is.True);
                bool bFirst = LatencyLab.Mode == mix;
                if (bFirst) firstMix++;
                test.FinishSample(true);
                Assert.That(test.StartSample(), Is.True);
                Assert.That(LatencyLab.Mode == mix, Is.Not.EqualTo(bFirst));
                test.FinishSample(true);
                Assert.That(test.Stage, Is.EqualTo(BlindStage.Vote));
                Assert.That(test.StartSample(), Is.False);
                Assert.That(test.Result, Is.Null);
                bool pickMix = round < 4;
                var pick = pickMix == bFirst ? BlindChoice.First : BlindChoice.Second;
                Assert.That(test.Vote(round == 5 ? BlindChoice.Same : pick), Is.True);
                Assert.That(test.Vote(BlindChoice.First), Is.False);
            }

            Assert.That(firstMix, Is.InRange(2, 3));
            Assert.That(test.Result!.Count(r => r.MixFirst), Is.EqualTo(firstMix));
            Assert.That(test.Result!.Select(r => r.PreferredMix), Is.EqualTo(new bool?[] { true, true, true, false, null }));
            Assert.That(test.StartSample(), Is.False);
            Assert.That(LatencyLab.Mode, Is.EqualTo(mix));
            Assert.That(profiles.BlindTesting, Is.False);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AudioDevicesStayFixedEvenWithAllSelected(bool stock)
        {
            var all = profiles.Presets.Single(x => x.Value.StartsWith("All except", StringComparison.Ordinal)).Key;
            profiles.Select(all | LatencyMode.AsioOutput | LatencyMode.NegotiateOutput);
            if (stock) profiles.Compare();
            const LatencyMode output = LatencyMode.AudioBuffer | LatencyMode.AsioOutput | LatencyMode.NegotiateOutput;
            var expected = profiles.Selected & output;
            var saved = profiles.Saved;
            using var test = profiles.BeginBlindTest()!;
            Assert.That(test.StartSample(), Is.True);
            var first = LatencyLab.Mode;
            Assert.That(first & output, Is.EqualTo(expected));
            test.FinishSample(true);
            Assert.That(test.StartSample(), Is.True);
            Assert.That(LatencyLab.Mode & output, Is.EqualTo(expected));
            Assert.That(first ^ LatencyLab.Mode, Is.EqualTo(saved & ~output));
            test.FinishSample(true);
            Assert.That(test.RepeatPair(), Is.True);
            Assert.That(test.StartSample(), Is.True);
            Assert.That(LatencyLab.Mode, Is.EqualTo(first));
            test.Dispose();
            Assert.That(profiles.Saved, Is.EqualTo(saved));
            Assert.That(LatencyLab.Mode, Is.EqualTo(profiles.Selected));
        }

        [Test]
        public void RejectEmptyOrBusyTestsAndIgnoreStaleCallbacks()
        {
            foreach (var option in new[] { LatencyMode.AudioBuffer, LatencyMode.AsioOutput, LatencyMode.NegotiateOutput,
                                           LatencyMode.ScheduleKeysounds, LatencyMode.DirectHitsounds, LatencyMode.HoldClockOnGap })
            {
                profiles.Select(option);
                Assert.That(profiles.BeginBlindTest(), Is.Null);
            }
            profiles.Select(LatencyMode.WakeOnInput);
            profiles.Enter(this);
            Assert.That(profiles.BeginBlindTest(), Is.Null);
            profiles.Leave(this);
            var old = profiles.BeginBlindTest()!;
            old.StartSample();
            old.Dispose();
            using var current = profiles.BeginBlindTest()!;
            Assert.That(current.StartSample(), Is.True);
            var mode = LatencyLab.Mode;
            old.Dispose();
            Assert.That(old.StartSample(), Is.False);
            Assert.That(old.FinishSample(true), Is.False);
            Assert.That(profiles.BlindTesting, Is.True);
            Assert.That(LatencyLab.Mode, Is.EqualTo(mode));
        }
    }
}
