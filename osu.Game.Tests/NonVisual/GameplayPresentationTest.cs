// Licensed under the MIT Licence. See LICENCE at the repository root.

using System.Linq;
using NUnit.Framework;
using osu.Framework.Bindables;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Latency;
using osu.Framework.Testing;
using osu.Game.Configuration;
using osu.Game.Overlays;
using osu.Game.Overlays.Notifications;
using osu.Game.Overlays.OSD;
using osu.Game.Tests.Visual;

namespace osu.Game.Tests.NonVisual
{
    [TestFixture]
    [NonParallelizable]
    public partial class GameplayPresentationTest
    {
        private LatencyMode previousMode;
        private GameplayTimeline? play;

        [SetUp]
        public void SetUp() => previousMode = LatencyLab.Mode;

        [TearDown]
        public void TearDown()
        {
            LatencyLab.EndPlay(play);
            play = null;
            LatencyLab.Configure(previousMode);
        }

        [TestCase(LatencyMode.Stock, 1000)]
        [TestCase(LatencyProfiles.Combined, 1000)]
        [TestCase(LatencyMode.ReduceGameplayWork, 0)]
        public void IdleOverlaysOnlySleepDuringOptedInLivePlay(LatencyMode mode, int expectedUpdates)
        {
            using var display = new OnScreenDisplay();
            using var overlay = new TestNotificationOverlay();
            using var ordinary = new SimpleNotification();
            overlay.Post(ordinary);
            LatencyLab.Configure(mode);
            Assert.That(display.IsPresent, Is.True);
            Assert.That(overlay.HasRunnableWork, Is.True);

            play = LatencyLab.BeginPlay();
            int displayUpdates = 0;
            int postUpdates = 0;

            for (int i = 0; i < 1000; i++)
            {
                if (display.IsPresent)
                    displayUpdates++;

                if (overlay.HasRunnableWork)
                    postUpdates++;
            }

            Assert.That(displayUpdates, Is.EqualTo(expectedUpdates));
            Assert.That(postUpdates, Is.EqualTo(expectedUpdates));

            LatencyLab.EndPlay(play);
            play = null;
            Assert.That(display.IsPresent, Is.True);
            Assert.That(overlay.HasRunnableWork, Is.True);
        }

        [Test]
        public void EmptyTraySettlesOnlyAfterOutgoingToastsFinish()
        {
            using var background = new Container { Height = 160 };
            LatencyLab.Configure(LatencyMode.ReduceGameplayWork);

            for (int i = 0; i < 300; i++)
                NotificationOverlayToastTray.UpdateBackground(background, 0, 0, 1, hasExitingToasts: false);

            Assert.That(background.IsPresent, Is.False);
            Assert.That(background.Height, Is.Positive);

            play = LatencyLab.BeginPlay();
            NotificationOverlayToastTray.UpdateBackground(background, 0, 0, 1, hasExitingToasts: true);
            Assert.That(background.Height, Is.Positive);
            NotificationOverlayToastTray.UpdateBackground(background, 0, 0, 1, hasExitingToasts: false);
            Assert.That(background.Height, Is.Zero);
            NotificationOverlayToastTray.UpdateBackground(background, 160, 1, 1, hasExitingToasts: false);
            Assert.That(background.IsPresent, Is.True);
        }

        [Test]
        public void VisibleAndScheduledToastsAndCriticalPostsWakeImmediately()
        {
            using var display = new OnScreenDisplay();
            using var overlay = new TestNotificationOverlay();
            using var ordinary = new SimpleNotification();
            using var critical = new SimpleNotification { IsCritical = true };
            using var toast = new CopiedToClipboardToast();
            LatencyLab.Configure(LatencyMode.ReduceGameplayWork);
            play = LatencyLab.BeginPlay();

            display.Child.Alpha = 1;
            Assert.That(display.IsPresent, Is.True);
            display.Child.Alpha = 0;
            Assert.That(display.IsPresent, Is.False);
            display.Display(toast);
            Assert.That(display.IsPresent, Is.True);

            overlay.Post(ordinary);
            Assert.That(overlay.HasRunnableWork, Is.False);
            overlay.Activation.Value = OverlayActivation.UserTriggered;
            Assert.That(overlay.HasRunnableWork, Is.True);
            overlay.Activation.Value = OverlayActivation.Disabled;
            overlay.Post(critical);
            Assert.That(overlay.HasRunnableWork, Is.True);

            using var emptyOverlay = new TestNotificationOverlay();
            Assert.That(emptyOverlay.HasRunnableWork, Is.False);
            emptyOverlay.QueueCallback();
            Assert.That(emptyOverlay.HasRunnableWork, Is.True);
        }

        internal partial class TestNotificationOverlay : NotificationOverlay
        {
            public readonly Bindable<OverlayActivation> Activation = new Bindable<OverlayActivation>(OverlayActivation.Disabled);

            public TestNotificationOverlay() => OverlayActivationMode.BindTo(Activation);

            public void QueueCallback() => Schedule(() => { });
        }
    }

    [HeadlessTest]
    [NonParallelizable]
    public partial class GameplayPresentationFlowTest : OsuTestScene
    {
        private LatencyMode previous;
        private GameplayTimeline? play;

        [OneTimeTearDown]
        public void Cleanup()
        {
            if (play == null) return;
            LatencyLab.EndPlay(play);
            LatencyLab.Configure(previous);
            play = null;
        }

        [Test]
        public void DeferredPostsSurviveAndVisibleToastsStillAnimate()
        {
            GameplayPresentationTest.TestNotificationOverlay overlay = null!;
            OnScreenDisplay display = null!;
            var normal = new SimpleNotification { Text = "Queued" };
            var critical = new SimpleNotification { Text = "Immediate", IsCritical = true };
            AddStep("start live play", () =>
            {
                previous = LatencyLab.Mode;
                LatencyLab.Configure(LatencyMode.ReduceGameplayWork);
                play = LatencyLab.BeginPlay();
                Children = new Drawable[] { overlay = new GameplayPresentationTest.TestNotificationOverlay(), display = new OnScreenDisplay() };
                overlay.Activation.Value = OverlayActivation.Disabled;
                overlay.Post(normal);
            });
            AddUntilStep("ordinary post can sleep", () => !display.IsPresent && !overlay.IsPresent);
            AddStep("send critical post and toast", () =>
            {
                Assert.That(overlay.AllNotifications, Is.Empty);
                overlay.Post(critical);
                display.Display(new CopiedToClipboardToast());
            });
            AddUntilStep("both wake", () => overlay.AllNotifications.Any(n => n == critical) && display.Child.Alpha > 0);
            AddStep("allow ordinary notifications", () =>
            {
                Assert.That(overlay.AllNotifications, Does.Not.Contain(normal));
                overlay.Activation.Value = OverlayActivation.UserTriggered;
            });
            AddUntilStep("ordinary post delivered", () => overlay.AllNotifications.Any(n => n == normal));
            AddUntilStep("toast fades away", () => !display.IsPresent);
            AddAssert("ordinary post appears once", () => overlay.AllNotifications.Count(n => n == normal) == 1);
            AddStep("leave live play", Cleanup);
        }
    }
}
