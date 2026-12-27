#nullable enable

using System.Linq;
using Content.IntegrationTests.Tests.Interaction;
using Content.OpenSpace.Client.ImageVisuals.UI;
using Content.OpenSpace.Shared.ImageVisuals;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Input;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests._OpenSpace;

public sealed class ImageVisualsTest : InteractionTest
{
    private const string Chart = "OpenSpaceImageVisualsChart";
    private const string Route = "OpenSpaceImageVisualsRoute";

    [Test]
    public async Task ActivationSharesTextureAndClosesOnDeletionAndRangeLoss()
    {
        Assert.That(PoolManager.Client, Does.Contain(typeof(ImageVisualsWindow).Assembly));
        Assert.That(PoolManager.Shared, Does.Contain(typeof(ImageVisualsComponent).Assembly));
        var first = await Spawn(Chart, PlayerCoords);
        var second = await Spawn(Chart, PlayerCoords);
        await Activate(first);
        var window = await WaitForImage();
        var canvas = window.FindControl<ImageVisualsCanvas>("ImageCanvas");
        var texture = canvas.ImageTexture;
        Assert.That(texture?.Size, Is.EqualTo(new Vector2i(960, 1360)));

        await Client.WaitAssertion(() =>
        {
            foreach (var size in new[] { new Vector2(360, 260), new Vector2(900, 600) })
            {
                window.SetSize = size;
                window.InvalidateMeasure();
                window.Measure(size);
                window.Arrange(UIBox2.FromDimensions(window.Position, size));
                var toolbar = window.FindControl<BoxContainer>("Toolbar");
                Assert.That(canvas.Size.Y, Is.GreaterThan(0));
                Assert.That(toolbar.GlobalPosition.Y, Is.GreaterThanOrEqualTo(canvas.GlobalPosition.Y + canvas.Size.Y - 1));
                Assert.That(toolbar.Size.X, Is.LessThanOrEqualTo(window.Size.X));
                Assert.That(canvas.Viewport!.Fitting, Is.True);
            }
        });
        await ClickControl(window.FindControl<Button>("ZoomIn"));
        Assert.That(canvas.Viewport!.Fitting, Is.False);
        await ClickControl(window.FindControl<Button>("Original"));
        Assert.That(canvas.Viewport.Zoom, Is.EqualTo(1));

        var origin = canvas.Viewport.Bounds.TopLeft;
        var center = (Vector2) canvas.PixelSize / 2;
        var delta = new Vector2(0, 40);
        GUIBoundKeyEventArgs DragEvent(BoundKeyState state, Vector2 point) => new(
            EngineKeyFunctions.UIClick,
            state,
            new ScreenCoordinates(canvas.GlobalPixelPosition + point, canvas.Window?.Id ?? default),
            default,
            point / canvas.UIScale,
            point);

        await Client.DoGuiEvent(canvas, DragEvent(BoundKeyState.Down, center));
        Assert.That(UiMan.ControlFocused, Is.SameAs(canvas));
        await Client.DoGuiEvent(canvas, DragEvent(BoundKeyState.Up, center + delta));
        Assert.That(canvas.Viewport.Bounds.TopLeft, Is.EqualTo(origin + delta));
        Assert.That(UiMan.ControlFocused, Is.Null);

        await ClickControl(window.FindControl<Button>("Fit"));
        Assert.That(canvas.Viewport.Fitting, Is.True);
        Assert.That(canvas.ImageTexture, Is.SameAs(texture));

        await CloseBui(ImageVisualsUiKey.Key, first);
        Assert.That(window.IsOpen, Is.False);
        await Activate(first);
        var reopened = await WaitForImage();
        Assert.That(reopened.FindControl<ImageVisualsCanvas>("ImageCanvas").ImageTexture, Is.SameAs(texture));
        await Activate(second);
        var other = await WaitForImage(reopened);
        Assert.That(other.FindControl<ImageVisualsCanvas>("ImageCanvas").ImageTexture, Is.SameAs(texture));

        await Delete(first);
        await Pair.ReallyBeIdle(5);
        Assert.That(reopened.IsOpen, Is.False);
        Assert.That(other.IsOpen, Is.True);
        var route = await Spawn(Route, PlayerCoords);
        await Activate(route);
        var routeWindow = await WaitForImage(other);
        var routeTexture = routeWindow.FindControl<ImageVisualsCanvas>("ImageCanvas").ImageTexture;
        Assert.That(routeTexture?.Size, Is.EqualTo(new Vector2i(1440, 840)));
        Assert.That(routeTexture, Is.Not.SameAs(texture));
        Assert.That(other.FindControl<ImageVisualsCanvas>("ImageCanvas").ImageTexture, Is.SameAs(texture));
        await CloseBui(ImageVisualsUiKey.Key, route);

        await Server.WaitPost(() => Transform.SetCoordinates(SEntMan.GetEntity(second),
            MapData.GridCoords.Offset(new Vector2(10, 0))));
        await Pair.ReallyBeIdle(15);
        Assert.That(other.IsOpen, Is.False);
    }

    [Test]
    public async Task MissingUploadDoesNotExposeAPathOrLeaveZoomEnabled()
    {
        var item = await Spawn(Route, PlayerCoords);
        await Activate(item);
        var window = await WaitForImage();
        Assert.That(window.FindControl<ImageVisualsCanvas>("ImageCanvas").ImageTexture?.Size,
            Is.EqualTo(new Vector2i(1440, 840)));
        await CloseBui(ImageVisualsUiKey.Key, item);
        await Server.WaitPost(() =>
        {
            var owner = SEntMan.GetEntity(item);
            var component = SComp<ImageVisualsComponent>(owner);
            component.ImagePath = new ResPath("/Uploaded/image-visuals-missing.webp");
            SEntMan.Dirty(owner, component);
        });
        await Pair.ReallyBeIdle(5);
        await Activate(item);
        await Pair.ReallyBeIdle(5);
        await Client.WaitAssertion(() =>
        {
            var error = UiMan.WindowRoot.Children.OfType<ImageVisualsWindow>().Single();
            Assert.That(error.FindControl<Control>("Failure").Visible, Is.True);
            var message = error.FindControl<RichTextLabel>("FailureDetail").Text;
            Assert.That(message, Is.Not.Null.And.Not.Empty);
            Assert.That(message, Does.Not.Contain("/Uploaded/"));
            Assert.That(message, Does.Not.Contain("image-visuals-missing.webp"));
            Assert.That(error.FindControl<Control>("Toolbar").Visible, Is.False);
            Assert.That(error.FindControl<Control>("ImageCanvas").Visible, Is.False);
        });
        await CloseBui(ImageVisualsUiKey.Key, item);
    }

    private async Task<ImageVisualsWindow> WaitForImage(ImageVisualsWindow? existing = null)
    {
        // Pump client continuations until the decoder has finished, independent of fixed network latency.
        for (var i = 0; i < 100; i++)
        {
            await Pair.ReallyBeIdle(2);
            var window = UiMan.WindowRoot.Children.OfType<ImageVisualsWindow>().SingleOrDefault(w => w != existing);
            if (window == null || window.FindControl<Control>("Loading").Visible)
                continue;

            Assert.That(window.FindControl<Control>("Failure").Visible, Is.False);
            return window;
        }

        throw new AssertionException("Image viewer did not finish loading.");
    }
}
