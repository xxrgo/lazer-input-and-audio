// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using System.Linq;
using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Shapes;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Input.Events;
using osu.Framework.Latency;
using osu.Framework.Localisation;
using osu.Framework.Screens;
using osu.Game.Beatmaps;
using osu.Game.Configuration;
using osu.Game.Graphics;
using osu.Game.Graphics.Containers;
using osu.Game.Graphics.Sprites;
using osu.Game.Graphics.UserInterfaceV2;
using osu.Game.Overlays;
using osu.Game.Rulesets.Mods;
using osuTK;
using osuTK.Input;

namespace osu.Game.Screens.Utility
{
    /// <summary>
    /// Profiles affect the whole game, so compare two plays of the same passage instead of two simulated viewports.
    /// </summary>
    internal sealed partial class BlindTestScreen : OsuScreen
    {
        public override LocalisableString Title => "Blind test";
        public override bool HideOverlaysOnEnter => true;
        public override bool DisallowExternalBeatmapRulesetChanges => true;
        public override bool? AllowGlobalTrackControl => false;
        protected override OverlayActivation InitialOverlayActivationMode => OverlayActivation.Disabled;

        [Cached]
        private readonly OverlayColourProvider colours = new OverlayColourProvider(OverlayColourScheme.Orange);

        [Resolved]
        private LatencyProfiles profiles { get; set; } = null!;

        [Resolved]
        private MusicController music { get; set; } = null!;

        private readonly FillFlowContainer page = new FillFlowContainer
        {
            Anchor = Anchor.Centre,
            Origin = Anchor.Centre,
            Width = 760,
            AutoSizeAxes = Axes.Y,
            Direction = FillDirection.Vertical,
            Spacing = new Vector2(0, 16)
        };

        private BlindComparison? test;
        private bool completed;

        public BlindTestScreen()
        {
            InternalChildren =
            [
                new Box { RelativeSizeAxes = Axes.Both, Colour = colours.Background6 },
                new DrawSizePreservingFillContainer { TargetDrawSize = new Vector2(900, 620), Child = page }
            ];
        }

        public override void OnEntering(ScreenTransitionEvent e)
        {
            base.OnEntering(e);

            if (Beatmap.Value is DummyWorkingBeatmap || Ruleset.Value.ShortName is not ("osu" or "mania"))
            {
                unavailable("Select an osu! or osu!mania map in Solo, then open the blind test again.");
                return;
            }

            if (Mods.Value.Any(m => m is ICreateReplayData or ModRelax or UnknownMod || m.Acronym == "AP"))
            {
                unavailable("Turn off automated play and unknown mods so both plays use your own input.");
                return;
            }

            if (Mods.Value.OfType<IHasSeed>().Any(m => m.Seed.Value == null))
            {
                unavailable("Set a fixed seed or disable random mods so the same notes appear in both plays.");
                return;
            }

            test = profiles.BeginBlindTest();
            if (test == null)
            {
                unavailable("Finish any active play and choose a mix that affects live gameplay.");
                return;
            }

            music.Stop();
            showPage();
        }

        private void unavailable(string reason)
        {
            heading("Blind test");
            paragraph(reason);
            button("Back", () => this.Exit());
        }

        public override void OnSuspending(ScreenTransitionEvent e)
        {
            base.OnSuspending(e);
            this.FadeOut(150);
        }

        public override void OnResuming(ScreenTransitionEvent e)
        {
            base.OnResuming(e);
            this.FadeIn(150);
            if (test?.FinishSample(completed) != true) return;

            music.Stop();
            showPage(!completed);
        }

        public override bool OnExiting(ScreenExitEvent e)
        {
            if (base.OnExiting(e)) return true;
            test?.Dispose();
            return false;
        }

        private void showPage(bool interrupted = false)
        {
            if (test == null) return;

            page.Clear();
            page.Add(new OsuSpriteText
            {
                Anchor = Anchor.TopCentre,
                Origin = Anchor.TopCentre,
                Colour = colours.Colour1,
                Font = OsuFont.Torus.With(size: 22, weight: FontWeight.SemiBold),
                Text = test.Result == null ? $"Blind test   /   Round {test.Round} of {BlindComparison.Rounds}" : "Blind test   /   Results"
            });

            if (test.Result is { } result)
            {
                heading("Your picks");
                int stock = result.Count(r => r.PreferredMix == false);
                int mix = result.Count(r => r.PreferredMix == true);
                paragraph($"Stock timing    {stock}          Your mix    {mix}          No difference    {result.Count - stock - mix}", 27);
                var table = new GridContainer
                {
                    Anchor = Anchor.TopCentre,
                    Origin = Anchor.TopCentre,
                    Width = 640,
                    Height = 34 * (result.Count + 1)
                };
                Drawable[][] rows = new Drawable[result.Count + 1][];
                rows[0] = [cell("Round"), cell("First play"), cell("Second play"), cell("Your pick")];
                for (int i = 0; i < result.Count; i++)
                {
                    var round = result[i];
                    string firstLabel = round.MixFirst ? "Mix" : "Stock";
                    string secondLabel = round.MixFirst ? "Stock" : "Mix";
                    string pick = round.Choice switch
                    {
                        BlindChoice.First => firstLabel,
                        BlindChoice.Second => secondLabel,
                        _ => "No difference"
                    };
                    rows[i + 1] = [cell((i + 1).ToString()), cell(firstLabel), cell(secondLabel), cell(pick)];
                }

                table.Content = rows;
                page.Add(table);
                paragraph("These votes reflect your preference. Your original settings are back. No scores or votes were saved.");
                button("Done", () => this.Exit());
                return;
            }

            var map = Beatmap.Value.BeatmapInfo;
            page.Add(new TruncatingSpriteText
            {
                Anchor = Anchor.TopCentre,
                Origin = Anchor.TopCentre,
                MaxWidth = page.Width,
                Font = OsuFont.Torus.With(size: 24),
                Colour = colours.Content2,
                Text = $"{map.Metadata.Title} [{map.DifficultyName}]"
            });

            if (test.Stage == BlindStage.Vote)
            {
                heading("Which felt more responsive?");
                paragraph("Choose the play you preferred. The order stays hidden until the end.");
                page.Add(new FillFlowContainer
                {
                    Anchor = Anchor.TopCentre,
                    Origin = Anchor.TopCentre,
                    AutoSizeAxes = Axes.Both,
                    Direction = FillDirection.Horizontal,
                    Spacing = new Vector2(12, 0),
                    Children =
                    [
                        choice("1    First play", BlindChoice.First),
                        choice("2    Second play", BlindChoice.Second),
                        choice("3    No difference", BlindChoice.Same)
                    ]
                });
                button("Repeat this pair", repeat);
                return;
            }

            bool first = test.Stage == BlindStage.First;
            heading(first ? "First play" : "Second play");
            if (interrupted)
                paragraph("Play interrupted. Retry this sample to continue in the same order.");
            if (first && test.Round == 1)
            {
                paragraph($"Play the same {BlindTestPlayer.SampleSeconds} seconds twice, starting at the first note. Each pair uses stock timing and your saved mix in a hidden order. Choose which felt more responsive or vote no difference.");
                if (profiles.Supported.HasFlag(LatencyMode.AsioOutput))
                    paragraph("Both plays keep your current ASIO, exclusive audio and audio period settings.", 19);
                paragraph("Hide external FPS counters. No scores are saved.", 19);
            }
            else
                paragraph(first ? "The order is shuffled for each pair." : "Same section, other setup. You’ll choose after this play.");

            button(first ? "Play first   ·   Enter" : "Play second   ·   Enter", play);
            paragraph("Use Back to leave the test and discard your votes.", 18);
        }

        private void play()
        {
            if (!this.IsCurrentScreen() || test?.StartSample() != true) return;
            completed = false;
            this.Push(new BlindTestLoader(() => completed = true));
        }

        private void vote(BlindChoice choice)
        {
            if (test?.Vote(choice) == true)
                showPage();
        }

        private void repeat()
        {
            if (test?.RepeatPair() == true)
                showPage();
        }

        protected override bool OnKeyDown(KeyDownEvent e)
        {
            if (!e.Repeat && test != null && this.IsCurrentScreen())
            {
                switch (e.Key)
                {
                    case Key.Enter when test.Stage is BlindStage.First or BlindStage.Second:
                        play();
                        return true;

                    case Key.Number1 when test.Stage == BlindStage.Vote:
                    case Key.Number2 when test.Stage == BlindStage.Vote:
                    case Key.Number3 when test.Stage == BlindStage.Vote:
                        vote(e.Key == Key.Number1 ? BlindChoice.First : e.Key == Key.Number2 ? BlindChoice.Second : BlindChoice.Same);
                        return true;
                }
            }

            return base.OnKeyDown(e);
        }

        private static OsuSpriteText cell(string value) => new OsuSpriteText
        {
            Anchor = Anchor.Centre,
            Origin = Anchor.Centre,
            Font = OsuFont.Torus.With(size: 21),
            Text = value
        };

        private RoundedButton choice(string text, BlindChoice value) => new RoundedButton
        {
            Width = 224,
            Height = 60,
            Text = text,
            Action = () => vote(value)
        };

        private void heading(string text) => page.Add(new OsuSpriteText
        {
            Anchor = Anchor.TopCentre,
            Origin = Anchor.TopCentre,
            Font = OsuFont.TorusAlternate.With(size: 44, weight: FontWeight.Bold),
            Text = text
        });

        private void paragraph(string text, float size = 22) => page.Add(new OsuTextFlowContainer(t => t.Font = OsuFont.Default.With(size: size))
        {
            RelativeSizeAxes = Axes.X,
            AutoSizeAxes = Axes.Y,
            TextAnchor = Anchor.TopCentre,
            Anchor = Anchor.TopCentre,
            Origin = Anchor.TopCentre,
            Text = text
        });

        private void button(string text, Action action) => page.Add(new RoundedButton
        {
            Anchor = Anchor.TopCentre,
            Origin = Anchor.TopCentre,
            Width = 320,
            Height = 48,
            Text = text,
            Action = action
        });
    }
}
