// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using osu.Framework;
using osu.Framework.Allocation;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Latency;
using osu.Framework.Screens;
using osu.Framework.Testing;
using osu.Game.Configuration;
using osu.Game.Graphics.UserInterface;
using osu.Game.Graphics.UserInterfaceV2;
using osu.Game.Overlays;
using osu.Game.Overlays.Settings;
using osu.Game.Overlays.Settings.Sections;
using osu.Game.Rulesets.Mania;
using osu.Game.Rulesets.Osu;
using osu.Game.Rulesets.Osu.Mods;
using osu.Game.Rulesets.Osu.Replays;
using osu.Game.Rulesets.Osu.UI;
using osu.Game.Rulesets.UI;
using osu.Game.Scoring;
using osu.Game.Screens;
using osu.Game.Screens.Play;
using osu.Game.Screens.Select;
using osu.Game.Screens.Utility;
using osu.Game.Tests.Visual;
using osuTK.Input;

namespace osu.Game.Tests.NonVisual
{
    [HeadlessTest]
    [NonParallelizable]
    public partial class BlindTestScreenTest : ScreenTestScene, IPerformFromScreenRunner
    {
        [Resolved(CanBeNull = true)]
        private LatencyProfiles? profiles { get; set; }

        [Resolved]
        private OsuConfigManager config { get; set; } = null!;

        private BlindTestScreen screen = null!;
        private readonly FPSCounter counter = new FPSCounter();

        public BlindTestScreenTest()
        {
            Add(counter);
        }

        void IPerformFromScreenRunner.PerformFromScreen(Action<IScreen> action, IEnumerable<Type> validScreens)
        {
            Assert.That(validScreens, Does.Contain(typeof(SoloSongSelect)));
            action(Stack.CurrentScreen!);
        }

        private sealed partial class Menu : OsuScreen
        {
        }

        [Test]
        public void SettingsOfferBothManualAndBlindComparison()
        {
            if (!RuntimeInfo.IsDesktop) return;

            SettingsOverlay settings = null!;
            SettingsButtonV2 blind = null!;
            AddStep("open settings", () =>
            {
                Ruleset.Value = new OsuRuleset().RulesetInfo;
                Beatmap.Value = CreateWorkingBeatmap(Ruleset.Value);
                SelectedMods.Value = [];
                profiles!.Select(LatencyMode.EventTime);
                LoadScreen(new Menu());
                Add(settings = new SettingsOverlay { State = { Value = Visibility.Visible } });
            });
            AddUntilStep("wait for menu and settings", () => Stack.CurrentScreen is Menu { IsLoaded: true } &&
                settings.SectionsContainer.ChildrenOfType<LatencySection>().SingleOrDefault()?.IsLoaded == true);
            AddStep("compare manually", () =>
            {
                var section = settings.SectionsContainer.ChildrenOfType<LatencySection>().Single();
                settings.SectionsContainer.ScrollTo(section);
                var buttons = section.ChildrenOfType<SettingsButtonV2>().ToArray();
                blind = buttons.Single(b => b.Text.ToString() == "Start a blind test");
                buttons.Single(b => b.Text.ToString() == "Compare with stock (A)").TriggerClick();
                Assert.That(profiles!.Selected, Is.EqualTo(LatencyMode.Stock));
                Assert.That(profiles.Saved, Is.EqualTo(LatencyMode.EventTime));
            });
            AddStep("open comparison", () => blind.TriggerClick());
            AddUntilStep("waiting for explicit start", () => Stack.CurrentScreen is BlindTestScreen { IsLoaded: true } && profiles!.BlindTesting);
            AddAssert("no automatic gameplay", () => !profiles!.Playing && LatencyLab.Mode == LatencyMode.Stock);
            AddStep("exit comparison", () => Stack.Exit());
            AddUntilStep("manual comparison restored", () => !profiles!.BlindTesting && Stack.CurrentScreen is Menu);
            AddStep("close settings", () => settings.Expire());
        }

        [Test]
        public void FirstJudgementCanPrecedeRecorderUpdate()
        {
            AddStep("record immediately after attachment", () =>
            {
                var score = new Score();
                var recorder = new OsuReplayRecorder(score);
                Add(recorder);
                recorder.RecordFrame(true);
                Assert.That(((OsuReplayFrame)score.Replay.Frames.Single()).Position, Is.EqualTo(InputManager.CurrentState.Mouse.Position));
                recorder.Expire();
            });
        }

        [Test]
        public void AutomatedPlayDoesNotStartAComparison()
        {
            if (!RuntimeInfo.IsDesktop) return;

            AddStep("select autoplay", () =>
            {
                Ruleset.Value = new OsuRuleset().RulesetInfo;
                Beatmap.Value = CreateWorkingBeatmap(Ruleset.Value);
                SelectedMods.Value = [new OsuModAutoplay()];
                LoadScreen(screen = new BlindTestScreen());
            });
            waitForButton("Back");
            AddAssert("no preview", () => !profiles!.BlindTesting && !profiles.Playing);
        }

        [Test]
        public void CancellingTheLoaderRestoresTheSameSample()
        {
            if (!RuntimeInfo.IsDesktop) return;

            start(false);
            LatencyMode mode = default;
            AddStep("start first", () => InputManager.Key(Key.Enter));
            AddUntilStep("at loader", () => Stack.CurrentScreen is BlindTestLoader { IsLoaded: true });
            AddStep("cancel loading", () =>
            {
                mode = LatencyLab.Mode;
                Stack.Exit();
            });
            waitForButton("Play first");
            AddAssert("original profile restored", () => LatencyLab.Mode == profiles!.Selected);
            AddStep("retry", () => InputManager.Key(Key.Enter));
            AddUntilStep("same hidden sample", () => Stack.CurrentScreen is BlindTestLoader { IsLoaded: true } && LatencyLab.Mode == mode);
            AddStep("cancel again", () => Stack.Exit());
            waitForButton("Play first");
            finish();
        }

        [TestCase(false)]
        [TestCase(true)]
        public void CompareTwoActualGames(bool mania)
        {
            if (!RuntimeInfo.IsDesktop) return;

            start(mania);
            LatencyMode first = default;
            for (int i = 0; i < 2; i++)
            {
                int index = i;
                AddStep("start sample", () => InputManager.Key(Key.Enter));
                AddUntilStep("past the intro", () => Stack.CurrentScreen is BlindTestPlayer { PlayingState.Value: LocalUserPlayingState.Playing } && profiles!.Playing);
                AddStep("verify the live timing profile", () =>
                {
                    var player = (BlindTestPlayer)Stack.CurrentScreen!;
                    Assert.That(player.GameplayState.Ruleset.ShortName, Is.EqualTo(mania ? "mania" : "osu"));
                    Assert.That(player.Configuration.ShowResults, Is.False);
                    Assert.That(player.Configuration.AllowRestart, Is.False);
                    Assert.That(player.Beatmap.Value, Is.SameAs(Beatmap.Value));
                    Assert.That(profiles!.History, Is.Null);
                    Assert.That(player.ChildrenOfType<ReplayRecorder>().Count(), Is.EqualTo(1));
                    Assert.That(LatencyLab.Current?.Mode ?? LatencyMode.Stock, Is.EqualTo(LatencyLab.Mode));
                    if (index == 0)
                        first = LatencyLab.Mode;
                    else
                        Assert.That(first ^ LatencyLab.Mode, Is.EqualTo(profiles.Saved));
                });
                // Let both plays run to the actual sample boundary. The longer reveal test uses seeks.
                waitForButton(index == 0 ? "Play second" : "No difference");
                AddAssert("timeline closed", () => !profiles!.Playing && LatencyLab.Current == null && LatencyLab.Mode == profiles.Selected);
            }

            AddAssert("no reveal with vote pending", () => !screen.ChildrenOfType<SpriteText>().Any(t => t.Text.ToString().Contains("Results")));
            AddStep("vote", () => InputManager.Key(Key.Number3));
            waitForButton("Play first");
            AddAssert("advanced a round", () => screen.ChildrenOfType<SpriteText>().Any(t => t.Text.ToString().Contains("Round 2")));
            finish();
        }

        [Test]
        public void LeavingDuringGameplayDoesNotCountAsACompletedPlay()
        {
            if (!RuntimeInfo.IsDesktop) return;

            start(false);
            AddStep("play", () => InputManager.Key(Key.Enter));
            AddUntilStep("playing", () => Stack.CurrentScreen is BlindTestPlayer { PlayingState.Value: LocalUserPlayingState.Playing });
            AddStep("leave during gameplay", () => Stack.Exit());
            waitForButton("Play first");
            AddAssert("sample released", () => !profiles!.Playing && LatencyLab.Current == null && LatencyLab.Mode == profiles.Selected);
            finish();
        }

        [Test]
        public void OnlyTheLastVoteRevealsTheOrder()
        {
            if (!RuntimeInfo.IsDesktop) return;

            start(false);
            var firstMix = new bool[BlindComparison.Rounds];

            for (int i = 0; i < BlindComparison.Rounds; i++)
            {
                int pair = i;
                for (int j = 0; j < 2; j++)
                {
                    int sample = j;
                    AddStep("start sample with button", () =>
                        screen.ChildrenOfType<RoundedButton>().Single(b => b.Text.ToString().StartsWith("Play ", StringComparison.Ordinal)).TriggerClick());
                    AddUntilStep("player entered", () => Stack.CurrentScreen is BlindTestPlayer { IsLoaded: true } && profiles!.Playing);
                    AddStep("remember assignment and finish", () =>
                    {
                        var player = (BlindTestPlayer)Stack.CurrentScreen!;
                        bool mix = LatencyLab.Mode == profiles!.Saved;
                        if (sample == 0)
                            firstMix[pair] = mix;
                        else
                            Assert.That(mix, Is.Not.EqualTo(firstMix[pair]));
                        player.Seek(player.GameplayState.Beatmap.HitObjects[0].StartTime + BlindTestPlayer.SampleSeconds * 1000 + 50);
                    });
                    waitForButton(sample == 0 ? "Play second" : "No difference");
                }

                AddAssert("answers are hidden", () => !screen.ChildrenOfType<GridContainer>().Any() && profiles!.BlindTesting);
                AddStep("pick first", () => InputManager.Key(Key.Number1));
                waitForButton(i < BlindComparison.Rounds - 1 ? "Play first" : "Done");
            }

            AddStep("all rows match actual assignments", () =>
            {
                var cells = screen.ChildrenOfType<GridContainer>().Single().ChildrenOfType<SpriteText>().Select(t => t.Text.ToString()).ToArray();
                Assert.That(cells, Has.Length.EqualTo(4 * (BlindComparison.Rounds + 1)));
                for (int i = 0; i < firstMix.Length; i++)
                {
                    Assert.That(cells[4 * i + 5], Is.EqualTo(firstMix[i] ? "Mix" : "Stock"));
                    Assert.That(cells[4 * i + 6], Is.EqualTo(firstMix[i] ? "Stock" : "Mix"));
                    Assert.That(cells[4 * i + 7], Is.EqualTo(cells[4 * i + 5]));
                }
            });
            AddAssert("restored on reveal", () => !profiles!.BlindTesting && LatencyLab.Mode == LatencyMode.Stock);
            finish();
        }

        private void start(bool mania)
        {
            AddStep("choose map and mix", () =>
            {
                Ruleset.Value = mania ? new ManiaRuleset().RulesetInfo : new OsuRuleset().RulesetInfo;
                Beatmap.Value = CreateWorkingBeatmap(Ruleset.Value);
                SelectedMods.Value = [];
                profiles!.Select(LatencyMode.EventTime | LatencyMode.IndependentJudgement | LatencyMode.DirectHitsounds | LatencyMode.PreloadSamples);
                profiles.Compare();
                config.SetValue(OsuSetting.RecordFrameTimings, true);
                config.SetValue(OsuSetting.ShowFpsDisplay, true);
                LoadScreen(screen = new BlindTestScreen());
            });
            waitForButton("Play first");
            AddAssert("FPS hidden without changing config", () => profiles!.BlindTesting &&
                !counter.IsPresent && config.Get<bool>(OsuSetting.ShowFpsDisplay));
        }

        private void waitForButton(string text) => AddUntilStep($"show {text}", () =>
            screen.IsCurrentScreen() && screen.ChildrenOfType<RoundedButton>().Any(b => b.IsLoaded && b.Text.ToString().Contains(text)));

        private void finish()
        {
            AddStep("back", () => screen.Exit());
            AddUntilStep("profile and FPS restored", () => !profiles!.BlindTesting && !profiles.Playing &&
                LatencyLab.Mode == LatencyMode.Stock && counter.IsPresent);
            AddStep("restore test settings", () =>
            {
                config.SetValue(OsuSetting.RecordFrameTimings, false);
                config.SetValue(OsuSetting.ShowFpsDisplay, false);
            });
        }
    }
}
