using Content.Arcane.Shared.PdaMessenger;

namespace Content.Arcane.Server.PdaMessenger;

/// <summary>
/// Server-side state for the Arcane PDA messenger cartridge program.
/// </summary>
[RegisterComponent, Access(typeof(PdaMessengerCartridgeSystem))]
public sealed partial class PdaMessengerCartridgeComponent : Component
{
    /// <summary>
    /// Inserted ID card's identity from the most recent registration, or <see langword="null"/> if absent.
    /// </summary>
    [ViewVariables]
    public PdaMessengerContact? User;

    /// <summary>
    /// Address of the active messenger server that last confirmed registration, or <see langword="null"/> if unreachable.
    /// </summary>
    [ViewVariables]
    public string? Server;

    /// <summary>
    /// Last directory version synchronized from <see cref="Server"/>.
    /// </summary>
    [ViewVariables]
    public int KnownDirectoryVersion = -1;

    /// <summary>
    /// Online contacts excluding <see cref="User"/>, kept sorted by name.
    /// </summary>
    [ViewVariables]
    public List<PdaMessengerContact> Contacts = new();

    /// <summary>
    /// Availability of hidden peers with whom the current card already has a conversation.
    /// </summary>
    [ViewVariables]
    public HashSet<string> OnlineHiddenPeers = new(StringComparer.Ordinal);

    /// <summary>
    /// Cached per-card local conversation copies keyed by user ID, then conversation ID.
    /// </summary>
    [ViewVariables]
    public Dictionary<string, Dictionary<string, PdaMessengerConversation>> History = new();

    /// <summary>
    /// Unread message IDs keyed by conversation ID, sourced from the mounted card.
    /// </summary>
    [ViewVariables]
    public Dictionary<string, HashSet<int>> Unread = new();

    /// <summary>
    /// Currently open conversation identifier while the user is actively viewing this program, or <see langword="null"/>.
    /// </summary>
    [ViewVariables]
    public string? OpenConversation;

    [ViewVariables]
    public int? FirstUnreadMessageId;

    [ViewVariables]
    public int ReplyFocusVersion;

    /// <summary>
    /// Reason the holder cannot send messages as last reported to the UI, or <see langword="null"/>.
    /// </summary>
    [ViewVariables]
    public LocId? SendBlocked;
}
