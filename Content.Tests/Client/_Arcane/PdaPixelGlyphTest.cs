using System;
using System.Numerics;
using Content.Arcane.Client.PDA;
using NUnit.Framework;
using Robust.Shared.Maths;

namespace Content.Tests.Client;

[TestFixture]
public sealed class PdaPixelGlyphTest
{
    [TestCase(5f / 6f)] // Three virtual pixels land on a half-pixel boundary.
    [TestCase(0.9f)]
    [TestCase(1f)]
    [TestCase(1.25f)]
    public void IconInkStaysCenteredForOddAndEvenButtonPixels(float scale)
    {
        for (var width = 21; width <= 38; width++)
        for (var height = 21; height <= 33; height++)
        {
            var center = PdaPixelGlyph.PixelCenter(new UIBox2(4 * scale, 3 * scale,
                width - 4 * scale, height - 3 * scale));
            var frame = new Vector2(width, height) * 0.5f;
            Assert.That(MathF.Abs(center.X - frame.X), Is.LessThanOrEqualTo(0.5f));
            Assert.That(MathF.Abs(center.Y - frame.Y), Is.LessThanOrEqualTo(0.5f));

            var horizontal = PdaPixelGlyph.InkRect(center, new Vector2(9, 2) * scale);
            var vertical = PdaPixelGlyph.InkRect(center, new Vector2(2, 9) * scale);
            var left = MathF.Min(horizontal.Left, vertical.Left);
            var right = MathF.Max(horizontal.Right, vertical.Right);
            var top = MathF.Min(horizontal.Top, vertical.Top);
            var bottom = MathF.Max(horizontal.Bottom, vertical.Bottom);
            Assert.That(MathF.Abs((left + right) * 0.5f - frame.X), Is.LessThanOrEqualTo(0.5f));
            Assert.That(MathF.Abs((top + bottom) * 0.5f - frame.Y), Is.LessThanOrEqualTo(0.5f));
        }

        // A button that was already centered at its physical size must not gain a +1 correction.
        Assert.That(PdaPixelGlyph.PixelCenter(new UIBox2(4, 3, 18, 19)), Is.EqualTo(new Vector2(11)));
    }
}
