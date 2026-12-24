// Licensed under the MIT Licence. See LICENCE at the repository root.

using NUnit.Framework;
using osu.Framework.Graphics.Primitives;
using osu.Framework.Graphics.Rendering;
using osu.Framework.Graphics.Rendering.Dummy;
using osu.Framework.Latency;
using osuTK;

namespace osu.Framework.Tests.Latency
{
    [TestFixture]
    public class CursorProjectionTest
    {
        [TestCase(0f, 0f)]
        [TestCase(5.25f, -7.75f)]
        [TestCase(-200f, 270f)]
        public void TemporaryTranslationMovesOnlyTheCursor(float x, float y)
        {
            var renderer = new DummyRenderer();
            var projection = Matrix4.CreateOrthographicOffCenter(0, 1280, 720, 0, -1, 1);
            var clip = new Vector2I(10, 20);
            renderer.PushProjectionMatrix(projection);
            renderer.PushScissorOffset(clip);
            renderer.PushDepthInfo(DepthInfo.Default);
            var initial = new Vector4(100, 180, 0, 1);
            using (new CursorProjection(renderer, new Vector2(x, y)))
            {
                var shifted = Vector4.Transform(initial, renderer.ProjectionMatrix);
                var target = Vector4.Transform(new Vector4(100 + x, 180 + y, 0, 1), projection);
                Assert.That(shifted.X, Is.EqualTo(target.X).Within(.00001));
                Assert.That(shifted.Y, Is.EqualTo(target.Y).Within(.00001));
                Assert.That(renderer.CurrentDepthInfo.DepthTest, Is.False);
                Assert.That(renderer.CurrentDepthInfo.WriteDepth, Is.False);
                Assert.That(renderer.ScissorOffset.X, Is.EqualTo(10 - (int)System.MathF.Round(x)));
                Assert.That(renderer.ScissorOffset.Y, Is.EqualTo(20 - (int)System.MathF.Round(y)));
            }
            Assert.That(renderer.ProjectionMatrix, Is.EqualTo(projection));
            Assert.That(renderer.ScissorOffset, Is.EqualTo(clip));
            Assert.That(renderer.CurrentDepthInfo, Is.EqualTo(DepthInfo.Default));
        }
    }
}
