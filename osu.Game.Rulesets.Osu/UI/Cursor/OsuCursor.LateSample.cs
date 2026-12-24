// Licensed under the MIT Licence. See LICENCE at the repository root.

using osu.Framework.Graphics;
using osu.Framework.Graphics.Rendering;
using osu.Framework.Latency;
using osuTK;

namespace osu.Game.Rulesets.Osu.UI.Cursor
{
    public partial class OsuCursor
    {
        private OsuInputManager? input;
        private GameplayTimeline? live;

        protected override void Update()
        {
            base.Update();

            var next = state != null && input is { AllowUserCursorMovement: true, UseParentInput: true, ReplayInputHandler: null }
                ? LatencyLab.Current : null;

            if (live != next)
            {
                live = next;
                Invalidate(Invalidation.DrawNode);
            }
        }

        protected override DrawNode CreateDrawNode() => LatencyLab.Has(LatencyMode.LateCursor) || TimingStatistics.Enabled
            ? new LateCursorNode(this) : base.CreateDrawNode();

        // Keep the original skin subtree and its rotation, scale and anchor. Only the final
        // projection is shifted. The draw thread never touches a Drawable or changes a replay.
        private sealed class LateCursorNode(OsuCursor source) : CompositeDrawableDrawNode(source)
        {
            private GameplayTimeline? timeline;
            private Vector2 centre;
            private long applied;

            // A depth prepass at the old location would leave a hole after late sampling.
            protected override bool CanDrawOpaqueInterior => timeline?.Has(LatencyMode.LateCursor) != true;

            public override void ApplyState()
            {
                base.ApplyState();
                var cursor = (OsuCursor)Source;
                timeline = cursor.live;
                applied = timeline?.AppliedMotionTicks ?? 0;
                centre = cursor.ScreenSpaceDrawQuad.Centre;
            }

            protected override void Draw(IRenderer renderer)
            {
                if (CanDrawOpaqueInterior)
                {
                    timeline?.Statistics?.DrawCursor(applied);
                    base.Draw(renderer);
                    return;
                }

                Vector2 delta = Vector2.Zero;
                if (timeline is { IsLive: true } play)
                {
                    var sample = play.Latest;
                    play.Statistics?.DrawCursor(System.Math.Max(sample.Ticks, applied));
                    if (sample.Ticks > 0 && sample.Ticks >= applied)
                        delta = sample.Position - centre;
                }

                using (new CursorProjection(renderer, delta))
                    base.Draw(renderer);
            }
        }
    }
}
