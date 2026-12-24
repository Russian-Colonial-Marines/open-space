using Content.Arcane.Shared.PdaMessenger;

namespace Content.Arcane.Server.PdaMessenger;

public sealed partial class PdaMessengerServerSystem
{
    /// <summary>
    /// Resolves only groups both cards currently belong to on the powered relay. The scoped profile
    /// originates from either their opened direct thread or a group in which both are current members.
    /// </summary>
    internal List<PdaMessengerCommonGroup> GetCommonGroups(Entity<PdaMessengerServerComponent> relay,
        EntityUid loader, string address, string viewer, string peer, string origin)
    {
        var result = new List<PdaMessengerCommonGroup>();
        if (!TryPreparePacketHandling(relay) || viewer == peer ||
            !relay.Comp.Directory.TryGetValue(viewer, out var registered) ||
            registered.Loader != loader || registered.Address != address ||
            _timing.CurTime - registered.LastSeen > relay.Comp.RegistrationTimeout ||
            !relay.Comp.UserConversations.TryGetValue(viewer, out var viewerGroups) ||
            !relay.Comp.UserConversations.TryGetValue(peer, out var peerGroups))
            return result;

        var hasOrigin = relay.Comp.Conversations.TryGetValue(origin, out var source);
        if (hasOrigin)
        {
            if (source == null || !HasBothMembers(source, viewer, peer))
                return result;
        }
        else if (origin != PdaMessengerConversation.GetId(viewer, peer) ||
                 !relay.Comp.Directory.TryGetValue(peer, out var target) || !target.Listed)
        {
            // A newly selected, public contact can be opened before it has a first post.
            return result;
        }

        foreach (var id in viewerGroups)
        {
            if (!id.StartsWith(PdaMessengerConversation.GroupPrefix, StringComparison.Ordinal) ||
                !peerGroups.Contains(id) ||
                !relay.Comp.Conversations.TryGetValue(id, out var group) ||
                !group.IsGroup || group.Title is not { Length: > 0 } title ||
                !HasBothMembers(group, viewer, peer))
                continue;

            result.Add(new PdaMessengerCommonGroup(id, title));
        }

        return result;
    }

    private static bool HasBothMembers(PdaMessengerConversation thread, string viewer, string peer)
        => thread.Participants.Exists(member => member.UserId == viewer) &&
           thread.Participants.Exists(member => member.UserId == peer);
}
