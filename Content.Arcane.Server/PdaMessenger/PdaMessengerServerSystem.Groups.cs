using System.Linq;
using Content.Arcane.Shared.PdaMessenger;
using Content.Shared.DeviceNetwork.Events;

namespace Content.Arcane.Server.PdaMessenger;

public sealed partial class PdaMessengerServerSystem
{
    private const int MaxGroupsPerMember = 32;
    private int _nextGroupId;

    private void OnCreateGroup(Entity<PdaMessengerServerComponent> ent, ref DeviceNetworkPacketEvent<PdaMessengerGroupPayload> args)
    {
        var request = args.Data;
        if (!TryPreparePacketHandling(ent) ||
            !ent.Comp.Directory.TryGetValue(request.SenderId, out var sender) ||
            sender.Loader != args.Sender.Owner || sender.Address != args.SenderAddress ||
            request.Members is not { Count: > 0 and < PdaMessengerConversation.MaxGroupSize } ||
            !PdaMessengerConversation.TryTitle(request.Title, out var title) ||
            AtGroupLimit(ent.Comp, request.SenderId))
            return;

        var members = new List<PdaMessengerContact> { sender.Contact };
        var seen = new HashSet<string> { request.SenderId };
        foreach (var id in request.Members)
        {
            if (!seen.Add(id) || !ent.Comp.Directory.TryGetValue(id, out var member) ||
                !member.Listed || AtGroupLimit(ent.Comp, id) ||
                _cartridges.Blocks(member.Loader, id, request.SenderId) ||
                _cartridges.Blocks(sender.Loader, request.SenderId, id))
                return;

            members.Add(member.Contact);
        }

        var conversation = new PdaMessengerConversation
        {
            Id = PdaMessengerConversation.GroupPrefix + ++_nextGroupId,
            IsGroup = true,
            Title = title,
            CreatorId = request.SenderId,
            Participants = members,
        };
        ent.Comp.Conversations.Add(conversation.Id, conversation);
        foreach (var member in members)
            RegisterUserConversation(ent, member.UserId, conversation.Id);

        if (request.CreationReceiptId is { } receipt)
            _cartridges.ConfirmGroupCreated(receipt, conversation.Id);

        RefreshMembers(ent, conversation, request.SenderId);
    }

    private static bool AtGroupLimit(PdaMessengerServerComponent server, string userId)
        => server.UserConversations.TryGetValue(userId, out var ids)
           && ids.Count(id => id.StartsWith(PdaMessengerConversation.GroupPrefix, StringComparison.Ordinal)) >= MaxGroupsPerMember;

    private void OnMutation(Entity<PdaMessengerServerComponent> ent, ref DeviceNetworkPacketEvent<PdaMessengerMutationPayload> args)
    {
        var data = args.Data;
        if (!TryPreparePacketHandling(ent) ||
            !ent.Comp.Directory.TryGetValue(data.SenderId, out var sender) ||
            sender.Loader != args.Sender.Owner || sender.Address != args.SenderAddress ||
            !ent.Comp.Conversations.TryGetValue(data.ConversationId, out var conversation) ||
            !conversation.Participants.Exists(member => member.UserId == data.SenderId))
            return;

        if (data.Action == PdaMessengerAction.SetGroupIcon && !data.MarkRead)
        {
            if (!TrySetGroupIcon(conversation, data.SenderId, data.GroupIcon))
                return;
        }
        else if (data.Action == PdaMessengerAction.EditGroup && !data.MarkRead)
        {
            if (!TryEditGroup(conversation, data.SenderId, data.Text, data.GroupIcon))
                return;

            if (data.MutationReceiptId is { } receipt)
                _cartridges.ConfirmMutation(receipt);
        }
        else if (data.MarkRead)
        {
            if (data.ReadMessageIds is not { Count: > 0 } ids || ids.Count > _historyCap ||
                !conversation.MarkRead(data.SenderId, FirstVisibleMessageId(ent.Comp, conversation.Id, data.SenderId),
                    new HashSet<int>(ids)))
                return;
        }
        else if (data.Action == PdaMessengerAction.Leave && conversation.IsGroup)
        {
            conversation.Participants.RemoveAll(member => member.UserId == data.SenderId);
            if (conversation.CreatorId == data.SenderId)
                conversation.CreatorId = conversation.Participants.Count == 0 ? null : conversation.Participants[0].UserId;

            // Keep the author's label on retained posts, without keeping the former member in the roster.
            for (var i = 0; i < conversation.Messages.Count; i++)
            {
                var message = conversation.Messages[i];
                if (message.SenderId == data.SenderId && message.FormerSenderName == null)
                    conversation.Messages[i] = message with { FormerSenderName = sender.Contact.Name };
            }

            ent.Comp.GroupHistoryStarts.Remove((conversation.Id, data.SenderId));
            ent.Comp.UserConversations[data.SenderId].Remove(conversation.Id);
            conversation.Revision++;
            var revoked = new PdaMessengerRefreshPayload
            {
                RecipientId = data.SenderId,
                ConversationId = conversation.Id,
            };
            _deviceNetwork.SendPacket(ent.Owner, sender.Address, ref revoked);
            if (conversation.Participants.Count == 0)
                ent.Comp.Conversations.Remove(conversation.Id);
        }
        else
        {
            if (data.MessageId < FirstVisibleMessageId(ent.Comp, conversation.Id, data.SenderId) ||
                !conversation.TryChange(data.SenderId,
                    new PdaMessengerCommand(data.Action, data.ConversationId, data.MessageId, data.Text, data.Reaction),
                    _maxMessageLength))
                return;

            if (data.Action == PdaMessengerAction.Edit && data.MutationReceiptId is { } receipt)
                _cartridges.ConfirmMutation(receipt);
        }

        RefreshMembers(ent, conversation);
    }

    private void RefreshMembers(Entity<PdaMessengerServerComponent> ent, PdaMessengerConversation conversation, string? openFor = null)
    {
        foreach (var member in conversation.Participants)
        {
            if (!ent.Comp.Directory.TryGetValue(member.UserId, out var target))
                continue;

            var payload = new PdaMessengerRefreshPayload
            {
                RecipientId = member.UserId,
                ConversationId = conversation.Id,
                Conversation = SnapshotFor(ent.Comp, conversation, member.UserId),
                Open = member.UserId == openFor,
            };
            _deviceNetwork.SendPacket(ent.Owner, target.Address, ref payload);
        }
    }
}
