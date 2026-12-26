using Content.Shared.DeviceNetwork;
using Robust.Shared.Serialization;

namespace Content.Arcane.Shared.PdaMessenger;

/// <summary>
/// Confirms a forward from the sender's readable history to a real conversation.
/// </summary>
[Serializable, NetSerializable]
public sealed record PdaMessengerForwardMessage(Guid RequestId, string SourceConversation, int MessageId,
    string Recipient, string Comment, bool HideAuthor, int SourceContentRevision) : IPdaMessengerUiMessagePayload;

/// <summary>
/// Reports whether the forward (including its optional separate comment) was accepted.
/// </summary>
[Serializable, NetSerializable]
public sealed class PdaMessengerForwardResult(Guid requestId, bool accepted) : BoundUserInterfaceMessage
{
    public readonly Guid RequestId = requestId;
    public readonly bool Accepted = accepted;
}

public partial record struct PdaMessengerMessage
{
    /// <summary>
    /// Relay station that supplied this direct message to the card, if known.
    /// </summary>
    public NetEntity? SourceStation { get; init; }

    public bool Forwarded { get; init; }
    public string? ForwardedAuthor { get; init; }

    /// <summary>
    /// Changes only when the content of this message is edited.
    /// </summary>
    public int ContentRevision { get; init; }

    /// <summary>
    /// Historical display name for a former group member; not a contact or membership record.
    /// </summary>
    public string? FormerSenderName { get; init; }

    /// <summary>
    /// The relay's in-game calendar day of delivery; absent for earlier history.
    /// </summary>
    public DateTime? SentOn { get; init; }
}

/// <summary>
/// Station-local relay request; contains only references rather than client-supplied original content.
/// </summary>
public partial record struct PdaMessengerForwardPayload : INetworkPayload
{
    /// <summary>
    /// Server-issued operation ID used to correlate the relay result; <see langword="null"/> means no receipt was requested.
    /// </summary>
    [DataField]
    public Guid? ReceiptId;
    /// <summary>
    /// NanoMax ID of the sender, verified against the registered source PDA.
    /// </summary>
    [DataField]
    public string SenderId;
    /// <summary>
    /// Conversation ID in the sender's readable history that contains the original message.
    /// </summary>
    [DataField]
    public string SourceConversation;
    /// <summary>
    /// ID of the retained source message to forward from <see cref="SourceConversation"/>.
    /// </summary>
    [DataField]
    public int MessageId;
    /// <summary>
    /// Destination NanoMax contact ID or group conversation ID.
    /// </summary>
    [DataField]
    public string Recipient;
    /// <summary>
    /// Optional text to send before the forward as a separate message; an empty string sends only the forward.
    /// </summary>
    [DataField]
    public string Comment;
    /// <summary>
    /// Whether to omit the original author's name from the forwarded entry.
    /// </summary>
    [DataField]
    public bool HideAuthor;
    /// <summary>
    /// Version of the source message confirmed in the preview; a mismatch rejects the whole operation.
    /// </summary>
    [DataField]
    public int SourceContentRevision;
}
