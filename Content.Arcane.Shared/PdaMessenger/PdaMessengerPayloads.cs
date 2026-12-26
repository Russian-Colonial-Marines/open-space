using Content.Shared.DeviceNetwork;

namespace Content.Arcane.Shared.PdaMessenger;

/// <summary>
/// Sent by a PDA cartridge to register its inserted card with the station's messenger server.
/// </summary>
public partial record struct PdaMessengerRegisterPayload : INetworkPayload
{
    /// <summary>
    /// Identity currently carried on the PDA's ID card.
    /// </summary>
    [DataField]
    public PdaMessengerContact User;

    /// <summary>
    /// Directory version already cached by the PDA, or -1 if uncached.
    /// </summary>
    [DataField]
    public int KnownDirectoryVersion;

    /// <summary>
    /// Whether this ID card should appear in the station messenger directory.
    /// </summary>
    [DataField]
    public bool Listed;
}

/// <summary>
/// Sent by a PDA cartridge when its ID card is ejected or the device leaves play so the server drops its registration immediately.
/// </summary>
public partial record struct PdaMessengerUnregisterPayload : INetworkPayload
{
    /// <summary>
    /// Messenger ID that is no longer mounted at the sending PDA address.
    /// </summary>
    [DataField]
    public string UserId;
}

/// <summary>
/// Server reply to <see cref="PdaMessengerRegisterPayload"/> carrying the latest directory version and changed contact list.
/// </summary>
public partial record struct PdaMessengerContactsPayload : INetworkPayload
{
    /// <summary>
    /// Monotonic version of the server's active contact directory.
    /// </summary>
    [DataField]
    public int DirectoryVersion;

    /// <summary>
    /// Sorted list of registered crew, or <see langword="null"/> when the PDA already holds <see cref="DirectoryVersion"/>.
    /// </summary>
    [DataField]
    public List<PdaMessengerContact>? Contacts;

    /// <summary>
    /// Registered hidden peers of this card's existing conversations, not part of the public directory.
    /// </summary>
    [DataField]
    public HashSet<string> OnlineHiddenPeers;
}

/// <summary>
/// Sent by a PDA cartridge to transmit a direct message to another registered crew member.
/// </summary>
public partial record struct PdaMessengerSendPayload : INetworkPayload
{
    /// <summary>
    /// Registered user ID of the sender.
    /// </summary>
    [DataField]
    public string SenderId;

    /// <summary>
    /// Registered user ID of the recipient.
    /// </summary>
    [DataField]
    public string RecipientId;

    /// <summary>
    /// Unformatted message text.
    /// </summary>
    [DataField]
    public string Text;

    /// <summary>
    /// ID of the optional attachment checked by the sending cartridge; <see langword="null"/> for text-only messages.
    /// </summary>
    [DataField]
    public Guid? ImageId;

    /// <summary>
    /// ID of the visible message being replied to in the same conversation; <see langword="null"/> for a new message.
    /// </summary>
    [DataField]
    public int? ReplyToId;
}

/// <summary>
/// Delivered by the server to both recipient and sender PDAs once a message is accepted and stored.
/// </summary>
public partial record struct PdaMessengerDeliverPayload : INetworkPayload
{
    /// <summary>
    /// Target user ID whose PDA copy should store this message.
    /// </summary>
    [DataField]
    public string RecipientId;

    /// <summary>
    /// Canonical conversation identifier.
    /// </summary>
    [DataField]
    public string ConversationId;

    /// <summary>
    /// Latest participant contact metadata for the thread.
    /// </summary>
    [DataField]
    public List<PdaMessengerContact> Participants;

    /// <summary>
    /// Delivered message payload.
    /// </summary>
    [DataField]
    public PdaMessengerMessage Message;

    /// <summary>
    /// Current relay revision for non-append changes to this conversation.
    /// </summary>
    [DataField]
    public int Revision;

    /// <summary>
    /// Group conversation title; <see langword="null"/> identifies a direct conversation.
    /// </summary>
    [DataField]
    public string? Title;

    /// <summary>
    /// NanoMax ID of the current group owner; <see langword="null"/> for direct conversations.
    /// </summary>
    [DataField]
    public string? CreatorId;
}

/// <summary>
/// Sent by a PDA cartridge to request missing message deltas for the inserted card.
/// </summary>
public partial record struct PdaMessengerHistoryRequestPayload : INetworkPayload
{
    /// <summary>
    /// Messenger user ID whose missed messages are requested.
    /// </summary>
    [DataField]
    public string UserId;

    /// <summary>
    /// All message IDs already cached locally per conversation ID.
    /// </summary>
    [DataField]
    public Dictionary<string, HashSet<int>> KnownMessageIds;

    /// <summary>
    /// Non-append revisions cached by the requesting PDA per conversation; a missing or stale revision requires an authorized snapshot.
    /// </summary>
    [DataField]
    public Dictionary<string, int> Revisions;

    /// <summary>
    /// Whether this delta refreshes a still-inserted ID card rather than loading a different card.
    /// </summary>
    [DataField]
    public bool CountUnread;
}

/// <summary>
/// Server reply to <see cref="PdaMessengerHistoryRequestPayload"/> carrying station history and revoked group membership.
/// </summary>
public partial record struct PdaMessengerHistoryPayload : INetworkPayload
{
    /// <summary>
    /// Messenger user ID that the history slice belongs to.
    /// </summary>
    [DataField]
    public string UserId;

    /// <summary>
    /// Conversations containing messages newer than those already known by the PDA.
    /// </summary>
    [DataField]
    public List<PdaMessengerConversation> Conversations;

    /// <summary>
    /// Known groups belonging to this station that the requesting card may no longer read.
    /// </summary>
    [DataField]
    public List<string>? RevokedGroupIds;

    /// <summary>
    /// Carries the registration refresh policy back to the requesting cartridge.
    /// </summary>
    [DataField]
    public bool CountUnread;
}

/// <summary>
/// A new group is registered only after the station validates all requested participants.
/// </summary>
public partial record struct PdaMessengerGroupPayload : INetworkPayload
{
    /// <summary>
    /// NanoMax ID of the registered card creating the group; this ID becomes its owner.
    /// </summary>
    [DataField]
    public string SenderId;

    /// <summary>
    /// Proposed group title, trimmed and validated by the relay.
    /// </summary>
    [DataField]
    public string Title;

    /// <summary>
    /// NanoMax IDs of the initial invitees; the relay adds the sender separately.
    /// </summary>
    [DataField]
    public List<string> Members;

    /// <summary>
    /// Server-generated receipt for the relay's committed group ID.
    /// </summary>
    [DataField]
    public Guid? CreationReceiptId;
}

/// <summary>
/// A registered creator requests adding current directory members to an existing group.
/// </summary>
public partial record struct PdaMessengerAddGroupMembersPayload : INetworkPayload
{
    /// <summary>
    /// NanoMax ID of the registered card requesting additions; it must own the group.
    /// </summary>
    [DataField]
    public string SenderId;

    /// <summary>
    /// ID of the existing group that will receive the new members.
    /// </summary>
    [DataField]
    public string ConversationId;

    /// <summary>
    /// NanoMax IDs of distinct listed contacts not already in the group.
    /// </summary>
    [DataField]
    public List<string> Members;
}

/// <summary>
/// Non-append changes need a new revision so offline cards can replace stale entries on reconnect.
/// </summary>
public partial record struct PdaMessengerMutationPayload : INetworkPayload
{
    /// <summary>
    /// Server-issued operation ID used to correlate the relay's edit result, not a UI token; <see langword="null"/> means no receipt was requested.
    /// </summary>
    [DataField]
    public Guid? MutationReceiptId;

    /// <summary>
    /// NanoMax ID of the registered card making the request.
    /// </summary>
    [DataField]
    public string SenderId;

    /// <summary>
    /// Canonical conversation that the request targets; the sender must be a participant.
    /// </summary>
    [DataField]
    public string ConversationId;

    /// <summary>
    /// Retained message targeted by a message action; ignored for group-wide changes and read requests.
    /// </summary>
    [DataField]
    public int MessageId;

    /// <summary>
    /// Mutation to apply when <see cref="MarkRead"/> is not set.
    /// </summary>
    [DataField]
    public PdaMessengerAction Action;

    /// <summary>
    /// New text for an edit or new title for a group edit; unused by other actions.
    /// </summary>
    [DataField]
    public string Text;

    /// <summary>
    /// Whether this is a read receipt for <see cref="ReadMessageIds"/> rather than a mutation.
    /// </summary>
    [DataField]
    public bool MarkRead;

    /// <summary>
    /// IDs of visible incoming messages acknowledged by the viewer; <see langword="null"/> is invalid for a read request.
    /// </summary>
    [DataField]
    public List<int>? ReadMessageIds;

    /// <summary>
    /// Group badge chosen for a group edit; <see langword="null"/> clears the badge and restores the initials.
    /// </summary>
    [DataField]
    public PdaMessengerGroupIcon? GroupIcon;

    /// <summary>
    /// Index in the fixed reaction set, used only for a reaction mutation.
    /// </summary>
    [DataField]
    public byte Reaction;
}

/// <summary>
/// Sends an authoritative replacement to one member, or revokes the thread on exit.
/// </summary>
public partial record struct PdaMessengerRefreshPayload : INetworkPayload
{
    /// <summary>
    /// NanoMax ID of the card whose local copy is refreshed or revoked.
    /// </summary>
    [DataField]
    public string RecipientId;

    /// <summary>
    /// Canonical conversation ID to refresh or remove from that card.
    /// </summary>
    [DataField]
    public string ConversationId;

    /// <summary>
    /// Authorized conversation snapshot for this card; <see langword="null"/> revokes its local copy.
    /// </summary>
    [DataField]
    public PdaMessengerConversation? Conversation;

    /// <summary>
    /// Whether the recipient's PDA should open the supplied conversation after refreshing it.
    /// </summary>
    [DataField]
    public bool Open;
}
