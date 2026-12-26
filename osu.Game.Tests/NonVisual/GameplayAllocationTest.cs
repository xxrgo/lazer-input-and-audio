// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using NUnit.Framework;
using osu.Framework.Allocation;
using osu.Framework.Audio.Sample;
using osu.Framework.Bindables;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Input;
using osu.Framework.Input.StateChanges;
using osu.Framework.Testing;
using osu.Framework.Timing;
using osu.Game.Audio;
using osu.Game.Beatmaps;
using osu.Game.Graphics.Sprites;
using osu.Game.Graphics.UserInterface;
using osu.Game.Rulesets.Mania;
using osu.Game.Rulesets.Mania.Beatmaps;
using osu.Game.Rulesets.Mania.Objects;
using osu.Game.Rulesets.Osu;
using osu.Game.Rulesets.Osu.Beatmaps;
using osu.Game.Rulesets.Osu.Objects;
using osu.Game.Rulesets.Osu.Objects.Drawables;
using osu.Game.Rulesets.Osu.Replays;
using osu.Game.Rulesets.Osu.Skinning.Argon;
using osu.Game.Rulesets.Osu.Skinning.Default;
using osu.Game.Rulesets.Osu.UI;
using osu.Game.Rulesets.Scoring;
using osu.Game.Rulesets.UI;
using osu.Game.Scoring;
using osu.Game.Skinning;
using osu.Game.Tests.Visual;
using osu.Game.Utils;
using osuTK;
using Key = osuTK.Input.Key;

namespace osu.Game.Tests.NonVisual
{
    // Synchronous update-thread allocations only. The headless host, draw, audio mixing,
    // input capture and frame scheduling are outside the simulated loop.
    [HeadlessTest]
    [NonParallelizable]
    public partial class GameplayAllocationTest : OsuTestScene
    {
        private const int initial_time = 900;
        private const int measurement_start = 2000;
        private const int measured_seconds = 2;
        private const int end_time = measurement_start + measured_seconds * 1000;

        [Resolved]
        private ISkinSource skin { get; set; } = null!;

        public enum Workload
        {
            SpinnerDefault,
            SpinnerArgon,
            DenseCircles,
            CircleReplay,
            ManiaChordsAndHolds
        }

        [Test]
        [Explicit("Simulated gameplay allocation measurement")]
        public void Gameplay([Values] Workload workload, [Values(1000, 4000, 8000)] int hz)
        {
            var clock = new ManualClock { CurrentTime = initial_time, Rate = 1, IsRunning = true };
            var map = createMap(workload);
            DrawableRuleset drawable = null!;
            ScoreProcessor processor = null!;
            SilentSkin samples = null!;
            Container scene = null!;

            AddStep("load synthetic map", () =>
            {
                Ruleset.Value = map.BeatmapInfo.Ruleset;
                var ruleset = Ruleset.Value.CreateInstance();
                foreach (var obj in map.HitObjects)
                {
                    obj.Samples = [new HitSampleInfo(HitSampleInfo.HIT_NORMAL)];
                    obj.ApplyDefaults(map.ControlPointInfo, map.Difficulty);
                }

                drawable = ruleset.CreateDrawableRulesetWith(map);
                processor = ruleset.CreateScoreProcessor();
                processor.ApplyBeatmap(map);
                drawable.NewResult += processor.ApplyResult;
                drawable.RevertResult += processor.RevertResult;
                samples = new SilentSkin(skin, workload);
                Child = scene = new Container
                {
                    Clock = new FramedClock(clock),
                    RelativeSizeAxes = Axes.Both,
                    Children = [processor, new SkinProvidingContainer(samples) { Child = drawable }]
                };
            });
            AddUntilStep("objects active", () => drawable.Playfield.AllHitObjects.Any() && drawable.FrameStableClock.CurrentTime == initial_time);
            AddStep("measure and verify play", () =>
            {
                var dispatch = prepareInput(workload, hz, map, drawable);
                var bytes = measure(workload.ToString(), hz, clock, scene, dispatch);

                Assert.That(drawable.FrameStableClock.CurrentTime, Is.EqualTo(end_time));

                // Let the score processor see the last result and flush scheduled samples.
                clock.CurrentTime++;
                scene.UpdateSubTree();
                Assert.That(processor.HasCompleted.Value, Is.True);
                Assert.That(processor.Statistics, Is.EquivalentTo(processor.MaximumStatistics));
                Assert.That(processor.TotalScore.Value, Is.EqualTo(processor.MaximumTotalScore));
                Assert.That(processor.Combo.Value, Is.EqualTo(processor.MaximumCombo));
                Assert.That(processor.Accuracy.Value, Is.EqualTo(1));
                int emptyTaps = map.HitObjects.OfType<Note>().Count(n => n.Column == 3);
                Assert.That(samples.NormalStarts, Is.EqualTo(map.HitObjects.Count + emptyTaps));

                if (map.HitObjects[0] is Spinner)
                    measureSpinnerDisplay(drawable.ChildrenOfType<DrawableSpinner>().Single(), workload, hz);

                report(workload.ToString(), hz, "total", bytes.update + bytes.input);
                report(workload.ToString(), hz, dispatch == null ? "subtree-including-replay" : "subtree", bytes.update);
                if (dispatch != null)
                    report(workload.ToString(), hz, "direct-input", bytes.input);

                TestContext.Out.WriteLine($"judgements={processor.JudgedHits} score={processor.TotalScore.Value} combo={processor.Combo.Value} hitnormal_starts={samples.NormalStarts}");
            });
        }

        private static void measureSpinnerDisplay(DrawableSpinner spinner, Workload workload, int hz)
        {
            Assert.That(spinner.Body.Drawable, Is.TypeOf(workload == Workload.SpinnerArgon ? typeof(ArgonSpinner) : typeof(DefaultSpinner)));
            double speed = spinner.SpinsPerMinute.Value;
            Assert.That(speed, Is.InRange(350d, 430d));
            string expected = Math.Truncate(speed).ToString("#0");
            var text = spinner.Body.ChildrenOfType<OsuSpriteText>().Single(t => t.Text.ToString() == expected);

            // Separate probe after scoring. Drive the real skin's speed binding without
            // advancing the disc, input or clock. Only 20 visible changes per second.
            var source = new BindableDouble { BindTarget = spinner.SpinsPerMinute };
            source.Value = 360;
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 1; i <= hz * measured_seconds; i++)
                source.Value = 360 + i * 20d / hz;
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.That(text.Text.ToString(), Is.EqualTo((360 + 20 * measured_seconds).ToString("#0")));
            source.Value = speed;
            source.UnbindAll();
            report(workload.ToString(), hz, "isolated-spm-binding-and-text", allocated);
        }

        [Test]
        [Explicit("Isolated rolling accuracy counter allocation measurement")]
        public void AccuracyCounter([Values(1000, 4000, 8000)] int hz)
        {
            var clock = new ManualClock { CurrentTime = initial_time, Rate = 1, IsRunning = true };
            PercentageCounter counter = null!;
            AddStep("load rolling counter", () => Child = counter = new PercentageCounter { Clock = new FramedClock(clock) });
            AddStep("measure counter animation", () =>
            {
                var bytes = measure(nameof(AccuracyCounter), hz, clock, counter, time =>
                {
                    if (time % 250 == 0 && time < end_time)
                        counter.Current.Value = time % 500 == 0 ? 0.995 : 0.999;
                });

                Assert.That(counter.DisplayedCount, Is.InRange(0.995, 0.999));
                Assert.That(((OsuSpriteText)counter.DrawableCount).Text.ToString(), Is.EqualTo(counter.DisplayedCount.FormatAccuracy().ToString()));
                report(nameof(AccuracyCounter), hz, "animation-and-text", bytes.update);
                report(nameof(AccuracyCounter), hz, "target-changes", bytes.input);
            });
        }

        private static IBeatmap createMap(Workload workload)
        {
            if (workload == Workload.ManiaChordsAndHolds)
            {
                var mania = new ManiaBeatmap(new StageDefinition(4)) { BeatmapInfo = { Ruleset = new ManiaRuleset().RulesetInfo } };
                for (int time = 1000; time < end_time; time += 125)
                {
                    if (time % 500 == 0)
                        mania.HitObjects.Add(new HoldNote { Column = 0, StartTime = time, Duration = 350 });

                    mania.HitObjects.Add(new Note { Column = 1, StartTime = time });
                    mania.HitObjects.Add(new Note { Column = 2, StartTime = time });
                    if (time % 500 == 0)
                        mania.HitObjects.Add(new Note { Column = 3, StartTime = time });
                }

                return mania;
            }

            var osu = new OsuBeatmap { BeatmapInfo = { Ruleset = new OsuRuleset().RulesetInfo } };
            if (workload is Workload.SpinnerDefault or Workload.SpinnerArgon)
                osu.HitObjects.Add(new Spinner { StartTime = 1000, EndTime = end_time, Position = new Vector2(256, 192) });
            else
            {
                for (int time = 1000; time < end_time; time += 50)
                    osu.HitObjects.Add(new HitCircle { StartTime = time, Position = new Vector2(time % 100 == 0 ? 156 : 356, 192) });
            }

            return osu;
        }

        private static Action<double>? prepareInput(Workload workload, int hz, IBeatmap map, DrawableRuleset drawable)
        {
            if (workload == Workload.CircleReplay)
            {
                var score = new Score();
                foreach (var circle in map.HitObjects.Cast<HitCircle>())
                {
                    score.Replay.Frames.Add(new OsuReplayFrame(circle.StartTime - 5, circle.StackedPosition));
                    score.Replay.Frames.Add(new OsuReplayFrame(circle.StartTime, circle.StackedPosition, OsuAction.LeftButton));
                    score.Replay.Frames.Add(new OsuReplayFrame(circle.StartTime + 15, circle.StackedPosition));
                }

                drawable.SetReplayScore(score);
                return null;
            }

            PassThroughInputManager input = drawable is DrawableOsuRuleset osu ? osu.KeyBindingInputManager : drawable.ChildrenOfType<ManiaInputManager>().First();
            input.UseParentInput = false;
            var events = new List<(double time, IInput input)>();
            Key[] keys = [Key.D, Key.F, Key.J, Key.K];

            void press(Key key, double time, double duration = 15)
            {
                events.Add((time, new KeyboardKeyInput(key, true)));
                events.Add((time + duration, new KeyboardKeyInput(key, false)));
            }

            void move(double time, Vector2 position) =>
                events.Add((time, new MousePositionAbsoluteInput { Position = drawable.Playfield.GamefieldToScreenSpace(position) }));

            foreach (var obj in map.HitObjects)
            {
                switch (obj)
                {
                    case Spinner spinner:
                        press(Key.Z, spinner.StartTime, spinner.Duration);
                        // One sample per update along the same varying-speed path at every rate.
                        for (int i = 0; i < spinner.Duration * hz / 1000; i++)
                        {
                            double phase = Math.Tau * i / hz;
                            double angle = 6.5 * phase + 0.4 * Math.Sin(phase);
                            move(spinner.StartTime + i * 1000d / hz, spinner.Position + 100 * new Vector2((float)Math.Cos(angle), (float)Math.Sin(angle)));
                        }

                        break;

                    case HitCircle circle:
                        move(circle.StartTime - 5, circle.StackedPosition);
                        press(Key.Z, circle.StartTime);
                        break;

                    case HoldNote hold:
                        press(keys[hold.Column], hold.StartTime, hold.Duration);
                        break;

                    case Note note:
                        press(keys[note.Column], note.StartTime);
                        // Outside both miss windows, exercise the column's fallback keysound lookup.
                        if (note.Column == 3)
                            press(keys[note.Column], note.StartTime + 250);
                        break;
                }
            }

            var pending = new Queue<(double time, IInput input)>(events.OrderBy(e => e.time));
            return time =>
            {
                while (pending.TryPeek(out var next) && next.time <= time)
                    pending.Dequeue().input.Apply(input.CurrentState, input);
            };
        }

        private static (long update, long input) measure(string workload, int hz, ManualClock clock, Drawable scene, Action<double>? dispatch)
        {
            long update = 0;
            long input = 0;
            var durations = new long[measured_seconds * hz];
            int n = 0;
            TimeSpan pauses = default;
            int stepsPerMs = hz / 1000;
            for (int i = 1; i <= (end_time - initial_time) * stepsPerMs; i++)
            {
                clock.CurrentTime = initial_time + (double)i / stepsPerMs;
                if (clock.CurrentTime == measurement_start)
                    pauses = GC.GetTotalPauseDuration();

                long start = Stopwatch.GetTimestamp();
                long before = GC.GetAllocatedBytesForCurrentThread();
                scene.UpdateSubTree();
                long afterUpdate = GC.GetAllocatedBytesForCurrentThread();
                dispatch?.Invoke(clock.CurrentTime);
                long afterInput = GC.GetAllocatedBytesForCurrentThread();
                long elapsed = Stopwatch.GetTimestamp() - start;

                // Count [2000, 4000) ms so the sample covers complete tap cycles.
                // Still execute the final release and spinner judgement for verification.
                if (clock.CurrentTime < measurement_start || clock.CurrentTime >= end_time)
                    continue;

                update += afterUpdate - before;
                input += afterInput - afterUpdate;
                durations[n++] = elapsed;
                if (n == durations.Length)
                    pauses = GC.GetTotalPauseDuration() - pauses;
            }

            Assert.That(n, Is.EqualTo(durations.Length));
            Array.Sort(durations);
            double us(double ticks) => ticks * 1000000 / Stopwatch.Frequency;
            double median = 0.5 * (durations[n / 2 - 1] + durations[n / 2]);
            // Includes preemption, dispatch and three allocation counter reads. GC is process-wide.
            TestContext.Out.WriteLine(FormattableString.Invariant(
                $"work workload={workload} hz={hz} n={n} median_us={us(median):F3} p99_us={us(durations[(int)Math.Ceiling(0.99 * n) - 1]):F3} max_us={us(durations[^1]):F3} process_gc_pause_ms={pauses.TotalMilliseconds:F3}"));
            return (update, input);
        }

        private static void report(string workload, int hz, string scope, long bytes)
        {
            int updates = measured_seconds * hz;
            TestContext.Out.WriteLine(FormattableString.Invariant(
                $"allocation workload={workload} simulated_hz={hz} scope={scope} updates={updates} thread_bytes={bytes} bytes_per_update={(double)bytes / updates:F3} bytes_per_simulated_second={(double)bytes / measured_seconds:F1}"));
        }

        private sealed class SilentSkin(ISkin source, Workload workload) : SkinTransformer(source)
        {
            public int NormalStarts { get; private set; }

            public override ISample GetSample(ISampleInfo sampleInfo) =>
                sampleInfo is HitSampleInfo { Name: HitSampleInfo.HIT_NORMAL }
                    ? new SampleVirtual { OnPlay = _ => NormalStarts++ }
                    : new SampleVirtual();

            public override Drawable? GetDrawableComponent(ISkinComponentLookup lookup) =>
                lookup is OsuSkinComponentLookup { Component: OsuSkinComponents.SpinnerBody }
                    ? workload == Workload.SpinnerArgon ? new ArgonSpinner() : new DefaultSpinner()
                    : base.GetDrawableComponent(lookup);
        }
    }
}
