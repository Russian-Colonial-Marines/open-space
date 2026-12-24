using System;

namespace Content.Arcane.Client.Clipboard;

/// <summary>
/// Tracks the one outstanding acknowledgement for the clipboard rename editor.
/// </summary>
internal struct PaperClipboardRenameRequest
{
    private static readonly TimeSpan AcknowledgementTimeout = TimeSpan.FromSeconds(5);
    private Guid _id;
    private TimeSpan _deadline;

    public readonly bool Pending => _id != Guid.Empty;

    public bool TryStart(TimeSpan now, out Guid id)
    {
        id = Guid.Empty;
        if (Pending)
            return false;

        id = _id = Guid.NewGuid();
        _deadline = now + AcknowledgementTimeout;
        return true;
    }

    public bool TryComplete(Guid id)
    {
        if (!Pending || id != _id)
            return false;

        _id = Guid.Empty;
        return true;
    }

    public bool TryExpire(TimeSpan now)
    {
        if (!Pending || now < _deadline)
            return false;

        _id = Guid.Empty;
        return true;
    }
}
