using System.Numerics;
using Content.OpenSpace.Client.ImageVisuals.UI;
using NUnit.Framework;
using Robust.Shared.Maths;

namespace Content.Tests._OpenSpace;

[TestFixture]
public sealed class ImageVisualsViewportTest
{
    [TestCase(4096, 32, 512, 4)]
    [TestCase(32, 4096, 2, 256)]
    [TestCase(512, 512, 256, 256)]
    [TestCase(120, 80, 120, 80)]
    public void FitCentersWithoutUpscaling(int width, int height, int drawnWidth, int drawnHeight)
    {
        var view = new ImageVisualsViewport(new Vector2i(width, height));
        view.Resize(new Vector2i(512, 256));
        view.Pan(new Vector2(100));

        Assert.That(view.Fitting, Is.True);
        Assert.That(view.Bounds.Size, Is.EqualTo(new Vector2(drawnWidth, drawnHeight)));
        Assert.That(view.Bounds.TopLeft, Is.EqualTo(new Vector2(256, 128) - view.Bounds.Size / 2));
    }

    [Test]
    public void ResizeChangesFitButPreservesManualZoom()
    {
        var view = new ImageVisualsViewport(new Vector2i(1024, 512));
        view.Resize(new Vector2i(256, 256));
        Assert.That(view.Zoom, Is.EqualTo(0.25f));
        view.Resize(new Vector2i(512, 256));
        Assert.That(view.Zoom, Is.EqualTo(0.5f));

        view.ZoomBy(1);
        var manual = view.Zoom;
        view.Resize(new Vector2i(320, 320));
        Assert.That(view.Zoom, Is.EqualTo(manual));
        Assert.That(view.Fitting, Is.False);

        view.Fit();
        Assert.That(view.Zoom, Is.EqualTo(320f / 1024));
        Assert.That(view.Bounds.TopLeft, Is.EqualTo(new Vector2(0, 80)));
    }

    [Test]
    public void WheelKeepsTheSamePixelUnderTheCursor()
    {
        var view = new ImageVisualsViewport(new Vector2i(800, 600));
        view.Resize(new Vector2i(400, 300));
        var cursor = new Vector2(320, 60);
        var pixel = (cursor - view.Bounds.TopLeft) / view.Zoom;

        view.ZoomBy(1, cursor);

        Assert.That(view.Zoom, Is.GreaterThan(0.5f));
        Assert.That((cursor - view.Bounds.TopLeft) / view.Zoom, Is.EqualTo(pixel));
    }

    [Test]
    public void PanStopsAtEdgesAndRecentersWhenSpaceBecomesAvailable()
    {
        var view = new ImageVisualsViewport(new Vector2i(800, 200));
        view.Resize(new Vector2i(400, 300));
        view.OriginalSize();
        view.Pan(new Vector2(5000));
        Assert.That(view.Bounds.TopLeft, Is.EqualTo(new Vector2(0, 50)));
        view.Pan(new Vector2(-5000));
        Assert.That(view.Bounds.TopLeft, Is.EqualTo(new Vector2(-400, 50)));

        view.Resize(new Vector2i(1000, 400));
        Assert.That(view.CanPan, Is.False);
        Assert.That(view.Bounds.TopLeft, Is.EqualTo(new Vector2(100)));
        Assert.That(view.Zoom, Is.EqualTo(1f));
    }

    [Test]
    public void ScrollingOutAfterEnlargingTheWindowCannotZoomIn()
    {
        var view = new ImageVisualsViewport(new Vector2i(4096, 4096));
        view.Resize(new Vector2i(200, 200));
        view.ZoomBy(1);
        var manual = view.Zoom;
        view.Resize(new Vector2i(1024, 1024));
        view.ZoomBy(-1);
        Assert.That(view.Zoom, Is.EqualTo(manual));
    }

    [Test]
    public void ZoomLimitsStillAllowFittingLargeImagesInSmallViews()
    {
        var view = new ImageVisualsViewport(new Vector2i(4096, 4096));
        view.Resize(new Vector2i(200, 200));
        view.ZoomBy(1000);
        Assert.That(view.CanZoomIn, Is.False);
        Assert.That(float.IsFinite(view.Zoom), Is.True);
        view.ZoomBy(-1000);
        Assert.That(view.CanZoomOut, Is.False);
        Assert.That(view.Bounds.Size, Is.EqualTo(new Vector2(200)));
    }
}
