using Robust.Shared.Serialization;

namespace Content.Arcane.Shared.PdaMessenger;

/// <summary>
/// A text-input pulse for the open conversation. Carries neither draft text nor a sender identity.
/// </summary>
[Serializable, NetSerializable]
public sealed record PdaMessengerTypingRequest(string ConversationId, string PeerId, bool Active) : IPdaMessengerUiMessagePayload;

/// <summary>
/// A transient indicator for the current card and conversation. A null name clears an existing indicator.
/// </summary>
[Serializable, NetSerializable]
public sealed class PdaMessengerTypingUiMessage(string viewer, string conversation, string author, string? name) : BoundUserInterfaceMessage
{
    public readonly string Viewer = viewer;
    public readonly string Conversation = conversation;
    public readonly string Author = author;
    public readonly string? Name = name;
}
