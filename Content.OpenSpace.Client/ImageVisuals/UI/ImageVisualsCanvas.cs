using Robust.Shared.Input;

namespace Content.OpenSpace.Client.ImageVisuals.UI;

public sealed class ImageVisualsCanvas : Control
{
    private Vector2? _lastPointer;

    public Texture? ImageTexture { get; private set; }
    public ImageVisualsViewport? Viewport { get; private set; }
    public event Action? ViewChanged;

    public void SetImage(Texture? texture)
    {
        EndDrag();
        ImageTexture = texture;
        Viewport = texture == null ? null : new ImageVisualsViewport(texture.Size);
        RefreshSize();
    }

    protected override void Draw(DrawingHandleScreen handle)
    {
        if (ImageTexture != null && Viewport != null)
            handle.DrawTextureRect(ImageTexture, Viewport.Bounds);
    }

    protected override void Resized()
    {
        base.Resized();
        RefreshSize();
    }

    protected override void UIScaleChanged()
    {
        base.UIScaleChanged();
        RefreshSize();
    }

    private void RefreshSize()
    {
        Viewport?.Resize(PixelSize);
        ViewChanged?.Invoke();
    }

    protected override void MouseWheel(GUIMouseWheelEventArgs args)
    {
        base.MouseWheel(args);
        if (Viewport == null || args.Delta.Y == 0)
            return;

        Viewport.ZoomBy(args.Delta.Y, args.RelativePixelPosition);
        ViewChanged?.Invoke();
        args.Handle();
    }

    protected override void KeyBindDown(GUIBoundKeyEventArgs args)
    {
        base.KeyBindDown(args);
        if (args.Function != EngineKeyFunctions.UIClick || Viewport is not { CanPan: true })
            return;

        UserInterfaceManager.ControlFocused = this;
        _lastPointer = args.RelativePixelPosition;
        args.Handle();
    }

    protected override void MouseMove(GUIMouseMoveEventArgs args)
    {
        base.MouseMove(args);
        if (_lastPointer is not { } previous)
            return;

        Viewport?.Pan(args.RelativePixelPosition - previous);
        _lastPointer = args.RelativePixelPosition;
        args.Handle();
    }

    protected override void KeyBindUp(GUIBoundKeyEventArgs args)
    {
        base.KeyBindUp(args);
        if (args.Function != EngineKeyFunctions.UIClick || _lastPointer is not { } previous)
            return;

        // A fast release can arrive before a move at the final pointer position.
        Viewport?.Pan(args.RelativePixelPosition - previous);
        EndDrag();
        args.Handle();
    }

    private void EndDrag()
    {
        if (_lastPointer != null && UserInterfaceManager.ControlFocused == this)
            UserInterfaceManager.ControlFocused = null;
        _lastPointer = null;
    }

    protected override void ControlFocusExited()
    {
        _lastPointer = null;
        base.ControlFocusExited();
    }
}
