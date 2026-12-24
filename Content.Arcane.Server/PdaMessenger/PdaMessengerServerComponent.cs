using Content.Arcane.Shared.PdaMessenger;

namespace Content.Arcane.Server.PdaMessenger;

/// <summary>
/// Station messenger server storing online directory entries and conversation history.
/// </summary>
[RegisterComponent, Access(typeof(PdaMessengerServerSystem))]
public sealed partial class PdaMessengerServerComponent : Component
{
    /// <summary>
    /// Registered messenger users keyed by user ID.
    /// </summary>
    [ViewVariables]
    public Dictionary<string, PdaMessengerDirectoryEntry> Directory = new();

    /// <summary>
    /// Monotonically increasing version bumped whenever <see cref="Directory"/> membership or metadata changes.
    /// </summary>
    [ViewVariables]
    public int DirectoryVersion = 1;

    /// <summary>
    /// Whether <see cref="CachedContacts"/> must be rebuilt before serving the next registration response.
    /// </summary>
    [ViewVariables]
    public bool DirectoryDirty = true;

    /// <summary>
    /// Pre-sorted contact list rebuilt lazily when <see cref="DirectoryDirty"/> is set.
    /// </summary>
    [ViewVariables]
    public List<PdaMessengerContact> CachedContacts = new();

    /// <summary>
    /// Stored direct conversations keyed by conversation ID.
    /// </summary>
    [ViewVariables]
    public Dictionary<string, PdaMessengerConversation> Conversations = new();

    /// <summary>
    /// First message ID visible to a newly added member, keyed by group and user; omitted for original members.
    /// </summary>
    [ViewVariables]
    public Dictionary<(string GroupId, string UserId), int> GroupHistoryStarts = new();

    /// <summary>
    /// Index of conversation IDs each user participates in, keyed by user ID.
    /// </summary>
    [ViewVariables]
    public Dictionary<string, HashSet<string>> UserConversations = new();

    /// <summary>
    /// Grace window before an unrefreshed registration expires from the online directory.
    /// </summary>
    [DataField]
    public TimeSpan RegistrationTimeout = TimeSpan.FromSeconds(45);
}

/// <summary>
/// Active directory entry linking a user identity to their currently registered PDA address.
/// </summary>
public readonly record struct PdaMessengerDirectoryEntry(
    string Address,
    EntityUid Loader,
    PdaMessengerContact Contact,
    TimeSpan LastSeen,
    bool Listed = true);
