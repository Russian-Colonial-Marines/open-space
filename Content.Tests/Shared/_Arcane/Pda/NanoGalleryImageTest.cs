using Content.Arcane.Shared.NanoGallery;
using Content.Arcane.Shared.Paint;
using NUnit.Framework;
using Robust.Shared.Maths;

namespace Content.Tests.Shared._Arcane.Pda;

[TestFixture]
public sealed class NanoGalleryImageTest
{
    [Test]
    public void CaptureResizesAndCopiesTheSource()
    {
        var source = new PaintImage(512, 64, Color.Red);
        var capture = PdaMediaImage.FromPaint(source)!;
        Assert.That(capture.Width, Is.EqualTo(128));
        Assert.That(capture.Height, Is.EqualTo(16));
        source.Palette[0] = Color.Blue;
        Assert.That(capture.Palette![0], Is.EqualTo(Color.Red));
        Assert.That(capture.IsValid(), Is.True);
        Assert.That((capture with { Palette = null }).IsValid(), Is.False);
    }
}
