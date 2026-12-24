using Content.Arcane.Shared.PdaMessenger;
using Content.Shared.Chat;

namespace Content.Arcane.Server.PdaMessenger;

/// <summary>
/// Assigns a stable messenger user ID to an ID card so its conversations follow the card between PDAs.
/// </summary>
[RegisterComponent, Access(typeof(PdaMessengerCartridgeSystem), typeof(PdaMessengerPortraitSystem))]
public sealed partial class PdaMessengerIdComponent : Component
{
    /// <summary>
    /// Persistent per-round messenger identifier assigned during map initialization unless preset in YAML.
    /// </summary>
    [DataField]
    public string? UserId;

    /// <summary>
    /// Whether this ID card is shown in the station messenger contact directory.
    /// </summary>
    [DataField]
    public bool Listed = true;

    /// <summary>
    /// Public appearance and assigned job at spawn, independent of equipped items and chosen loadouts.
    /// </summary>
    [ViewVariables]
    public ArrivalPortraitSnapshot? Portrait;

    /// <summary>
    /// Session account to which this character ID was issued, never replicated to clients.
    /// </summary>
    [ViewVariables]
    public NetUserId? ChatOwner;

    [ViewVariables]
    public PdaMessengerPresence Presence;

    [ViewVariables]
    public readonly HashSet<string> MutedConversationIds = new();

    [ViewVariables]
    public readonly HashSet<string> BlockedUserIds = new();

    [ViewVariables]
    public readonly Dictionary<string, PdaMessengerConversation> History = new();

    [ViewVariables]
    public readonly Dictionary<string, HashSet<int>> Unread = new();

    [ViewVariables]
    public TimeSpan NextPost;
}
