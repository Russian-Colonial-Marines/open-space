using System.Linq;
using Content.Arcane.Server.NanoGallery;
using Content.Arcane.Shared.PdaMessenger;
using Content.Server.DeviceNetwork.Systems;
using Content.Server.GameTicking;
using Content.Server.Power.EntitySystems;
using Content.Server.Station.Systems;
using Content.Shared.DeviceNetwork.Events;
using Content.Shared.GameTicking;
using Content.Shared.Power;
using Content.Trauma.Common.CCVar;
using Robust.Shared.Configuration;
using Robust.Shared.Timing;

namespace Content.Arcane.Server.PdaMessenger;

/// <summary>
/// Manages active station messenger servers, sorted contact directory caching, message delivery, and delta history queries.
/// </summary>
public sealed partial class PdaMessengerServerSystem : EntitySystem
{
    [Dependency] private PdaMessengerCartridgeSystem _cartridges = default!;
    [Dependency] private IConfigurationManager _config = default!;
    [Dependency] private DeviceNetworkSystem _deviceNetwork = default!;
    [Dependency] private ServerGameTicker _gameTicker = default!;
    [Dependency] private PowerReceiverSystem _power = default!;
    [Dependency] private SingletonDeviceNetServerSystem _singletonServer = default!;
    [Dependency] private ServerStationSystem _station = default!;
    [Dependency] private IGameTiming _timing = default!;

    private readonly List<string> _expiredBuffer = new();

    private bool _enabled;
    private int _maxMessageLength;
    private int _historyCap;
    private int _nextMessageId;
    private DateTime? _stationDate;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<RoundRestartCleanupEvent>(OnRoundRestart);
        SubscribeLocalEvent<PdaMediaRetentionQueryEvent>(OnRetainStationMedia);
        SubscribeLocalEvent<PdaMessengerTypingRelayEvent>(OnTypingRelay);
        SubscribeLocalEvent<PdaMessengerServerComponent, PowerChangedEvent>(OnPowerChanged, after: [typeof(SingletonDeviceNetServerSystem)]);
        SubscribeLocalEvent<PdaMessengerServerComponent, DeviceNetServerConnectedEvent>(OnConnected);
        SubscribeLocalEvent<PdaMessengerServerComponent, DeviceNetServerDisconnectedEvent>(OnDisconnected);
        SubscribeLocalEvent<PdaMessengerServerComponent, EntityTerminatingEvent>(OnServerTerminating);
        SubscribeLocalEvent<PdaMessengerServerComponent, DeviceNetworkPacketEvent<PdaMessengerRegisterPayload>>(OnRegister);
        SubscribeLocalEvent<PdaMessengerServerComponent, DeviceNetworkPacketEvent<PdaMessengerUnregisterPayload>>(OnUnregister);
        SubscribeLocalEvent<PdaMessengerServerComponent, DeviceNetworkPacketEvent<PdaMessengerSendPayload>>(OnSend);
        SubscribeLocalEvent<PdaMessengerServerComponent, DeviceNetworkPacketEvent<PdaMessengerForwardPayload>>(OnForward);
        SubscribeLocalEvent<PdaMessengerServerComponent, DeviceNetworkPacketEvent<PdaMessengerHistoryRequestPayload>>(OnHistoryRequest);

        SubscribeLocalEvent<PdaMessengerServerComponent, DeviceNetworkPacketEvent<PdaMessengerGroupPayload>>(OnCreateGroup);
        SubscribeLocalEvent<PdaMessengerServerComponent, DeviceNetworkPacketEvent<PdaMessengerAddGroupMembersPayload>>(OnAddGroupMembers);
        SubscribeLocalEvent<PdaMessengerServerComponent, DeviceNetworkPacketEvent<PdaMessengerMutationPayload>>(OnMutation);

        Subs.CVar(_config, ArcanePdaMessengerCVars.Enabled, value => _enabled = value, true);
        Subs.CVar(_config, ArcanePdaMessengerCVars.MaxMessageLength, value => _maxMessageLength = value, true);
        Subs.CVar(_config, ArcanePdaMessengerCVars.HistoryCap, value => _historyCap = Math.Max(1, value), true);

        // Same station calendar as PdaSystem and NanoGallery; not a client's local clock.
        Subs.CVar(_config, TraumaCVars.YearOffset, years => _stationDate = DateTime.Today.AddYears(years), true);
    }

    private void OnRoundRestart(RoundRestartCleanupEvent args)
    {
        _typing.Clear();
        _expiredTyping.Clear();
        _nextTypingPoll = TimeSpan.Zero;
        _nextMessageId = 0;
        _nextGroupId = 0;
        var histories = AllEntityQuery<PdaMessengerStationHistoryComponent>();
        while (histories.MoveNext(out _, out var history))
        {
            history.Conversations.Clear();
            history.GroupHistoryStarts.Clear();
            history.UserConversations.Clear();
        }
    }

    private void OnRetainStationMedia(ref PdaMediaRetentionQueryEvent query)
    {
        var histories = AllEntityQuery<PdaMessengerStationHistoryComponent>();
        while (query.HasCandidates && histories.MoveNext(out _, out var history))
        {
            foreach (var thread in history.Conversations.Values)
            foreach (var post in thread.Messages)
                query.Retain(post.ImageId);
        }
    }

    private void OnPowerChanged(Entity<PdaMessengerServerComponent> ent, ref PowerChangedEvent args)
    {
        if (!args.Powered)
            ClearDirectory(ent);

        // An inactive primary can reclaim the relay when it regains power.
        NotifyStationServerChanged(ent);
    }

    private void OnConnected(Entity<PdaMessengerServerComponent> ent, ref DeviceNetServerConnectedEvent args)
    {
        BindStationHistory(ent);
        NotifyStationServerChanged(ent);
    }

    private void OnDisconnected(Entity<PdaMessengerServerComponent> ent, ref DeviceNetServerDisconnectedEvent args)
    {
        ClearDirectory(ent);
        NotifyStationServerChanged(ent);
    }

    private void OnServerTerminating(Entity<PdaMessengerServerComponent> ent, ref EntityTerminatingEvent args)
    {
        ClearDirectory(ent);
        NotifyStationServerChanged(ent);
    }

    private void OnRegister(Entity<PdaMessengerServerComponent> ent, ref DeviceNetworkPacketEvent<PdaMessengerRegisterPayload> args)
    {
        if (!TryPreparePacketHandling(ent))
            return;

        var user = args.Data.User;
        var hadExisting = ent.Comp.Directory.TryGetValue(user.UserId, out var existing);
        var entryChanged = !hadExisting
            || existing.Address != args.SenderAddress
            || existing.Contact != user
            || existing.Listed != args.Data.Listed;

        ent.Comp.Directory[user.UserId] = new PdaMessengerDirectoryEntry(
            args.SenderAddress,
            args.Sender.Owner,
            user,
            _timing.CurTime,
            args.Data.Listed);
        var expiredRemoved = RemoveExpired(ent, args.SenderAddress, user.UserId);
        var visibleChanged = expiredRemoved || (entryChanged && ((hadExisting && existing.Listed) || args.Data.Listed));

        if (visibleChanged)
        {
            ent.Comp.DirectoryDirty = true;
            ent.Comp.DirectoryVersion++;
            if (_station.GetOwningStation(ent.Owner) is { } station)
                _cartridges.NotifyDirectoryChanged(station);
        }

        var contacts = args.Data.KnownDirectoryVersion == ent.Comp.DirectoryVersion
            ? null
            : new List<PdaMessengerContact>(GetSortedContacts(ent));

        var reply = new PdaMessengerContactsPayload
        {
            DirectoryVersion = ent.Comp.DirectoryVersion,
            Contacts = contacts,
            OnlineHiddenPeers = GetOnlineHiddenPeers(ent.Comp, user.UserId),
        };
        _deviceNetwork.SendPacket(ent.Owner, args.SenderAddress, ref reply);
    }

    private static HashSet<string> GetOnlineHiddenPeers(PdaMessengerServerComponent server, string userId)
    {
        var peers = new HashSet<string>(StringComparer.Ordinal);
        if (!server.UserConversations.TryGetValue(userId, out var conversations))
            return peers;

        foreach (var id in conversations)
        {
            if (!server.Conversations.TryGetValue(id, out var conversation))
                continue;

            foreach (var participant in conversation.Participants)
            {
                var peerId = participant.UserId;
                if (peerId != userId && server.Directory.TryGetValue(peerId, out var peer) && !peer.Listed)
                    peers.Add(peerId);
            }
        }

        return peers;
    }

    private void OnUnregister(Entity<PdaMessengerServerComponent> ent, ref DeviceNetworkPacketEvent<PdaMessengerUnregisterPayload> args)
    {
        if (!TryPreparePacketHandling(ent))
            return;

        if (!ent.Comp.Directory.TryGetValue(args.Data.UserId, out var existing) || existing.Address != args.SenderAddress)
            return;

        ent.Comp.Directory.Remove(args.Data.UserId);
        ent.Comp.DirectoryDirty = true;
        ent.Comp.DirectoryVersion++;

        if (_station.GetOwningStation(ent.Owner) is { } station)
            _cartridges.NotifyDirectoryChanged(station);
    }

    private void OnSend(Entity<PdaMessengerServerComponent> ent, ref DeviceNetworkPacketEvent<PdaMessengerSendPayload> args)
    {
        if (!TryPreparePacketHandling(ent))
            return;

        var data = args.Data;
        var text = data.Text.Trim();
        if (data.SenderId == data.RecipientId ||
            !ent.Comp.Directory.TryGetValue(data.SenderId, out var sender) ||
            sender.Loader != args.Sender.Owner || sender.Address != args.SenderAddress ||
            text.Length == 0 && data.ImageId == null || text.Length > _maxMessageLength)
            return;

        PdaMessengerConversation conversation;
        if (data.RecipientId.StartsWith(PdaMessengerConversation.GroupPrefix, StringComparison.Ordinal))
        {
            if (!ent.Comp.Conversations.TryGetValue(data.RecipientId, out var group) || !group.IsGroup ||
                !group.Participants.Exists(contact => contact.UserId == data.SenderId))
                return;

            conversation = group;
        }
        else
        {
            if (!ent.Comp.Directory.TryGetValue(data.RecipientId, out var recipient) ||
                _cartridges.Blocks(recipient.Loader, data.RecipientId, data.SenderId) ||
                _cartridges.Blocks(sender.Loader, data.SenderId, data.RecipientId))
                return;

            var id = PdaMessengerConversation.GetId(data.SenderId, data.RecipientId);
            if ((!recipient.Listed || data.ReplyToId != null) && !ent.Comp.Conversations.ContainsKey(id))
                return;

            conversation = GetOrCreateConversation(ent, sender.Contact, recipient.Contact);
        }

        if (data.ReplyToId is { } reply &&
            (reply < FirstVisibleMessageId(ent.Comp, conversation.Id, data.SenderId) ||
             !conversation.Messages.Exists(post => post.Id == reply && post.GroupMembersAdded == null)))
            return;

        var message = new PdaMessengerMessage(_nextMessageId++, sender.Contact.UserId, text, _gameTicker.RoundDuration(),
            data.ImageId, data.ReplyToId) { SentOn = _stationDate };
        if (!conversation.AddMessage(message, _historyCap))
            return;

        Deliver(ent, conversation, message, sender);
        foreach (var member in conversation.Participants)
        {
            if (member.UserId != data.SenderId && ent.Comp.Directory.TryGetValue(member.UserId, out var target))
                Deliver(ent, conversation, message, target);
        }
    }

    private void OnHistoryRequest(Entity<PdaMessengerServerComponent> ent, ref DeviceNetworkPacketEvent<PdaMessengerHistoryRequestPayload> args)
    {
        if (!TryPreparePacketHandling(ent))
            return;

        var userId = args.Data.UserId;
        if (!ent.Comp.Directory.TryGetValue(userId, out var user) ||
            user.Loader != args.Sender.Owner || user.Address != args.SenderAddress)
            return;

        var knownMessageIds = args.Data.KnownMessageIds;
        var conversations = new List<PdaMessengerConversation>();

        if (ent.Comp.UserConversations.TryGetValue(userId, out var ids))
        {
            foreach (var id in ids)
            {
                if (!ent.Comp.Conversations.TryGetValue(id, out var conversation) ||
                    !conversation.Participants.Exists(participant => participant.UserId == userId))
                    continue;

                if (!args.Data.Revisions.TryGetValue(id, out var revision) || revision != conversation.Revision)
                {
                    conversations.Add(SnapshotFor(ent.Comp, conversation, userId));
                    continue;
                }

                knownMessageIds.TryGetValue(id, out var known);

                var firstVisible = FirstVisibleMessageId(ent.Comp, conversation.Id, userId);
                var delta = new List<PdaMessengerMessage>();
                foreach (var msg in conversation.Messages)
                {
                    if (msg.Id >= firstVisible && known?.Contains(msg.Id) != true)
                        delta.Add(VisibleQuote(msg, firstVisible));
                }

                if (delta.Count > 0)
                    conversations.Add(SnapshotFor(ent.Comp, conversation, userId, delta));
            }
        }

        // Revisions are scoped to this station on the card. Only group membership absence is a revocation.
        List<string>? revoked = null;
        foreach (var id in args.Data.Revisions.Keys)
        {
            if (!id.StartsWith(PdaMessengerConversation.GroupPrefix, StringComparison.Ordinal) ||
                ent.Comp.Conversations.TryGetValue(id, out var group) && group.IsGroup &&
                group.Participants.Exists(participant => participant.UserId == userId))
                continue;

            (revoked ??= new List<string>()).Add(id);
        }

        if (conversations.Count == 0 && revoked == null)
            return;

        var reply = new PdaMessengerHistoryPayload
        {
            UserId = userId,
            Conversations = conversations,
            RevokedGroupIds = revoked,
            CountUnread = args.Data.CountUnread,
        };
        _deviceNetwork.SendPacket(ent.Owner, args.SenderAddress, ref reply);
    }

    private void Deliver(
        Entity<PdaMessengerServerComponent> ent,
        PdaMessengerConversation conversation,
        PdaMessengerMessage message,
        PdaMessengerDirectoryEntry recipient)
    {
        var payload = new PdaMessengerDeliverPayload
        {
            RecipientId = recipient.Contact.UserId,
            ConversationId = conversation.Id,
            Participants = new List<PdaMessengerContact>(conversation.Participants),
            Message = VisibleQuote(message, FirstVisibleMessageId(ent.Comp, conversation.Id, recipient.Contact.UserId)),
            Revision = conversation.Revision,
            Title = conversation.Title,
            CreatorId = conversation.CreatorId,
        };
        _deviceNetwork.SendPacket(ent.Owner, recipient.Address, ref payload);
    }

    private static PdaMessengerConversation GetOrCreateConversation(
        Entity<PdaMessengerServerComponent> ent,
        PdaMessengerContact a,
        PdaMessengerContact b)
    {
        var id = PdaMessengerConversation.GetId(a.UserId, b.UserId);
        if (!ent.Comp.Conversations.TryGetValue(id, out var conversation))
        {
            conversation = new PdaMessengerConversation { Id = id };
            ent.Comp.Conversations[id] = conversation;
        }

        // Refreshed per exchange so renamed ID cards propagate without rewriting stored messages.
        conversation.Participants.Clear();
        conversation.Participants.Add(a);
        conversation.Participants.Add(b);

        RegisterUserConversation(ent, a.UserId, id);
        RegisterUserConversation(ent, b.UserId, id);
        return conversation;
    }

    private static void RegisterUserConversation(Entity<PdaMessengerServerComponent> ent, string userId, string conversationId)
    {
        if (!ent.Comp.UserConversations.TryGetValue(userId, out var ids))
            ent.Comp.UserConversations[userId] = ids = new HashSet<string>();

        ids.Add(conversationId);
    }

    private List<PdaMessengerContact> GetSortedContacts(Entity<PdaMessengerServerComponent> ent)
    {
        if (!ent.Comp.DirectoryDirty)
            return ent.Comp.CachedContacts;

        ent.Comp.CachedContacts.Clear();
        ent.Comp.CachedContacts.EnsureCapacity(ent.Comp.Directory.Count);
        foreach (var entry in ent.Comp.Directory.Values)
        {
            if (!entry.Listed)
                continue;

            ent.Comp.CachedContacts.Add(entry.Contact);
        }

        ent.Comp.CachedContacts.Sort(static (a, b) =>
        {
            var cmp = string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
            return cmp != 0 ? cmp : string.CompareOrdinal(a.UserId, b.UserId);
        });
        ent.Comp.DirectoryDirty = false;
        return ent.Comp.CachedContacts;
    }

    private bool RemoveExpired(Entity<PdaMessengerServerComponent> ent, string address, string currentUserId)
    {
        var cutoff = _timing.CurTime - ent.Comp.RegistrationTimeout;
        _expiredBuffer.Clear();

        foreach (var (userId, entry) in ent.Comp.Directory)
        {
            if (entry.LastSeen < cutoff || (entry.Address == address && userId != currentUserId))
                _expiredBuffer.Add(userId);
        }

        if (_expiredBuffer.Count == 0)
            return false;

        foreach (var userId in _expiredBuffer)
            ent.Comp.Directory.Remove(userId);

        _expiredBuffer.Clear();
        return true;
    }

    private static void ClearDirectory(Entity<PdaMessengerServerComponent> ent)
    {
        if (ent.Comp.Directory.Count == 0)
            return;

        ent.Comp.Directory.Clear();
        ent.Comp.CachedContacts.Clear();
        ent.Comp.DirectoryDirty = true;
        ent.Comp.DirectoryVersion++;
    }

    private void NotifyStationServerChanged(Entity<PdaMessengerServerComponent> ent)
    {
        if (_station.GetOwningStation(ent.Owner) is { } station)
            _cartridges.NotifyStationServerChanged(station);
    }

    private bool BindStationHistory(Entity<PdaMessengerServerComponent> ent)
    {
        if (_station.GetOwningStation(ent.Owner) is not { } station)
            return false;

        var history = EnsureComp<PdaMessengerStationHistoryComponent>(station);
        if (ReferenceEquals(ent.Comp.Conversations, history.Conversations))
            return true;

        // Directory addresses are relay-local. In particular, do not carry them along if the device changes stations.
        ClearDirectory(ent);
        ent.Comp.Conversations = history.Conversations;
        ent.Comp.GroupHistoryStarts = history.GroupHistoryStarts;
        ent.Comp.UserConversations = history.UserConversations;
        return true;
    }

    private bool TryPreparePacketHandling(Entity<PdaMessengerServerComponent> ent)
        => _enabled && _singletonServer.IsActiveServer(ent) && _power.IsPowered(ent) && BindStationHistory(ent);
}
