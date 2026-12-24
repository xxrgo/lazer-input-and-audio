// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using System.Threading;
using NUnit.Framework;
using osu.Framework.Bindables;
using osu.Framework.Configuration;
using osu.Framework.Development;
using osu.Framework.Graphics.Rendering.Dummy;
using osu.Framework.Latency;
using osu.Framework.Platform;
using osu.Framework.Threading;
using osu.Framework.Timing;

namespace osu.Framework.Tests.Latency
{
    [TestFixture]
    [NonParallelizable]
    public class UnlimitedGameplayTest
    {
        private LatencyMode previous;

        [SetUp]
        public void SetUp()
        {
            previous = LatencyLab.Mode;
            LatencyLab.Configure(LatencyMode.UncapGameplay);
        }

        [TearDown]
        public void TearDown()
        {
            LatencyLab.EndPlay(LatencyLab.Current);
            LatencyLab.Configure(previous);
        }

        [Test]
        public void OnlyForegroundLivePlayIsUncapped()
        {
            Assert.That(limits(), Is.EqualTo((1000d, 1000d)));
            var play = LatencyLab.BeginPlay();
            Assert.That(limits(), Is.EqualTo((double.MaxValue, double.MaxValue)));
            Assert.That(limits(active: false), Is.EqualTo((1000d, 1000d)));

            // Breaks and pauses end the timeline. Resume starts a new one.
            LatencyLab.EndPlay(play);
            Assert.That(limits(), Is.EqualTo((1000d, 1000d)));
            play = LatencyLab.BeginPlay();
            Assert.That(limits(), Is.EqualTo((double.MaxValue, double.MaxValue)));
            LatencyLab.EndPlay(play);

            Assert.That(LatencyLab.Select(LatencyMode.Stock), Is.True);
            LatencyLab.BeginPlay();
            Assert.That(limits(), Is.EqualTo((1000d, 1000d)));
        }

        [TestCase(FrameSync.VSync, 1000, 480)]
        [TestCase(FrameSync.VSyncVRR, 118, 472)]
        [TestCase(FrameSync.Limit2x, 240, 480)]
        [TestCase(FrameSync.Limit4x, 480, 960)]
        [TestCase(FrameSync.Limit8x, 960, 1000)]
        public void OtherLimitersKeepTheirTargets(FrameSync sync, double draw, double update)
        {
            LatencyLab.BeginPlay();
            Assert.That(limits(sync), Is.EqualTo((draw, update)));
            Assert.That(limits(sync, ExecutionMode.SingleThread), Is.EqualTo((draw, draw)));
            Assert.That(limits(), Is.EqualTo((double.MaxValue, double.MaxValue)));
        }

        [Test]
        public void BenchmarkKeepsItsOwnLimits()
        {
            LatencyLab.BeginPlay();
            Assert.That(limits(benchmark: true), Is.EqualTo(((double)int.MaxValue, (double)int.MaxValue)));
            Assert.That(limits(FrameSync.Limit8x, benchmark: true), Is.EqualTo((960d, 1920d)));
        }

        [Test]
        public void OnlyMetalWithActualVSyncOffCanSkipTheDisplayLink()
        {
            var renderer = new DummyRenderer { VerticalSync = false };

            bool skip(GraphicsSurfaceType surface = GraphicsSurfaceType.Metal, FrameSync mode = FrameSync.Unlimited,
                      bool active = true, bool benchmark = false)
                => GameHost.ShouldSkipDisplayLink(surface, mode, active, benchmark, renderer);

            Assert.That(skip(), Is.False);
            var play = LatencyLab.BeginPlay();
            Assert.That(skip(), Is.True);
            Assert.That(skip(GraphicsSurfaceType.Direct3D11), Is.False);
            Assert.That(skip(GraphicsSurfaceType.OpenGL), Is.False);
            Assert.That(skip(GraphicsSurfaceType.Vulkan), Is.False);
            Assert.That(skip(mode: FrameSync.VSync), Is.False);
            Assert.That(skip(mode: FrameSync.VSyncVRR), Is.False);
            Assert.That(skip(mode: FrameSync.Limit8x), Is.False);
            Assert.That(skip(active: false), Is.False);
            Assert.That(skip(benchmark: true), Is.False);

            // The requested mode can change before the draw scheduler applies the VSync setting.
            renderer.VerticalSync = true;
            Assert.That(skip(), Is.False);
            renderer.VerticalSync = false;
            Assert.That(skip(), Is.True);
            LatencyLab.EndPlay(play);
            Assert.That(skip(), Is.False);
            LatencyLab.Configure(LatencyMode.Stock);
            LatencyLab.BeginPlay();
            Assert.That(skip(), Is.False);
        }

        [Test]
        public void OnlySingleThreadedPlayUncapsThePrimaryClock()
        {
            var previousContext = SynchronizationContext.Current;
            var previousExecution = ThreadSafety.ExecutionMode;
            var active = new BindableBool(true);
            var input = new InputThread();
            input.IsActive.BindTo(active);

            // InputThread always runs inline. No worker threads or window loop are required.
            var runner = new ThreadRunner(input) { MaximumInactiveHz = 30 };
            var play = LatencyLab.BeginPlay();

            void check(ExecutionMode execution, double expected)
            {
                runner.ExecutionMode = execution;
                runner.MaximumUpdateHz = limits(execution: execution, active: active.Value).Update;
                runner.Start();
                input.Scheduler.Update();
                Assert.That(input.Clock.Throttling, Is.True);
                Assert.That(input.Clock.MaximumUpdateHz, Is.EqualTo(expected));
            }

            try
            {
                check(ExecutionMode.SingleThread, double.MaxValue);
                check(ExecutionMode.MultiThreaded, 1000);
                active.Value = false;
                check(ExecutionMode.MultiThreaded, 60);
                check(ExecutionMode.SingleThread, 30);
                active.Value = true;
                check(ExecutionMode.SingleThread, double.MaxValue);
                LatencyLab.EndPlay(play);
                check(ExecutionMode.SingleThread, 1000);
            }
            finally
            {
                runner.Stop();
                ThreadSafety.ExecutionMode = previousExecution;
                SynchronizationContext.SetSynchronizationContext(previousContext);
            }
        }

        [Test]
        public void PacingRestartsAtTheCurrentFrameWhenChangingLimiters()
        {
            LatencyLab.Configure(LatencyMode.UncapGameplay | LatencyMode.FramePacing | LatencyMode.IndependentUpdate);
            LatencyLab.BeginPlay();
            var source = new ManualClock();
            using var clock = new ThrottledFrameClock(new SimulatedSleep(source)) { IsPresentationThread = true };
            clock.ChangeSource(source);

            double frame(FrameSync sync)
            {
                clock.MaximumUpdateHz = limits(sync).Draw;
                source.CurrentTime += 0.125;
                clock.ProcessFrame();
                return clock.TimeSlept;
            }

            Assert.That(frame(FrameSync.VSync), Is.EqualTo(0.875));
            Assert.That(frame(FrameSync.Unlimited), Is.Zero);
            Assert.That(frame(FrameSync.VSync), Is.EqualTo(0.875));
            Assert.That(limits(FrameSync.Limit2x, ExecutionMode.SingleThread), Is.EqualTo((240d, 480d)));
        }

        [TestCase(true, false)]
        [TestCase(false, true)]
        [TestCase(false, false)] // Main clock drives both loops in single-threaded mode.
        public void UnlimitedSkipsWaitsAndResumesWithoutSleepDebt(bool draw, bool update)
        {
            var source = new ManualClock();
            using var clock = new ThrottledFrameClock(new SimulatedSleep(source))
            {
                IsPresentationThread = draw,
                IsGameplayThread = update
            };
            clock.ChangeSource(source);

            void frame(double elapsed)
            {
                var rates = limits(execution: draw || update ? ExecutionMode.MultiThreaded : ExecutionMode.SingleThread);
                clock.MaximumUpdateHz = draw ? rates.Draw : rates.Update;
                source.CurrentTime += elapsed;
                clock.ProcessFrame();
            }

            frame(5); // Overrun before entering play.
            LatencyLab.Configure(LatencyMode.UncapGameplay | LatencyMode.FramePacing | LatencyMode.PreciseFrameWait |
                                 (draw || update ? LatencyMode.WakeOnInput | LatencyMode.IndependentUpdate : LatencyMode.Stock));
            var play = LatencyLab.BeginPlay();
            for (int i = 0; i < 8; i++)
            {
                frame(0.125);
                Assert.That(clock.ElapsedFrameTime, Is.EqualTo(0.125));
                Assert.That(clock.TimeSlept, Is.Zero);
            }

            LatencyLab.EndPlay(play);
            frame(0.125);
            Assert.That(clock.TimeSlept, Is.EqualTo(0.875));
            Assert.That(clock.ElapsedFrameTime, Is.EqualTo(1));
        }

        private static (double Draw, double Update) limits(FrameSync sync = FrameSync.Unlimited, ExecutionMode execution = ExecutionMode.MultiThreaded,
                                                           bool active = true, bool benchmark = false)
            => GameHost.GetFrameLimits(sync, 120, execution, benchmark, GameHost.ShouldUncapGameplay(sync, active, benchmark));

        private sealed class SimulatedSleep(ManualClock source) : INativeSleep
        {
            public bool Sleep(TimeSpan duration)
            {
                source.CurrentTime += duration.TotalMilliseconds;
                return true;
            }

            public void Dispose()
            {
            }
        }
    }
}
