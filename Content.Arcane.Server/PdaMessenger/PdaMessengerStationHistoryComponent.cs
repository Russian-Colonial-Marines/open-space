using Content.Arcane.Shared.PdaMessenger;

namespace Content.Arcane.Server.PdaMessenger;

/// <summary>
/// Round-local conversation state shared by active relays on the same station.
/// </summary>
[RegisterComponent]
public sealed partial class PdaMessengerStationHistoryComponent : Component
{
    internal readonly Dictionary<string, PdaMessengerConversation> Conversations = new();
    internal readonly Dictionary<(string GroupId, string UserId), int> GroupHistoryStarts = new();
    internal readonly Dictionary<string, HashSet<string>> UserConversations = new();
}
