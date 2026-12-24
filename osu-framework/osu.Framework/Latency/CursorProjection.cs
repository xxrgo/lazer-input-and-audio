// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using osu.Framework.Graphics.Primitives;
using osu.Framework.Graphics.Rendering;
using osuTK;

namespace osu.Framework.Latency
{
    /// <summary>
    /// A presentation-only translation in screen pixels. A late cursor skips the
    /// depth prepass, so the children cannot rely on depth values from that pass.
    /// </summary>
    public readonly ref struct CursorProjection
    {
        private readonly IRenderer renderer;
        private readonly bool shifted;

        public CursorProjection(IRenderer renderer, Vector2 offset)
        {
            this.renderer = renderer;
            shifted = offset.LengthSquared >= 0.0001f;
            renderer.PushDepthInfo(new DepthInfo(false, false));
            if (shifted)
            {
                var rounded = new Vector2I((int)MathF.Round(offset.X), (int)MathF.Round(offset.Y));
                renderer.PushProjectionMatrix(Matrix4.CreateTranslation(offset.X, offset.Y, 0) * renderer.ProjectionMatrix);
                renderer.PushScissorOffset(renderer.ScissorOffset - rounded);
            }
        }

        public void Dispose()
        {
            if (shifted)
            {
                renderer.PopScissorOffset();
                renderer.PopProjectionMatrix();
            }
            renderer.PopDepthInfo();
        }
    }
}
