using Content.Arcane.Shared.Clipboard;
using JetBrains.Annotations;

namespace Content.Arcane.Client.Clipboard;

[UsedImplicitly]
public sealed class PaperClipboardBoundUserInterface(EntityUid owner, Enum uiKey) : BoundUserInterface(owner, uiKey)
{
    private PaperClipboardWindow? _window;

    protected override void Open()
    {
        base.Open();
        _window = this.CreateWindow<PaperClipboardWindow>();
        _window.Command += SendMessage;
    }

    protected override void ReceiveMessage(BoundUserInterfaceMessage message)
    {
        base.ReceiveMessage(message);
        if (message is PaperClipboardRenameResult result)
            _window?.ApplyRenameResult(result);
    }

    protected override void UpdateState(BoundUserInterfaceState state)
    {
        base.UpdateState(state);
        if (state is PaperClipboardState clipboard)
            _window?.SetState(clipboard);
    }
}
