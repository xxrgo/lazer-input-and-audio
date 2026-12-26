// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using System.Threading.Tasks;
using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Screens;
using osu.Game.Overlays;
using osu.Game.Scoring;
using osu.Game.Screens.Play;
using osu.Game.Screens.Play.Leaderboards;

namespace osu.Game.Screens.Utility
{
    // Keep the usual loading, safety warnings and performance session for both samples.
    internal sealed partial class BlindTestLoader(Action completed) : PlayerLoader(() => new BlindTestPlayer(completed))
    {
        protected override bool FetchLeaderboard => false;
        protected override OverlayActivation InitialOverlayActivationMode => OverlayActivation.Disabled;
        public override bool HideOverlaysOnEnter => true;

        protected override void LoadComplete()
        {
            base.LoadComplete();
            PlayerSettings.Hide();
        }
    }

    /// <summary>
    /// Use the normal gameplay and input paths without a submission token, score import or leaderboard.
    /// </summary>
    internal sealed partial class BlindTestPlayer : Player
    {
        public const int SampleSeconds = 15;

        [Cached(typeof(IGameplayLeaderboardProvider))]
        private readonly EmptyGameplayLeaderboardProvider leaderboard = new EmptyGameplayLeaderboardProvider();

        private readonly Action completed;
        private double endTime;

        public BlindTestPlayer(Action completed)
            : base(new PlayerConfiguration
            {
                AllowPause = false,
                AllowRestart = false,
                ShowResults = false,
                AutomaticallySkipIntro = true
            })
        {
            this.completed = completed;
        }

        public override bool AllowCriticalSettingsAdjustment => false;
        protected override bool CheckModsAllowFailure() => false;
        protected override IOsuScreen CreateResults(ScoreInfo score) => throw new NotSupportedException();

        // Keep the in-memory recorder. Direct hitsounds use it to distinguish live play from a preview.
        protected override Task ImportScore(Score score) => Task.CompletedTask;

        protected override void StartGameplay()
        {
            // Use map time so rate changes and loading time cannot change the section being compared.
            endTime = GameplayState.Beatmap.HitObjects[0].StartTime + SampleSeconds * 1000;
            base.StartGameplay();
        }

        protected override void UpdateAfterChildren()
        {
            base.UpdateAfterChildren();
            if (!this.IsCurrentScreen()) return;

            if (!Game.IsActive.Value)
            {
                this.Exit();
                return;
            }

            if (ScoreProcessor.HasCompleted.Value || GameplayClockContainer.CurrentTime >= endTime)
            {
                completed();
                this.Exit();
            }
        }
    }
}
