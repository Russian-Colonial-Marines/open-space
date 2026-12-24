using System.Linq;
using Content.Arcane.Shared.PdaMessenger;
using Content.Shared.DeviceNetwork.Events;

namespace Content.Arcane.Server.PdaMessenger;

public sealed partial class PdaMessengerServerSystem
{
    private void OnAddGroupMembers(Entity<PdaMessengerServerComponent> ent,
        ref DeviceNetworkPacketEvent<PdaMessengerAddGroupMembersPayload> args)
    {
        var request = args.Data;
        if (!TryPreparePacketHandling(ent) ||
            !ent.Comp.Directory.TryGetValue(request.SenderId, out var sender) ||
            sender.Loader != args.Sender.Owner || sender.Address != args.SenderAddress ||
            !ent.Comp.Conversations.TryGetValue(request.ConversationId, out var conversation) ||
            !conversation.IsGroup || conversation.CreatorId != request.SenderId ||
            !conversation.Participants.Exists(contact => contact.UserId == request.SenderId) ||
            request.Members is not { Count: > 0 } ||
            request.Members.Count > PdaMessengerConversation.MaxGroupSize - conversation.Participants.Count)
            return;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var existing in conversation.Participants)
            seen.Add(existing.UserId);

        var additions = new List<PdaMessengerContact>(request.Members.Count);
        foreach (var id in request.Members)
        {
            if (string.IsNullOrEmpty(id) || !seen.Add(id) ||
                !ent.Comp.Directory.TryGetValue(id, out var member) ||
                !member.Listed || AtGroupLimit(ent.Comp, id) ||
                _cartridges.Blocks(member.Loader, id, request.SenderId) ||
                _cartridges.Blocks(sender.Loader, request.SenderId, id))
                return;

            additions.Add(member.Contact);
        }

        // At this point the full batch is valid. Rejoining starts at the same boundary as a fresh invitation.
        foreach (var member in additions)
        {
            conversation.Participants.Add(member);
            ent.Comp.GroupHistoryStarts[(conversation.Id, member.UserId)] = _nextMessageId;
            RegisterUserConversation(ent, member.UserId, conversation.Id);
        }

        // This is station history, not a fictional post by the creator. Refresh preserves the
        // text without emitting live message notifications or exposing pre-join entries.
        var notice = new PdaMessengerMessage(_nextMessageId++, string.Empty, string.Empty, _gameTicker.RoundDuration(),
            IsRead: true, GroupMembersAdded: string.Join(", ", additions.Select(member => member.Name)))
        {
            SentOn = _stationDate,
        };
        conversation.AddMessage(notice, _historyCap);
        conversation.Revision++;
        RefreshMembers(ent, conversation);
    }

    private static int FirstVisibleMessageId(PdaMessengerServerComponent server, string groupId, string userId)
        => server.GroupHistoryStarts.GetValueOrDefault((groupId, userId));

    private static PdaMessengerMessage VisibleQuote(PdaMessengerMessage message, int firstVisibleId)
        => message.ReplyToId is { } id && id < firstVisibleId ? message with { ReplyToId = null } : message;

    // Both reconnect and refresh must use the recipient's slice, not the canonical thread.
    private static PdaMessengerConversation SnapshotFor(PdaMessengerServerComponent server,
        PdaMessengerConversation conversation, string userId, List<PdaMessengerMessage>? messages = null)
    {
        var firstVisible = FirstVisibleMessageId(server, conversation.Id, userId);
        if (firstVisible == 0)
            return conversation.Snapshot(messages);

        if (messages == null)
        {
            messages = new List<PdaMessengerMessage>();
            foreach (var message in conversation.Messages)
            {
                if (message.Id >= firstVisible)
                    messages.Add(VisibleQuote(message, firstVisible));
            }
        }

        var snapshot = conversation.Snapshot(messages);
        if (snapshot.PinnedMessageId is { } id && id < firstVisible)
            snapshot.PinnedMessageId = null;
        return snapshot;
    }
}
