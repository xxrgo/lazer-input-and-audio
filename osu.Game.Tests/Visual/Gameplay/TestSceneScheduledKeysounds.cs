// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using NUnit.Framework;
using osu.Framework.Allocation;
using osu.Framework.Audio.Sample;
using osu.Framework.Bindables;
using osu.Framework.Graphics;
using osu.Framework.Latency;
using osu.Framework.Testing;
using osu.Framework.Timing;
using osu.Game.Audio;
using osu.Game.Beatmaps;
using osu.Game.Beatmaps.ControlPoints;
using osu.Game.Rulesets;
using osu.Game.Rulesets.Mania;
using osu.Game.Rulesets.Mania.Beatmaps;
using osu.Game.Rulesets.Mania.Mods;
using osu.Game.Rulesets.Mania.Objects;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects.Drawables;
using osu.Game.Rulesets.Osu;
using osu.Game.Rulesets.Osu.Beatmaps;
using osu.Game.Rulesets.Osu.Mods;
using osu.Game.Rulesets.Osu.Objects;
using osu.Game.Rulesets.UI;
using osu.Game.Screens.Play;
using osu.Game.Skinning;
using osuTK;

namespace osu.Game.Tests.Visual.Gameplay
{
    [HeadlessTest]
    [NonParallelizable]
    public partial class TestSceneScheduledKeysounds : OsuTestScene
    {
        [Resolved]
        private ISkinSource skin { get; set; } = null!;

        [TestCase(true, false, true)]
        [TestCase(true, true, true)]
        [TestCase(false, false, true)]
        [TestCase(false, true, true)]
        [TestCase(true, false, false)]
        [TestCase(false, false, false)]
        public void TestAutoplayLayers(bool mania, bool cinema, bool automatic)
        {
            var clock = new ManualClock { IsRunning = true, Rate = 1, CurrentTime = 975 };
            var disabler = new PlaybackDisabler();
            var starts = new List<long>();
            GameplayState gameplay = null!;
            DrawableRuleset drawable = null!;
            DrawableHitObject owner = null!;
            PausableSkinnableSound sound = null!;

            AddStep("load layered note with generated replay", () =>
            {
                Ruleset ruleset = mania ? new ManiaRuleset() : new OsuRuleset();
                IBeatmap beatmap = mania
                    ? new ManiaBeatmap(new StageDefinition(1)) { HitObjects = { new Note { StartTime = 1000 } } }
                    : new OsuBeatmap { HitObjects = { new HitCircle { StartTime = 1000, Position = new Vector2(256, 192) } } };
                beatmap.BeatmapInfo.Ruleset = ruleset.RulesetInfo;
                beatmap.ControlPointInfo.Add(0, new TimingControlPoint());
                var note = beatmap.HitObjects.Single();
                note.Samples = [new HitSampleInfo(HitSampleInfo.HIT_NORMAL), new HitSampleInfo(HitSampleInfo.HIT_CLAP)];
                note.ApplyDefaults(beatmap.ControlPointInfo, beatmap.Difficulty);

                ModAutoplay generator = (mania, cinema) switch
                {
                    (true, true) => new ManiaModCinema(),
                    (true, false) => new ManiaModAutoplay(),
                    (false, true) => new OsuModCinema(),
                    (false, false) => new OsuModAutoplay(),
                };

                Mod[] mods = automatic ? [generator] : [];
                var score = generator.CreateScoreFromReplayData(beatmap, mods);

                // Cover both ReplayPlayer and an independently attached replay.
                gameplay = new GameplayState(beatmap, ruleset, mods, cinema ? null : score);
                drawable = ruleset.CreateDrawableRulesetWith(beatmap, mods);
                Child = new DependencyProvidingContainer
                {
                    RelativeSizeAxes = Axes.Both,
                    Clock = new FramedClock(clock),
                    CachedDependencies =
                    [
                        (typeof(GameplayState), gameplay),
                        (typeof(ISamplePlaybackDisabler), disabler)
                    ],
                    Child = new SkinProvidingContainer(new RecordingSkin(skin, starts)) { Child = drawable }
                };
                drawable.SetReplayScore(score);
            });

            AddUntilStep("wait for frame-stable sample layers", () =>
            {
                if (drawable.FrameStableClock.CurrentTime != clock.CurrentTime)
                    return false;

                owner = drawable.ChildrenOfType<DrawableHitObject>().SingleOrDefault(h => h.HitObject == gameplay.Beatmap.HitObjects[0])!;
                sound = owner?.ChildrenOfType<PausableSkinnableSound>().SingleOrDefault(s => s.Samples.Length == 2)!;
                return sound?.CanSchedule == true;
            });

            AddStep("schedule, pause, retry and consume", () =>
            {
                var originalMode = LatencyLab.Mode;
                var originalDevice = OutputTimeline.Device;
                try
                {
                    Assert.That(LatencyLab.Select(LatencyMode.Stock), Is.True);
                    OutputTimeline.SetDevice(createOutput());
                    sound.UpdateSubTree();
                    Assert.That(starts, Is.Empty);
                    Assert.That(LatencyLab.Select(LatencyMode.ScheduleKeysounds), Is.True);
                    OutputTimeline.SetDevice(createOutput());
                    sound.UpdateSubTree();
                    if (!automatic)
                    {
                        Assert.That(starts, Is.Empty);
                        owner.PlaySamples();
                        Assert.That(starts, Is.EqualTo(new long[] { 0, 0 }));
                        return;
                    }

                    Assert.That(starts, Has.Count.EqualTo(2));
                    Assert.That(starts[0], Is.Positive);
                    Assert.That(starts[1], Is.EqualTo(starts[0]));
                    Assert.That(sound.IsPlaying, Is.True);
                    Assert.That(gameplay.LastPlayedSamples.Value, Is.Null);
                    sound.UpdateSubTree();
                    Assert.That(starts, Has.Count.EqualTo(2));
                    disabler.Disabled.Value = true;
                    Assert.That(sound.IsPlaying, Is.False);
                    Assert.That(sound.RequestedPlaying, Is.False);
                    sound.UpdateSubTree();
                    Assert.That(starts, Has.Count.EqualTo(2));

                    disabler.Disabled.Value = false;
                    OutputTimeline.SetDevice(createOutput());
                    sound.UpdateSubTree();
                    Assert.That(starts, Has.Count.EqualTo(4));
                    Assert.That(starts[2], Is.Positive);
                    Assert.That(starts[3], Is.EqualTo(starts[2]));
                    owner.PlaySamples();
                    Assert.That(gameplay.LastPlayedSamples.Value, Is.SameAs(sound.Samples));
                    Assert.That(starts, Has.Count.EqualTo(4));
                    owner.PlaySamples();
                    Assert.That(starts.Skip(4), Is.EqualTo(new long[] { 0, 0 }));
                }
                finally
                {
                    OutputTimeline.SetDevice(originalDevice);
                    LatencyLab.Select(originalMode);
                }
            });
        }

        [Test]
        public void SeekAndRetryCancelPendingVoices()
        {
            var starts = new List<long>();
            PausableSkinnableSound sound = null!;
            GameplayClockContainer gameplayClock = null!;
            AddStep("load virtual sample", () =>
            {
                var display = new ManualClock { IsRunning = true, Rate = 1, CurrentTime = 975 };
                gameplayClock = new GameplayClockContainer(new StopwatchClock(), false, false);
                Child = new DependencyProvidingContainer
                {
                    Clock = new FramedClock(display),
                    RelativeSizeAxes = Axes.Both,
                    CachedDependencies = [(typeof(GameplayClockContainer), gameplayClock)],
                    Children =
                    [
                        gameplayClock,
                        new SkinProvidingContainer(new RecordingSkin(skin, starts))
                        {
                            Child = sound = new PausableSkinnableSound(new HitSampleInfo(HitSampleInfo.HIT_NORMAL))
                        }
                    ]
                };
                gameplayClock.Start();
            });
            AddUntilStep("sample ready", () => sound.CanSchedule && gameplayClock.IsRunning);
            AddStep("seek before mix and retry", () =>
            {
                var original = OutputTimeline.Device;
                try
                {
                    gameplayClock.Seek(975);
                    OutputTimeline.SetDevice(createOutput());
                    Assert.That(sound.TryScheduleSample(1000), Is.True);
                    Assert.That(starts, Has.Count.EqualTo(1));
                    gameplayClock.Seek(2000);
                    Assert.That(sound.RequestedPlaying, Is.False);
                    Assert.That(sound.IsPlaying, Is.False);
                    Assert.That(sound.ConsumeScheduledSample(), Is.False);

                    gameplayClock.Seek(975);
                    OutputTimeline.SetDevice(createOutput());
                    Assert.That(sound.TryScheduleSample(1000), Is.True);
                    Assert.That(starts, Has.Count.EqualTo(2));
                    gameplayClock.Reset(0, true);
                    Assert.That(sound.RequestedPlaying, Is.False);
                    Assert.That(sound.ConsumeScheduledSample(), Is.False);
                    sound.Play();
                    Assert.That(starts, Has.Count.EqualTo(3));
                    Assert.That(starts.Last(), Is.Zero);
                }
                finally
                {
                    OutputTimeline.SetDevice(original);
                }
            });
        }

        private static OutputTimeline createOutput()
        {
            var output = new OutputTimeline(48000, 2);
            long now = Stopwatch.GetTimestamp();
            const int bytes = 480 * 2 * sizeof(float);
            for (int i = 127; i >= 0; i--)
                output.Submit(now - i * Stopwatch.Frequency / 100, bytes, bytes);
            return output;
        }

        private class RecordingSkin(ISkin skin, List<long> starts) : SkinTransformer(skin)
        {
            public override ISample GetSample(ISampleInfo sampleInfo) =>
                sampleInfo is HitSampleInfo ? new SampleVirtual { OnPlay = _ => starts.Add(SampleTiming.Target) } : new SampleVirtual();
        }

        private class PlaybackDisabler : ISamplePlaybackDisabler
        {
            public readonly Bindable<bool> Disabled = new Bindable<bool>();
            public IBindable<bool> SamplePlaybackDisabled => Disabled;
        }
    }
}
