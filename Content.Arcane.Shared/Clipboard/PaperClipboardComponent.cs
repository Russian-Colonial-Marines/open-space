using Robust.Shared.GameStates;
using Robust.Shared.Serialization;

namespace Content.Arcane.Shared.Clipboard;

/// <summary>
///     Adds a document list to a clipboard's existing document storage and pen slot.
/// </summary>
[RegisterComponent, NetworkedComponent]
public sealed partial class PaperClipboardComponent : Component
{
    public const string PenSlot = "pen_slot";
    public const int TitleLimit = 64;

    /// <summary>
    ///     Validates the raw draft before trimming; the same bounds apply to client and server.
    /// </summary>
    public static bool TryNormalizeTitle(string? draft, out string title)
    {
        title = string.Empty;
        if (draft == null || draft.Length > TitleLimit)
            return false;

        foreach (var character in draft)
            if (char.IsControl(character))
                return false;

        title = draft.Trim();
        return title.Length != 0;
    }
}

[Serializable, NetSerializable]
public enum PaperClipboardUiKey : byte
{
    Key,
}

[Serializable, NetSerializable]
public enum PaperClipboardAction : byte
{
    Read,
    Write,
    Sign,
    Rename,
    Eject,
    EjectPen,
}

[Serializable, NetSerializable]
public sealed class PaperClipboardMessage(PaperClipboardAction action, NetEntity paper = default, string title = "",
    PaperClipboardName? expectedName = null, Guid requestId = default)
    : BoundUserInterfaceMessage
{
    public readonly PaperClipboardAction Action = action;
    public readonly NetEntity Paper = paper;
    public readonly string Title = title;
    public readonly PaperClipboardName? ExpectedName = expectedName;
    public readonly Guid RequestId = requestId;
}

[Serializable, NetSerializable]
public sealed class PaperClipboardRenameResult(Guid requestId, bool accepted, PaperClipboardName? currentName = null)
    : BoundUserInterfaceMessage
{
    public readonly Guid RequestId = requestId;
    public readonly bool Accepted = accepted;
    public readonly PaperClipboardName? CurrentName = currentName;
}

[Serializable, NetSerializable]
public sealed class PaperClipboardState(PaperClipboardName? pen, PaperClipboardRow[] papers) : BoundUserInterfaceState
{
    public readonly PaperClipboardName? Pen = pen;
    public readonly PaperClipboardRow[] Papers = papers;
}

[Serializable, NetSerializable]
public readonly record struct PaperClipboardRow(NetEntity Entity, PaperClipboardName Name, bool IsPaper);

/// <summary>
///     Identifies either a default prototype name to localize on the client or a literal name override.
/// </summary>
[Serializable, NetSerializable]
public readonly record struct PaperClipboardName(string? PrototypeId, string? Literal);
