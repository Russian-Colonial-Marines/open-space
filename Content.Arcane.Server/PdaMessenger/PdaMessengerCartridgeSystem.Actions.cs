using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Content.Arcane.Shared.PdaMessenger;
using Content.Shared.CartridgeLoader;
using Content.Shared.Database;
using Content.Shared.DeviceNetwork.Events;
using Content.Shared.PDA;

namespace Content.Arcane.Server.PdaMessenger;

public sealed partial class PdaMessengerCartridgeSystem
{
    private bool TryCard(EntityUid loader, [NotNullWhen(true)] out PdaMessengerIdComponent? card)
    {
        card = null;
        return TryComp<PdaComponent>(loader, out var pda)
               && pda.ContainedId is { } id && TryComp(id, out card) && card.UserId != null;
    }

    internal bool Blocks(EntityUid loader, string userId, string peerId)
        => !TryCard(loader, out var card) || card.UserId != userId || card.BlockedUserIds.Contains(peerId);

    private bool TryReservePostCooldown(PdaMessengerIdComponent card, EntityUid actor)
    {
        if (GetSendBlock(actor) != null || _timing.CurTime < card.NextPost)
            return false;

        card.NextPost = _timing.CurTime + TimeSpan.FromMilliseconds(250);
        return true;
    }

    private static bool IsKnownPeer(PdaMessengerCartridgeComponent messenger, string userId, string peerId)
        => messenger.Contacts.Exists(contact => contact.UserId == peerId) ||
           messenger.History.TryGetValue(userId, out var history) &&
           (history.ContainsKey(PdaMessengerConversation.GetId(userId, peerId)) ||
            history.Values.Any(group => group.IsGroup &&
                group.Participants.Exists(participant => participant.UserId == peerId)));

    private static void PruneUnread(PdaMessengerCartridgeComponent messenger, PdaMessengerConversation conversation)
    {
        if (messenger.Unread.TryGetValue(conversation.Id, out var unread))
        {
            unread.RemoveWhere(id => !conversation.ContainsId(id));
            if (unread.Count == 0)
                messenger.Unread.Remove(conversation.Id);
        }

        if (messenger.OpenConversation == conversation.Id && messenger.FirstUnreadMessageId is { } first &&
            !conversation.ContainsId(first))
            messenger.FirstUnreadMessageId = null;
    }

    private static bool IsListedDirectThread(PdaMessengerCartridgeComponent messenger, string userId, string conversationId)
        => messenger.Contacts.Exists(peer => peer.UserId != userId &&
            PdaMessengerConversation.GetId(userId, peer.UserId) == conversationId);

    private void OpenThread(Entity<PdaMessengerCartridgeComponent> ent, string? id)
    {
        if (ent.Comp.User is not { } me)
            return;

        if (!TryGetConversation(ent, id, out var thread))
        {
            if (id == null || IsListedDirectThread(ent.Comp, me.UserId, id))
            {
                ent.Comp.OpenConversation = id;
                ent.Comp.FirstUnreadMessageId = null;
            }

            return;
        }

        if (ent.Comp.OpenConversation != thread.Id)
            ent.Comp.FirstUnreadMessageId = ent.Comp.Unread.TryGetValue(thread.Id, out var unread) && unread.Count > 0
                ? unread.Min()
                : null;
        ent.Comp.OpenConversation = thread.Id;
    }

    private void AcknowledgeConversation(Entity<PdaMessengerCartridgeComponent> ent, EntityUid loader,
        string userId, PdaMessengerAcknowledgeConversation request)
    {
        if (ent.Comp.Server is not { } server || ent.Comp.OpenConversation != request.ConversationId ||
            request.MessageIds is not { Length: > 0 } ids || ids.Length > _historyCap ||
            !TryGetConversation(ent, request.ConversationId, out var thread))
            return;

        var requested = new HashSet<int>(ids);
        var accepted = new List<int>();
        var markRead = new List<int>();
        foreach (var post in thread.Messages)
        {
            if (post.SenderId == userId || post.GroupMembersAdded != null || !requested.Contains(post.Id))
                continue;

            accepted.Add(post.Id);
            if (!post.IsRead)
                markRead.Add(post.Id);
        }

        var localChanged = false;
        if (ent.Comp.Unread.TryGetValue(thread.Id, out var unread))
        {
            int? firstPresentedUnread = null;
            foreach (var id in accepted)
            {
                if (!unread.Remove(id))
                    continue;
                localChanged = true;
                if (request.EnteredPresentation && (firstPresentedUnread is not { } first || id < first))
                    firstPresentedUnread = id;
            }

            // Only a backlog revealed by a new presentation creates a divider, not a live receipt.
            if (firstPresentedUnread is { } firstUnread)
                ent.Comp.FirstUnreadMessageId = firstUnread;
            if (unread.Count == 0)
                ent.Comp.Unread.Remove(thread.Id);
        }

        if (markRead.Count != 0)
        {
            var payload = new PdaMessengerMutationPayload
            {
                SenderId = userId,
                ConversationId = thread.Id,
                Text = string.Empty,
                MarkRead = true,
                ReadMessageIds = markRead,
            };
            _deviceNetwork.SendPacket(loader, server, ref payload, _prototype.Index(ServerFrequency).Frequency);
        }

        if (localChanged)
            UpdateUi(ent, loader);
    }

    private void CreateGroup(Entity<PdaMessengerCartridgeComponent> ent, EntityUid loader, EntityUid actor,
        string selfId, PdaMessengerIdComponent card, PdaMessengerCreateGroup request)
    {
        if (ent.Comp.Server is not { } server || request.Members is not { Count: > 0 and < PdaMessengerConversation.MaxGroupSize } ||
            !PdaMessengerConversation.TryTitle(request.Title, out var title) || !TryReservePostCooldown(card, actor))
        {
            _ui.ServerSendUiMessage(loader, PdaUiKey.Key, new PdaMessengerGroupCreateResult(request.RequestId, false), actor);
            return;
        }

        var payload = new PdaMessengerGroupPayload
        {
            SenderId = selfId,
            Title = title,
            Members = request.Members,
        };
        var createdGroup = SendGroupCreationWithReceipt(loader, server, ref payload);
        _ui.ServerSendUiMessage(loader, PdaUiKey.Key, new PdaMessengerGroupCreateResult(request.RequestId, createdGroup != null), actor);
        if (createdGroup is { } id)
        {
            _adminLog.Add(LogType.PdaInteract, LogImpact.Low,
                $"{ToPrettyString(actor):player} created PDA group {title} ({id}) with {request.Members.Count + 1} participants.");
        }
        else
            _popup.PopupEntity(Loc.GetString("pda-messenger-not-delivered"), loader, actor);
    }

    private readonly Dictionary<Guid, string?> _groupCreateReceipts = new();

    // The local DeviceNetwork dispatch is synchronous; the relay confirms before sending snapshots.
    private string? SendGroupCreationWithReceipt(EntityUid loader, string address, ref PdaMessengerGroupPayload payload)
    {
        var receipt = Guid.NewGuid();
        payload.CreationReceiptId = receipt;
        _groupCreateReceipts.Add(receipt, null);
        try
        {
            _deviceNetwork.SendPacket(loader, address, ref payload, _prototype.Index(ServerFrequency).Frequency);
            return _groupCreateReceipts[receipt];
        }
        finally
        {
            _groupCreateReceipts.Remove(receipt);
        }
    }

    internal void ConfirmGroupCreated(Guid receipt, string id)
    {
        if (_groupCreateReceipts.ContainsKey(receipt))
            _groupCreateReceipts[receipt] = id;
    }

    internal static bool HasValidCommandShape(PdaMessengerCommand command)
        // Network deserialization does not enforce C# non-null annotations.
        => !string.IsNullOrEmpty(command.ConversationId) && command.Text != null && Enum.IsDefined(command.Action);

    private bool ExecuteCommand(Entity<PdaMessengerCartridgeComponent> ent, EntityUid loader, EntityUid actor,
        string selfId, PdaMessengerIdComponent card, PdaMessengerCommand command)
    {
        // The legacy immediate-forward opcode cannot bypass the confirmed transaction.
        if (command.Action == PdaMessengerAction.Forward)
            return false;

        var id = command.ConversationId;
        if (command.Action == PdaMessengerAction.Unmute)
        {
            card.MutedConversationIds.Remove(id);
            return false;
        }

        if (command.Action == PdaMessengerAction.Mute)
        {
            if (card.History.ContainsKey(id) ||
                ent.Comp.Contacts.Exists(peer => PdaMessengerConversation.GetId(selfId, peer.UserId) == id))
                card.MutedConversationIds.Add(id);
            return false;
        }

        if (!card.History.TryGetValue(id, out var thread) ||
            !thread.Participants.Exists(member => member.UserId == selfId))
            return false;

        if (command.Action == PdaMessengerAction.SaveImage)
        {
            var post = thread.Messages.Find(message => message.Id == command.MessageId);
            if (post.SenderId != null && post.GroupMembersAdded == null &&
                !card.BlockedUserIds.Contains(post.SenderId) && post.ImageId is { } image)
                _gallery.SaveFromChat(loader, actor, image);
            return false;
        }

        if (ent.Comp.Server is not { } server || command.Text.Length > _config.GetCVar(ArcanePdaMessengerCVars.MaxMessageLength)
            || command.Action != PdaMessengerAction.Leave && !TryReservePostCooldown(card, actor))
            return false;

        var payload = new PdaMessengerMutationPayload
        {
            SenderId = selfId,
            ConversationId = id,
            MessageId = command.MessageId,
            Action = command.Action,
            Text = command.Text,
            Reaction = command.Reaction,
        };
        var frequency = _prototype.Index(ServerFrequency).Frequency;
        if (command.Action != PdaMessengerAction.Edit)
        {
            _deviceNetwork.SendPacket(loader, server, ref payload, frequency);
            return false;
        }

        var applied = SendMutationWithReceipt(loader, server, ref payload);
        if (applied)
        {
            _adminLog.Add(LogType.PdaInteract, LogImpact.Low,
                $"{ToPrettyString(actor):player} edited PDA message {command.MessageId} in {id}: {command.Text}");
        }
        return applied;
    }

    // Targeted DeviceNetwork dispatch is synchronous; history refresh is not the result.
    private bool SendMutationWithReceipt(EntityUid loader, string address, ref PdaMessengerMutationPayload payload)
    {
        var receipt = Guid.NewGuid();
        payload.MutationReceiptId = receipt;
        _mutationReceipts.Add(receipt, false);
        try
        {
            _deviceNetwork.SendPacket(loader, address, ref payload, _prototype.Index(ServerFrequency).Frequency);
            return _mutationReceipts[receipt];
        }
        finally
        {
            _mutationReceipts.Remove(receipt);
        }
    }

    private readonly Dictionary<Guid, bool> _mutationReceipts = new();

    internal void ConfirmMutation(Guid receipt)
    {
        if (_mutationReceipts.ContainsKey(receipt))
            _mutationReceipts[receipt] = true;
    }

    private void EditMessage(Entity<PdaMessengerCartridgeComponent> ent, EntityUid loader, EntityUid actor,
        string selfId, PdaMessengerIdComponent card, PdaMessengerEditMessage request)
    {
        var command = new PdaMessengerCommand(PdaMessengerAction.Edit, request.ConversationId, request.MessageId, request.Text);
        var accepted = HasValidCommandShape(command) && ExecuteCommand(ent, loader, actor, selfId, card, command);
        _ui.ServerSendUiMessage(loader, PdaUiKey.Key, new PdaMessengerEditResult(request.RequestId, accepted), actor);
    }

    private void OnRefresh(Entity<CartridgeLoaderComponent> loader, ref DeviceNetworkPacketEvent<PdaMessengerRefreshPayload> args)
    {
        var data = args.Data;
        if (!TryGetHistoryStation(args.Sender.Owner, out var station) ||
            !TryCard(loader, out var card) || card.UserId != data.RecipientId)
            return;

        foreach (var messenger in GetMessengers(loader.Owner))
        {
            if (messenger.Comp.Server != args.SenderAddress || messenger.Comp.User?.UserId != data.RecipientId)
                continue;

            if (data.Conversation is { } thread)
            {
                // A snapshot can arrive before its delivery packet; count new posts before applying it.
                var conversation = GetOrCreateConversation(messenger, thread.Id);
                foreach (var post in thread.Messages)
                {
                    if (post.SenderId != data.RecipientId && post.GroupMembersAdded == null &&
                        !conversation.ContainsId(post.Id))
                        AddUnread(messenger.Comp, thread.Id, post.Id);
                }

                conversation.MergeStationHistory(thread, station, _historyCap, authoritative: true);
                PruneUnread(messenger.Comp, conversation);
                if (data.Open)
                {
                    messenger.Comp.OpenConversation = thread.Id;
                    messenger.Comp.FirstUnreadMessageId = null;
                }
            }
            else
            {
                RevokeGroup(messenger, card, data.ConversationId, station);
            }

            UpdateUi(messenger, loader.Owner);
        }
    }

    private static void RevokeGroup(Entity<PdaMessengerCartridgeComponent> messenger, PdaMessengerIdComponent card,
        string id, NetEntity station)
    {
        if (!id.StartsWith(PdaMessengerConversation.GroupPrefix, StringComparison.Ordinal) ||
            card.History.TryGetValue(id, out var group) &&
            (!group.IsGroup || group.SyncStation is { } source && source != station))
            return;

        card.History.Remove(id);
        card.Unread.Remove(id);
        card.MutedConversationIds.Remove(id);
        if (messenger.Comp.OpenConversation == id)
        {
            messenger.Comp.OpenConversation = null;
            messenger.Comp.FirstUnreadMessageId = null;
        }
    }
}
