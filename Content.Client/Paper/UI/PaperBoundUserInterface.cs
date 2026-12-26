using JetBrains.Annotations;
using Robust.Client.UserInterface;
using Content.Shared.Paper;
using static Content.Shared.Paper.PaperComponent;

namespace Content.Client.Paper.UI;

[UsedImplicitly]
[Virtual] // Arcane
public class PaperBoundUserInterface : BoundUserInterface // Arcane-Edit: Owner-local paper window factory
{
    [ViewVariables]
    private PaperWindow? _window;
    private Guid _saveId; // Arcane

    public PaperBoundUserInterface(EntityUid owner, Enum uiKey) : base(owner, uiKey)
    {
    }

    protected override void Open()
    {
        base.Open();

        _window = CreatePaperWindow(); // Arcane-Edit
        _window.OnSaved += InputOnTextEntered;
        SendMessage(new PaperEditModeQueryMessage()); // Arcane: Ask again after this BUI starts receiving messages.

        if (EntMan.TryGetComponent<PaperComponent>(Owner, out var paper))
        {
            _window.MaxInputLength = paper.ContentSize;
        }
        if (EntMan.TryGetComponent<PaperVisualsComponent>(Owner, out var visuals))
        {
            _window.InitVisuals(Owner, visuals);
        }
    }

    protected virtual PaperWindow CreatePaperWindow() => this.CreateWindow<PaperWindow>(); // Arcane

    protected override void UpdateState(BoundUserInterfaceState state)
    {
        base.UpdateState(state);
        _window?.Populate((PaperBoundUserInterfaceState) state);
    }

    private void InputOnTextEntered(string text)
    {
        // Arcane-Edit-Start
        // Retry the same in-flight operation; newer local edits stay in the window until its reply.
        if (_saveId == Guid.Empty)
            _saveId = Guid.NewGuid();
        SendMessage(new PaperInputTextMessage(text, _saveId, _window!.DraftRevision));
        // Arcane-Edit-End
    }

    // Arcane-Start
    protected override void ReceiveMessage(BoundUserInterfaceMessage message)
    {
        base.ReceiveMessage(message);
        if (message is PaperEditModeMessage mode)
        {
            _window?.SetEditing(mode.Editing);
        }
        else if (message is PaperSaveResultMessage result && _saveId != Guid.Empty && result.SaveId == _saveId)
        {
            _saveId = Guid.Empty;
            _window?.ApplySaveResult(result.Accepted, result.Revision, result.Conflict);
        }
    }
    // Arcane-End
}
