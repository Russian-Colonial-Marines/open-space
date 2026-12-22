using Robust.Shared.Input;

namespace Content.OpenSpace.Client.Polls;

/// <summary>A native button that captures the pointer and moves its owning option row.</summary>
internal sealed partial class PollOptionDragHandle : Button
{
    private bool _held;
    private float _startY;
    public bool IsDragging { get; private set; }
    public float PointerY { get; private set; }

    public event Action? DragStarted;
    public event Action<float>? DragMoved;
    public event Action? DragEnded;
    public event Action<int>? KeyboardMove;

    public PollOptionDragHandle()
    {
        DefaultCursorShape = CursorShape.Move;
        CanKeyboardFocus = true;
        MinSize = new Vector2(32, 32);
        MaxSize = new Vector2(32, 32);
        AddStyleClass("ButtonSquare");
    }

    protected override void KeyBindDown(GUIBoundKeyEventArgs args)
    {
        if (!Disabled && HasKeyboardFocus() &&
            (args.Function == EngineKeyFunctions.TextCursorUp || args.Function == EngineKeyFunctions.TextCursorDown))
        {
            KeyboardMove?.Invoke(args.Function == EngineKeyFunctions.TextCursorUp ? -1 : 1);
            args.Handle();
            return;
        }

        base.KeyBindDown(args);
        if (Disabled || args.Function != EngineKeyFunctions.UIClick || _held)
            return;

        GrabKeyboardFocus();
        _held = true;
        _startY = PointerY = GlobalPosition.Y + args.RelativePosition.Y;
        Pressed = true;
        DragStarted?.Invoke();
        args.Handle();
    }

    protected override void MouseMove(GUIMouseMoveEventArgs args)
    {
        base.MouseMove(args);
        UpdatePointer(args.GlobalPosition.Y);
    }

    protected override void KeyBindUp(GUIBoundKeyEventArgs args)
    {
        if (args.Function == EngineKeyFunctions.UIClick && _held)
        {
            UpdatePointer(GlobalPosition.Y + args.RelativePosition.Y);
            CancelDrag();
            args.Handle();
        }
        base.KeyBindUp(args);
    }

    private void UpdatePointer(float y)
    {
        if (!_held)
            return;
        PointerY = y;
        if (!IsDragging && Math.Abs(y - _startY) < 4f)
            return;
        IsDragging = true;
        DragMoved?.Invoke(y);
    }

    public void CancelDrag()
    {
        if (!_held)
            return;
        _held = false;
        IsDragging = false;
        Pressed = false;
        DragEnded?.Invoke();
    }

    protected override void ControlFocusExited()
    {
        CancelDrag();
        base.ControlFocusExited();
    }

    protected override void ExitedTree()
    {
        CancelDrag();
        base.ExitedTree();
    }
}
