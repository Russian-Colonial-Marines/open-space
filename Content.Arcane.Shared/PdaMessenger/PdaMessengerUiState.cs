using Content.Arcane.Shared.NanoGallery;
using Robust.Shared.Serialization;

namespace Content.Arcane.Shared.PdaMessenger;

/// <summary>
/// Connection and account readiness status reported to the messenger client UI.
/// </summary>
[Serializable, NetSerializable]
public enum PdaMessengerStatus : byte
{
    /// <summary>
    /// Connected to the station's active messenger server with a registered ID card.
    /// </summary>
    Connected,

    /// <summary>
    /// No ID card with a messenger identity is currently inserted in the PDA.
    /// </summary>
    NoId,

    /// <summary>
    /// No powered messenger server is reachable on the station network.
    /// </summary>
    NoServer,

    /// <summary>
    /// PDA messaging is disabled by server CVar configuration.
    /// </summary>
    Disabled,
}

/// <summary>
/// Snapshot UI state replicated to an open PDA running the Arcane messenger program.
/// Contains compact summaries for all threads and full messages only for the active thread.
/// </summary>
[Serializable, NetSerializable]
public sealed class PdaMessengerUiState(
    PdaMessengerStatus status,
    PdaMessengerContact? self,
    List<PdaMessengerContact> contacts,
    List<PdaMessengerConversationSummary> conversations,
    string? activeConversationId,
    List<PdaMessengerMessage> activeMessages,
    LocId? sendBlocked) : BoundUserInterfaceState
{
    /// <summary>
    /// Current connection status.
    /// </summary>
    public readonly PdaMessengerStatus Status = status;

    /// <summary>
    /// Current ID card user info, or <see langword="null"/> if no ID card is mounted.
    /// </summary>
    public readonly PdaMessengerContact? Self = self;

    /// <summary>
    /// Alphabetically sorted online contacts excluding the local user.
    /// </summary>
    public readonly List<PdaMessengerContact> Contacts = contacts;

    /// <summary>
    /// Conversation summaries ordered by most recent message ID descending.
    /// </summary>
    public readonly List<PdaMessengerConversationSummary> Conversations = conversations;

    /// <summary>
    /// Currently open conversation identifier on this PDA, or <see langword="null"/>.
    /// </summary>
    public readonly string? ActiveConversationId = activeConversationId;

    /// <summary>
    /// Messages belonging to <see cref="ActiveConversationId"/>, or empty when none is open.
    /// </summary>
    public readonly List<PdaMessengerMessage> ActiveMessages = activeMessages;

    /// <summary>
    /// Localization ID explaining why the holder cannot send messages, or <see langword="null"/> if permitted.
    /// </summary>
    public readonly LocId? SendBlocked = sendBlocked;

    public List<PdaMessengerContact> ActiveParticipants = new();

    /// <summary>
    /// Members of the active group with registered PDAs; null when the directory is unavailable.
    /// </summary>
    public int? ActiveGroupOnlineCount;
    public int? PinnedMessageId;
    public int? FirstUnreadMessageId;

    /// <summary>
    /// Changes when a game chat shortcut explicitly requests focus, even for the same conversation.
    /// </summary>
    public int ReplyFocusVersion;

    public HashSet<string> MutedConversationIds = new();
    public HashSet<string> BlockedUserIds = new();
    public List<PdaMediaEntry> Gallery = new();
}
