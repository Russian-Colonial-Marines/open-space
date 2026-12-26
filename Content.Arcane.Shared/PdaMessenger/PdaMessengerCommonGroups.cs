using Robust.Shared.Serialization;

namespace Content.Arcane.Shared.PdaMessenger;

/// <summary>
/// Looks up groups shared with the personal profile open over the current conversation.
/// </summary>
[Serializable, NetSerializable]
public sealed record PdaMessengerCommonGroupsRequest(Guid RequestId, string PeerId) : IPdaMessengerUiMessagePayload;

/// <summary>
/// A group link already available to the viewing ID. This contains no roster or unrelated group metadata.
/// </summary>
[Serializable, NetSerializable]
public readonly record struct PdaMessengerCommonGroup(string ConversationId, string Title);

/// <summary>
/// Private reply to the requesting actor on its current PDA, not a replicated directory field.
/// </summary>
[Serializable, NetSerializable]
public sealed class PdaMessengerCommonGroupsReply(
    Guid requestId, string viewerId, string peerId, List<PdaMessengerCommonGroup> groups) : BoundUserInterfaceMessage
{
    /// <summary>
    /// Client-generated identity of the specific lookup currently shown.
    /// </summary>
    public readonly Guid RequestId = requestId;

    /// <summary>
    /// Registered ID that made the lookup.
    /// </summary>
    public readonly string ViewerId = viewerId;

    /// <summary>
    /// NanoMax messenger ID of the contact whose common groups were requested.
    /// </summary>
    public readonly string PeerId = peerId;

    /// <summary>
    /// Authoritative intersection, without memberships of either ID outside it.
    /// </summary>
    public readonly List<PdaMessengerCommonGroup> Groups = groups;
}
