using Content.Arcane.Shared.Forensics;

namespace Content.Arcane.Client.Forensics;

public sealed class ArcaneForensicSpooferBoundUserInterface(EntityUid owner, Enum uiKey) : BoundUserInterface(owner, uiKey)
{
    private ArcaneForensicSpooferWindow? _window;

    protected override void Open()
    {
        base.Open();

        _window = this.CreateWindow<ArcaneForensicSpooferWindow>();
        _window.Command += SendMessage;
    }

    protected override void UpdateState(BoundUserInterfaceState state)
    {
        base.UpdateState(state);

        if (state is ForensicSpooferState spoofer)
            _window?.Refresh(spoofer);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && _window != null)
        {
            _window.Command -= SendMessage;
            _window = null;
        }

        base.Dispose(disposing);
    }
}
