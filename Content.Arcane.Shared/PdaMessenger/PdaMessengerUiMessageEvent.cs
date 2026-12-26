using Content.Shared.CartridgeLoader;
using Robust.Shared.Serialization;

namespace Content.Arcane.Shared.PdaMessenger;

/// <summary>
/// Marker interface for UI actions dispatched by the Arcane PDA messenger client fragment.
/// </summary>
public interface IPdaMessengerUiMessagePayload;

/// <summary>
/// Client UI request to send a message to a selected recipient user ID.
/// </summary>
[Serializable, NetSerializable]
public sealed record PdaMessengerSendMessage(string RecipientId, string Text,
    Guid? ImageId = null, int? ReplyToId = null) : IPdaMessengerUiMessagePayload;

/// <summary>
/// Client selects a conversation, or clears selection when <see langword="null"/>.
/// </summary>
[Serializable, NetSerializable]
public sealed record PdaMessengerOpenConversation(string? ConversationId) : IPdaMessengerUiMessagePayload;

/// <summary>
/// Requests a receipt for delivered messages while their conversation is presented.
/// </summary>
/// <param name="ConversationId">The selected conversation.</param>
/// <param name="MessageIds">The delivered message rows currently presented.</param>
/// <param name="EnteredPresentation">Whether this is the first receipt evaluation after entering or refiltering the chat.</param>
[Serializable, NetSerializable]
public sealed record PdaMessengerAcknowledgeConversation(
    string ConversationId, int[] MessageIds, bool EnteredPresentation = false) : IPdaMessengerUiMessagePayload;

/// <summary>
/// Cartridge loader message envelope carrying a <see cref="IPdaMessengerUiMessagePayload"/>.
/// </summary>
[Serializable, NetSerializable]
public sealed class PdaMessengerUiMessageEvent(IPdaMessengerUiMessagePayload payload) : CartridgeMessageEvent
{
    /// <summary>
    /// Payload dispatched by the messenger fragment.
    /// </summary>
    public readonly IPdaMessengerUiMessagePayload Payload = payload;
}

[Serializable, NetSerializable]
public enum PdaMessengerPresence : byte
{
    Active,
    Inactive,
    DoNotDisturb,
}

[Serializable, NetSerializable]
public enum PdaMessengerAction : byte
{
    Mute,
    Unmute,
    Leave,
    Edit,
    Delete,
    Pin,
    Unpin,
    React,
    Forward,
    SaveImage,
    SetGroupIcon,
    EditGroup,
}

[Serializable, NetSerializable]
public sealed record PdaMessengerSetGroupIcon(string ConversationId, PdaMessengerGroupIcon? Icon) : IPdaMessengerUiMessagePayload;

/// <summary>
/// Atomically updates the title and icon of a group owned by the active card.
/// </summary>
[Serializable, NetSerializable]
public sealed record PdaMessengerEditGroup(string ConversationId, string Title, PdaMessengerGroupIcon? Icon,
    Guid RequestId = default) : IPdaMessengerUiMessagePayload;

/// <summary>
/// Reports whether the relay applied the exact group edit.
/// </summary>
[Serializable, NetSerializable]
public sealed class PdaMessengerGroupEditResult(Guid requestId, bool accepted) : BoundUserInterfaceMessage
{
    public readonly Guid RequestId = requestId;
    public readonly bool Accepted = accepted;
}

/// <summary>
/// Requests adding existing directory contacts to a group owned by the active card.
/// </summary>
[Serializable, NetSerializable]
public sealed record PdaMessengerAddGroupMembers(string ConversationId, List<string> Members) : IPdaMessengerUiMessagePayload;

[Serializable, NetSerializable]
public sealed record PdaMessengerCreateGroup(string Title, List<string> Members, Guid RequestId = default) : IPdaMessengerUiMessagePayload;

/// <summary>
/// Reports whether the relay committed the requested group.
/// </summary>
[Serializable, NetSerializable]
public sealed class PdaMessengerGroupCreateResult(Guid requestId, bool accepted) : BoundUserInterfaceMessage
{
    public readonly Guid RequestId = requestId;
    public readonly bool Accepted = accepted;
}

[Serializable, NetSerializable]
public sealed record PdaMessengerSetPresence(PdaMessengerPresence Presence) : IPdaMessengerUiMessagePayload;

[Serializable, NetSerializable]
public sealed record PdaMessengerSetBlocked(string UserId, bool Blocked) : IPdaMessengerUiMessagePayload;

/// <summary>
/// Requests a correlated message edit, separately from other context-menu actions.
/// </summary>
[Serializable, NetSerializable]
public sealed record PdaMessengerEditMessage(Guid RequestId, string ConversationId, int MessageId, string Text) : IPdaMessengerUiMessagePayload;

/// <summary>
/// Reports whether the relay applied the exact edit.
/// </summary>
[Serializable, NetSerializable]
public sealed class PdaMessengerEditResult(Guid requestId, bool accepted) : BoundUserInterfaceMessage
{
    public readonly Guid RequestId = requestId;
    public readonly bool Accepted = accepted;
}

[Serializable, NetSerializable]
public sealed record PdaMessengerCommand(PdaMessengerAction Action, string ConversationId,
    int MessageId = -1, string Text = "", byte Reaction = 0) : IPdaMessengerUiMessagePayload;
