using System.Linq;
using Content.Arcane.Server.NanoGallery;
using Content.Arcane.Shared.NanoGallery;
using Content.Server.PDA.Ringer;
using Robust.Shared.Timing;
using System.Diagnostics.CodeAnalysis;
using Content.Arcane.Shared.PdaMessenger;
using Content.Server.Administration.Logs;
using Content.Server.DeviceNetwork.Systems;
using Content.Server.Station.Systems;
using Content.Shared.Access.Components;
using Content.Shared.CartridgeLoader;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Database;
using Content.Shared.DeviceNetwork;
using Content.Shared.DeviceNetwork.Components;
using Content.Shared.DeviceNetwork.Events;
using Content.Shared.GameTicking;
using Content.Shared.Paper;
using Content.Shared.PDA;
using Content.Shared.Popups;
using Content.Shared.UserInterface;
using Robust.Shared.Configuration;
using Robust.Shared.Containers;
using Robust.Shared.Network;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Utility;

namespace Content.Arcane.Server.PdaMessenger;

/// <summary>
/// Event-driven PDA messenger cartridge coordinator: syncs card registration, caches thread history per card,
/// routes deliveries, and sends compact UI snapshots only to active PDA displays.
/// </summary>
public sealed partial class PdaMessengerCartridgeSystem : EntitySystem
{
    private const float KeepaliveIntervalSeconds = 15f;
    private const int PreviewMaxLength = 48;

    private static readonly ProtoId<DeviceFrequencyPrototype> ServerFrequency = "PdaMessengerServer";
    private static readonly LocId MutedMessage = "pda-messenger-muted";

    [Dependency] private NanoGallerySystem _gallery = default!;
    [Dependency] private PdaMediaStoreSystem _media = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private RingerSystem _ringer = default!;
    [Dependency] private IAdminLogManager _adminLog = default!;
    [Dependency] private CartridgeLoaderSystem _cartridgeLoader = default!;
    [Dependency] private IConfigurationManager _config = default!;
    [Dependency] private SharedContainerSystem _container = default!;
    [Dependency] private DeviceNetworkSystem _deviceNetwork = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private IPrototypeManager _prototype = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private SingletonDeviceNetServerSystem _singletonServer = default!;
    [Dependency] private ServerStationSystem _station = default!;
    [Dependency] private SharedUserInterfaceSystem _ui = default!;

    private readonly HashSet<string> _usedIds = new();
    private readonly HashSet<NetUserId> _mutedPlayers = new();
    private readonly HashSet<EntityUid> _pendingSync = new();
    private readonly List<EntityUid> _syncBuffer = new();

    private bool _enabled;
    private int _historyCap;
    private float _keepaliveTimer;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<RoundRestartCleanupEvent>(OnRoundRestart);
        SubscribeLocalEvent<PdaMediaRetentionQueryEvent>(OnRetainCachedMedia);
        SubscribeLocalEvent<ProgramInstallationAttempt>(OnMessengerInstall);
        SubscribeLocalEvent<CartridgeLoaderComponent, ItemSlotInsertAttemptEvent>(OnMessengerInsert);

        SubscribeLocalEvent<PdaMessengerIdComponent, MapInitEvent>(OnIdMapInit);
        SubscribeLocalEvent<PdaMessengerIdComponent, EntGotInsertedIntoContainerMessage>(OnIdInserted);
        SubscribeLocalEvent<PdaMessengerIdComponent, EntGotRemovedFromContainerMessage>(OnIdRemoved);

        SubscribeLocalEvent<PdaMessengerCartridgeComponent, MapInitEvent>(OnCartridgeMapInit);
        SubscribeLocalEvent<PdaMessengerCartridgeComponent, CartridgeAddedEvent>(OnCartridgeAdded);
        SubscribeLocalEvent<PdaMessengerCartridgeComponent, CartridgeUiReadyEvent>(OnUiReady);
        SubscribeLocalEvent<PdaMessengerCartridgeComponent, CartridgeActivatedEvent>(OnCartridgeActivated);
        SubscribeLocalEvent<PdaMessengerCartridgeComponent, CartridgeDeactivatedEvent>(OnCartridgeDeactivated);
        SubscribeLocalEvent<PdaMessengerCartridgeComponent, CartridgeMessageEvent>(OnUiMessage);
        SubscribeLocalEvent<PdaMessengerCartridgeComponent, EntityTerminatingEvent>(OnCartridgeTerminating);

        SubscribeLocalEvent<CartridgeLoaderComponent, BoundUIOpenedEvent>(OnLoaderUiOpened);
        SubscribeLocalEvent<CartridgeLoaderComponent, BoundUIClosedEvent>(OnLoaderUiClosed);
        SubscribeLocalEvent<CartridgeLoaderComponent, NanoGalleryBackgroundCaptureEvent>(OnGalleryBackgroundCapture);

        SubscribeLocalEvent<CartridgeLoaderComponent, DeviceNetworkPacketEvent<PdaMessengerContactsPayload>>(OnContacts);
        SubscribeLocalEvent<CartridgeLoaderComponent, DeviceNetworkPacketEvent<PdaMessengerDeliverPayload>>(OnDeliver);
        SubscribeLocalEvent<CartridgeLoaderComponent, DeviceNetworkPacketEvent<PdaMessengerHistoryPayload>>(OnHistory);
        SubscribeLocalEvent<CartridgeLoaderComponent, DeviceNetworkPacketEvent<PdaMessengerRefreshPayload>>(OnRefresh);
        SubscribeLocalEvent<CartridgeLoaderComponent, EntityTerminatingEvent>(OnLoaderTerminating);

        Subs.CVar(_config, ArcanePdaMessengerCVars.Enabled, OnEnabledChanged, true);
        Subs.CVar(_config, ArcanePdaMessengerCVars.HistoryCap, value => _historyCap = Math.Max(1, value), true);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        _keepaliveTimer += frameTime;
        if (_keepaliveTimer >= KeepaliveIntervalSeconds)
        {
            _keepaliveTimer = 0f;
            var query = EntityQueryEnumerator<PdaMessengerCartridgeComponent, CartridgeComponent>();
            while (query.MoveNext(out var uid, out var comp, out var cartridge))
            {
                if (cartridge.LoaderUid is not { } loader || TerminatingOrDeleted(loader))
                    continue;

                if (comp.User != null || HasMountedCard(loader))
                    _pendingSync.Add(uid);
            }
        }

        if (_pendingSync.Count == 0)
            return;

        _syncBuffer.Clear();
        _syncBuffer.AddRange(_pendingSync);
        _pendingSync.Clear();

        foreach (var uid in _syncBuffer)
        {
            if (!TryComp<PdaMessengerCartridgeComponent>(uid, out var messenger)
                || !TryComp<CartridgeComponent>(uid, out var cartridge)
                || cartridge.LoaderUid is not { } loader
                || TerminatingOrDeleted(loader))
            {
                continue;
            }

            Register((uid, messenger), loader);
        }

        _syncBuffer.Clear();
    }

    /// <summary>
    /// Blocks or unblocks a player from sending PDA messages for the remainder of the round.
    /// </summary>
    public bool SetMuted(NetUserId player, bool muted)
    {
        return muted ? _mutedPlayers.Add(player) : _mutedPlayers.Remove(player);
    }

    /// <summary>
    /// Queues lightweight contact refreshes for open PDAs currently displaying the messenger on <paramref name="station"/>.
    /// </summary>
    public void NotifyDirectoryChanged(EntityUid station)
    {
        var query = EntityQueryEnumerator<PdaMessengerCartridgeComponent, CartridgeComponent>();
        while (query.MoveNext(out var uid, out _, out var cartridge))
        {
            if (cartridge.LoaderUid is not { } loader
                || _station.GetOwningStation(loader) != station
                || !IsProgramActivelyViewed(uid, loader))
            {
                continue;
            }

            _pendingSync.Add(uid);
        }
    }

    /// <summary>
    /// Queues re-registration on all messenger cartridges mounted in PDAs on <paramref name="station"/> after a server transition.
    /// </summary>
    public void NotifyStationServerChanged(EntityUid station)
    {
        var query = EntityQueryEnumerator<PdaMessengerCartridgeComponent, CartridgeComponent>();
        while (query.MoveNext(out var uid, out _, out var cartridge))
        {
            if (cartridge.LoaderUid is not { } loader || _station.GetOwningStation(loader) != station)
                continue;

            _pendingSync.Add(uid);
        }
    }

    private void OnRoundRestart(RoundRestartCleanupEvent args)
    {
        ClearChat();
        _usedIds.Clear();
        _mutedPlayers.Clear();
        _pendingSync.Clear();
        _syncBuffer.Clear();
        _keepaliveTimer = 0f;
    }

    private void OnEnabledChanged(bool value)
    {
        if (_enabled == value)
            return;

        _enabled = value;
        var query = EntityQueryEnumerator<PdaMessengerCartridgeComponent>();
        while (query.MoveNext(out var uid, out _))
            _pendingSync.Add(uid);
    }

    private void OnIdMapInit(Entity<PdaMessengerIdComponent> ent, ref MapInitEvent args)
    {
        if (ent.Comp.UserId != null)
        {
            _usedIds.Add(ent.Comp.UserId);
            return;
        }

        string userId;
        do
        {
            userId = $"{_random.Next(0x10000):X4}-{_random.Next(0x10000):X4}";
        } while (!_usedIds.Add(userId));

        ent.Comp.UserId = userId;
    }

    private void OnIdInserted(Entity<PdaMessengerIdComponent> ent, ref EntGotInsertedIntoContainerMessage args)
    {
        if (args.Container.ID != PdaComponent.PdaIdSlotId || TerminatingOrDeleted(args.Container.Owner))
            return;

        EnqueueCartridges(args.Container.Owner);
    }

    private void OnIdRemoved(Entity<PdaMessengerIdComponent> ent, ref EntGotRemovedFromContainerMessage args)
    {
        if (args.Container.ID != PdaComponent.PdaIdSlotId)
            return;

        var loader = args.Container.Owner;
        if (!TerminatingOrDeleted(loader) && ent.Comp.UserId is { } userId)
            UnregisterUserFromLoader(loader, userId);

        if (!TerminatingOrDeleted(loader))
            EnqueueCartridges(loader);
    }

    private void OnCartridgeMapInit(Entity<PdaMessengerCartridgeComponent> ent, ref MapInitEvent args)
    {
        _pendingSync.Add(ent.Owner);
    }

    private void OnCartridgeAdded(Entity<PdaMessengerCartridgeComponent> ent, ref CartridgeAddedEvent args)
    {
        _pendingSync.Add(ent.Owner);
    }

    private void OnUiReady(Entity<PdaMessengerCartridgeComponent> ent, ref CartridgeUiReadyEvent args)
    {
        if (ent.Comp.Server == null || GetUser(args.Loader) != ent.Comp.User)
            Register(ent, args.Loader);

        UpdateUi(ent, args.Loader);
    }

    private void OnCartridgeActivated(Entity<PdaMessengerCartridgeComponent> ent, ref CartridgeActivatedEvent args)
    {
        Register(ent, args.Loader.Owner);
        UpdateUi(ent, args.Loader.Owner);
    }

    private void OnCartridgeDeactivated(Entity<PdaMessengerCartridgeComponent> ent, ref CartridgeDeactivatedEvent args)
    {
        ent.Comp.OpenConversation = null;
    }

    private void OnLoaderUiOpened(Entity<CartridgeLoaderComponent> ent, ref BoundUIOpenedEvent args)
    {
        if (!args.UiKey.Equals(PdaUiKey.Key))
            return;

        if (ent.Comp.ActiveProgram is { } active && HasComp<PdaMessengerCartridgeComponent>(active))
            _pendingSync.Add(active);
    }

    private void OnLoaderUiClosed(Entity<CartridgeLoaderComponent> ent, ref BoundUIClosedEvent args)
    {
        if (!args.UiKey.Equals(PdaUiKey.Key))
            return;

        foreach (var messenger in GetMessengers(ent.Owner))
            messenger.Comp.OpenConversation = null;
    }

    private void OnCartridgeTerminating(Entity<PdaMessengerCartridgeComponent> ent, ref EntityTerminatingEvent args)
    {
        _pendingSync.Remove(ent.Owner);
        if (TryComp<CartridgeComponent>(ent.Owner, out var cartridge)
            && cartridge.LoaderUid is { } loader
            && !TerminatingOrDeleted(loader)
            && ent.Comp.User is { } user)
        {
            UnregisterUserFromLoader(loader, user.UserId, ent.Comp.Server);
        }
    }

    private void OnLoaderTerminating(Entity<CartridgeLoaderComponent> ent, ref EntityTerminatingEvent args)
    {
        foreach (var messenger in GetMessengers(ent.Owner))
        {
            _pendingSync.Remove(messenger.Owner);
            if (messenger.Comp.User is { } user)
                UnregisterUserFromLoader(ent.Owner, user.UserId, messenger.Comp.Server);
        }
    }

    private void OnUiMessage(Entity<PdaMessengerCartridgeComponent> ent, ref CartridgeMessageEvent args)
    {
        var loader = GetEntity(args.LoaderUid);
        if (!_enabled || !TryComp<CartridgeLoaderComponent>(loader, out var device) ||
            device.ActiveProgram != ent.Owner || !_ui.IsUiOpen(loader, PdaUiKey.Key, args.Actor) ||
            !TryCard(loader, out var card) || card.UserId is not { } selfId || ent.Comp.User?.UserId != selfId)
            return;

        if (args is PdaMediaImageRequest request)
        {
            if (_gallery.Contains(loader, request.ImageId) ||
                TryGetConversation(ent, ent.Comp.OpenConversation, out var thread) &&
                thread.Messages.Exists(post => post.ImageId == request.ImageId))
                _media.SendImage(loader, args.Actor, request.ImageId);
            return;
        }

        if (args is not PdaMessengerUiMessageEvent message)
            return;

        if (message.Payload is PdaMessengerTypingRequest typing)
        {
            RelayTyping(ent, loader, args.Actor, selfId, typing);
            return;
        }

        switch (message.Payload)
        {
            case PdaMessengerSendMessage send:
                Send(ent, loader, args.Actor, send);
                break;
            case PdaMessengerForwardMessage forward:
                Forward(ent, loader, args.Actor, selfId, card, forward);
                break;
            case PdaMessengerOpenConversation open:
                OpenThread(ent, open.ConversationId);
                break;
            case PdaMessengerAcknowledgeConversation acknowledge:
                AcknowledgeConversation(ent, loader, selfId, acknowledge);
                return;
            case PdaMessengerSetPresence set when Enum.IsDefined(set.Presence) && card.Presence != set.Presence:
                card.Presence = set.Presence;
                Register(ent, loader);
                break;
            case PdaMessengerSetBlocked block when block.UserId != selfId:
                if (!block.Blocked)
                    card.BlockedUserIds.Remove(block.UserId);
                else if (IsKnownPeer(ent.Comp, selfId, block.UserId))
                    card.BlockedUserIds.Add(block.UserId);
                break;
            case PdaMessengerCreateGroup group:
                CreateGroup(ent, loader, args.Actor, selfId, card, group);
                break;
            case PdaMessengerSetGroupIcon icon:
                SetGroupIcon(ent, loader, args.Actor, selfId, card, icon);
                break;
            case PdaMessengerCommonGroupsRequest commonGroups:
                GetCommonGroups(ent, loader, args.Actor, selfId, commonGroups);
                return;
            case PdaMessengerAddGroupMembers add:
                AddGroupMembers(ent, loader, args.Actor, selfId, card, add);
                break;
            case PdaMessengerEditGroup edit:
                EditGroup(ent, loader, args.Actor, selfId, card, edit);
                break;
            case PdaMessengerEditMessage editMessage:
                EditMessage(ent, loader, args.Actor, selfId, card, editMessage);
                break;
            case PdaMessengerCommand command:
                if (!HasValidCommandShape(command))
                    return;
                ExecuteCommand(ent, loader, args.Actor, selfId, card, command);
                break;
        }

        UpdateUi(ent, loader);
    }

    private void OnRetainCachedMedia(ref PdaMediaRetentionQueryEvent query)
    {
        // A disconnected or paused card can still hold readable cached history when it reconnects.
        var cards = AllEntityQuery<PdaMessengerIdComponent>();
        while (query.HasCandidates && cards.MoveNext(out _, out var card))
        {
            foreach (var thread in card.History.Values)
            foreach (var post in thread.Messages)
                query.Retain(post.ImageId);
        }
    }

    private void OnGalleryBackgroundCapture(Entity<CartridgeLoaderComponent> loader, ref NanoGalleryBackgroundCaptureEvent args)
    {
        if (loader.Comp.ActiveProgram is { } program && TryComp<PdaMessengerCartridgeComponent>(program, out var messenger))
            UpdateUi((program, messenger), loader.Owner);
    }

    private void OnContacts(Entity<CartridgeLoaderComponent> loader, ref DeviceNetworkPacketEvent<PdaMessengerContactsPayload> args)
    {
        if (!HasComp<PdaMessengerServerComponent>(args.Sender))
            return;

        foreach (var messenger in GetMessengers(loader.Owner))
        {
            messenger.Comp.Server = args.SenderAddress;
            messenger.Comp.KnownDirectoryVersion = args.Data.DirectoryVersion;
            messenger.Comp.OnlineHiddenPeers = args.Data.OnlineHiddenPeers;

            if (args.Data.Contacts is not { } incoming)
                continue;

            var userId = messenger.Comp.User?.UserId;
            var filtered = new List<PdaMessengerContact>(incoming.Count);
            for (var i = 0; i < incoming.Count; i++)
            {
                if (incoming[i].UserId != userId)
                    filtered.Add(incoming[i]);
            }

            messenger.Comp.Contacts = filtered;
        }
    }

    private void OnDeliver(Entity<CartridgeLoaderComponent> loader, ref DeviceNetworkPacketEvent<PdaMessengerDeliverPayload> args)
    {
        var data = args.Data;
        if (!TryGetHistoryStation(args.Sender.Owner, out var station) ||
            !TryCard(loader, out var card) || card.UserId != data.RecipientId)
            return;

        foreach (var messenger in GetMessengers(loader.Owner))
        {
            if (messenger.Comp.Server != args.SenderAddress || messenger.Comp.User?.UserId != data.RecipientId)
                continue;

            var conversation = GetOrCreateConversation(messenger, data.ConversationId);
            conversation.Participants.Clear();
            conversation.Participants.AddRange(data.Participants);
            conversation.IsGroup = data.Title != null;
            conversation.Title = data.Title;
            conversation.CreatorId = data.CreatorId;
            if (conversation.IsGroup)
                conversation.SyncStation = station;

            var message = conversation.IsGroup ? data.Message : data.Message with { SourceStation = station };
            var added = conversation.AddMessage(message, _historyCap);

            if (added && data.Message.SenderId != data.RecipientId)
            {
                // The server could only deliver from an online peer. Refresh this from the
                // private availability set on the next registration without publishing the hidden card.
                if (!messenger.Comp.Contacts.Exists(contact => contact.UserId == data.Message.SenderId))
                    messenger.Comp.OnlineHiddenPeers.Add(data.Message.SenderId);
                AddUnread(messenger.Comp, conversation.Id, data.Message.Id);

                if (card.Presence != PdaMessengerPresence.DoNotDisturb && loader.Comp.NotificationsEnabled &&
                    !card.MutedConversationIds.Contains(conversation.Id) &&
                    !card.BlockedUserIds.Contains(data.Message.SenderId))
                {
                    // The stock notification also writes a second chat line to the bearer, even with a stolen ID.
                    // Ring the device normally, but route text only to its authorized session, once.
                    _ringer.RingerPlayRingtone(loader.Owner);
                    var sender = data.Participants.Find(member => member.UserId == data.Message.SenderId);
                    if (sender.UserId != null)
                        NotifyChat(loader.Owner, data.RecipientId, sender, conversation.Title, conversation.Id, data.Message.Text);
                }
            }

            PruneUnread(messenger.Comp, conversation);
            UpdateUi(messenger, loader.Owner);
        }
    }

    private void OnHistory(Entity<CartridgeLoaderComponent> loader, ref DeviceNetworkPacketEvent<PdaMessengerHistoryPayload> args)
    {
        var data = args.Data;
        if (!TryGetHistoryStation(args.Sender.Owner, out var station) ||
            !TryCard(loader, out var card) || card.UserId != data.UserId)
            return;

        foreach (var messenger in GetMessengers(loader.Owner))
        {
            if (messenger.Comp.Server != args.SenderAddress || messenger.Comp.User?.UserId != data.UserId)
                continue;

            if (data.RevokedGroupIds is { } revoked)
            {
                foreach (var id in revoked)
                    RevokeGroup(messenger, card, id, station);
            }

            for (var i = 0; i < data.Conversations.Count; i++)
            {
                var downloaded = data.Conversations[i];
                var conversation = GetOrCreateConversation(messenger, downloaded.Id);
                HashSet<int>? unseen = null;
                if (data.CountUnread)
                {
                    unseen = new HashSet<int>();
                    foreach (var incoming in downloaded.Messages)
                    {
                        if (incoming.GroupMembersAdded == null && incoming.SenderId != data.UserId &&
                            !conversation.ContainsId(incoming.Id))
                            unseen.Add(incoming.Id);
                    }
                }

                conversation.MergeStationHistory(downloaded, station, _historyCap);
                if (unseen != null)
                {
                    foreach (var id in unseen)
                        AddUnread(messenger.Comp, conversation.Id, id);
                }

                PruneUnread(messenger.Comp, conversation);
            }

            UpdateUi(messenger, loader.Owner);
        }
    }

    private bool TryGetHistoryStation(EntityUid relay, out NetEntity station)
    {
        station = default;
        if (!HasComp<PdaMessengerServerComponent>(relay) || _station.GetOwningStation(relay) is not { } stationUid)
            return false;

        station = GetNetEntity(stationUid);
        return true;
    }

    private static void AddUnread(PdaMessengerCartridgeComponent messenger, string conversation, int id)
    {
        if (!messenger.Unread.TryGetValue(conversation, out var unread))
            messenger.Unread[conversation] = unread = new HashSet<int>();

        unread.Add(id);
    }

    private void Register(Entity<PdaMessengerCartridgeComponent> ent, EntityUid loader)
    {
        var user = GetUser(loader, out var listed);
        var previousUser = ent.Comp.User;
        var previousServer = ent.Comp.Server;
        var previousDirVersion = ent.Comp.KnownDirectoryVersion;
        var previousHiddenPeers = ent.Comp.OnlineHiddenPeers;
        var newCard = user?.UserId != previousUser?.UserId;

        if (newCard)
        {
            if (previousUser is { } oldUser && previousServer != null)
                UnregisterUserFromLoader(loader, oldUser.UserId, previousServer);

            ent.Comp.OpenConversation = null;
            ent.Comp.KnownDirectoryVersion = -1;
            ent.Comp.History.Clear();
            ent.Comp.Unread = new Dictionary<string, HashSet<int>>();
            ent.Comp.FirstUnreadMessageId = null;
            if (user is { } mounted && TryCard(loader, out var account))
            {
                ent.Comp.History[mounted.UserId] = account.History;
                ent.Comp.Unread = account.Unread;
            }
            ent.Comp.OnlineHiddenPeers = new HashSet<string>(StringComparer.Ordinal);
        }

        ent.Comp.User = user;
        ent.Comp.Server = null;

        // Synchronous local delivery: OnContacts sets Server and KnownDirectoryVersion before SendPacket returns.
        if (_enabled && user is { } self && TryGetServer(loader, out var server))
        {
            if (server != previousServer)
                ent.Comp.KnownDirectoryVersion = -1;

            var payload = new PdaMessengerRegisterPayload
            {
                User = self,
                KnownDirectoryVersion = ent.Comp.KnownDirectoryVersion,
                Listed = listed,
            };
            _deviceNetwork.SendPacket(loader, server, ref payload, _prototype.Index(ServerFrequency).Frequency);
        }

        if (ent.Comp.Server == null)
        {
            ent.Comp.KnownDirectoryVersion = -1;
            ent.Comp.Contacts.Clear();
            ent.Comp.OnlineHiddenPeers = new HashSet<string>(StringComparer.Ordinal);
        }
        else if (user is { } current)
        {
            var knownMessages = BuildKnownMessageIds(ent.Comp, current.UserId);
            NetEntity? station = _station.GetOwningStation(loader) is { } stationUid ? GetNetEntity(stationUid) : null;
            var request = new PdaMessengerHistoryRequestPayload
            {
                UserId = current.UserId,
                KnownMessageIds = knownMessages,
                Revisions = ent.Comp.History[current.UserId]
                    .Where(pair => station != null && pair.Value.SyncStation == station)
                    .ToDictionary(pair => pair.Key, pair => pair.Value.Revision),
                CountUnread = true,
            };
            _deviceNetwork.SendPacket(loader, ent.Comp.Server, ref request, _prototype.Index(ServerFrequency).Frequency);
        }

        var blocked = GetHolderSendBlock(loader);
        if (user != previousUser
            || ent.Comp.Server != previousServer
            || ent.Comp.KnownDirectoryVersion != previousDirVersion
            || !previousHiddenPeers.SetEquals(ent.Comp.OnlineHiddenPeers)
            || blocked != ent.Comp.SendBlocked)
        {
            UpdateUi(ent, loader);
        }
    }

    private void Send(
        Entity<PdaMessengerCartridgeComponent> ent,
        EntityUid loader,
        EntityUid actor,
        PdaMessengerSendMessage send)
    {
        if (ent.Comp.Server == null || GetUser(loader) != ent.Comp.User)
            Register(ent, loader);

        if (ent.Comp.Server is not { } server || GetUser(loader) is not { } self || self.UserId != ent.Comp.User?.UserId)
            return;

        var text = send.Text.Trim();
        if (text.Length == 0 && send.ImageId == null ||
            text.Length > _config.GetCVar(ArcanePdaMessengerCVars.MaxMessageLength) ||
            send.ImageId is { } image && (_media.GetEntry(image) == null || !_gallery.Contains(loader, image)) ||
            !TryCard(loader, out var card) || !TryReservePostCooldown(card, actor))
            return;

        StopTyping(ent.Owner, actor);
        _popup.PopupEntity(Loc.GetString("pda-messenger-typing"), actor, PopupType.Small);

        var conversationId = send.RecipientId.StartsWith(PdaMessengerConversation.GroupPrefix, StringComparison.Ordinal)
            ? send.RecipientId
            : PdaMessengerConversation.GetId(self.UserId, send.RecipientId);
        var newestBefore = TryGetConversation(ent, conversationId, out var existing) && existing.Messages.Count > 0
            ? existing.Messages[^1].Id
            : -1;

        var payload = new PdaMessengerSendPayload
        {
            SenderId = self.UserId,
            RecipientId = send.RecipientId,
            Text = text,
            ImageId = send.ImageId,
            ReplyToId = send.ReplyToId,
        };
        _deviceNetwork.SendPacket(loader, server, ref payload, _prototype.Index(ServerFrequency).Frequency);

        if (!TryGetConversation(ent, conversationId, out var conversation)
            || !HasNewOwnMessage(conversation.Messages, newestBefore, self.UserId))
        {
            _popup.PopupEntity(Loc.GetString("pda-messenger-not-delivered"), loader, actor);
            return;
        }

        var selfJob = self.FormatJobTitle();
        var recipientName = conversation.Title ?? FindParticipantName(conversation.Participants, send.RecipientId);
        var recipientJob = FindParticipantJob(conversation.Participants, send.RecipientId);
        _adminLog.Add(LogType.PdaInteract, LogImpact.Low,
            $"{ToPrettyString(actor):player} sent a PDA message as {self.Name} ({selfJob}) "
            + $"to {recipientName} ({recipientJob}): {text} [image={send.ImageId}]");
    }

    private void UpdateUi(Entity<PdaMessengerCartridgeComponent> ent, EntityUid loader)
    {
        if (!TryComp<CartridgeLoaderComponent>(loader, out var loaderComp)
            || loaderComp.ActiveProgram != ent.Owner
            || !_ui.IsUiOpen(loader, PdaUiKey.Key))
        {
            return;
        }

        var user = ent.Comp.User;
        var account = TryCard(loader, out var card) && card.UserId == user?.UserId ? card : null;
        var status = !_enabled ? PdaMessengerStatus.Disabled
            : user == null ? PdaMessengerStatus.NoId
            : ent.Comp.Server == null ? PdaMessengerStatus.NoServer
            : PdaMessengerStatus.Connected;

        var onlineById = new Dictionary<string, PdaMessengerContact>(ent.Comp.Contacts.Count);
        for (var i = 0; i < ent.Comp.Contacts.Count; i++)
        {
            var contact = ent.Comp.Contacts[i];
            onlineById[contact.UserId] = contact;
        }

        var summaries = new List<PdaMessengerConversationSummary>();
        var activeMessages = new List<PdaMessengerMessage>();
        var activeParticipants = new List<PdaMessengerContact>();
        int? onlineGroupMembers = null;
        int? pinned = null;
        var openId = ent.Comp.OpenConversation;
        var validOpenId = (string?) null;

        if (user is { } self && ent.Comp.History.TryGetValue(self.UserId, out var history))
        {
            summaries.EnsureCapacity(history.Count);
            foreach (var conv in history.Values)
            {
                var storedPeer = new PdaMessengerContact(conv.Id, conv.Title ?? string.Empty, null);
                if (!conv.IsGroup && !TryFindPeer(conv.Participants, self.UserId, out storedPeer))
                    continue;

                var isOnline = onlineById.TryGetValue(storedPeer.UserId, out var livePeer);
                var displayPeer = isOnline ? livePeer : storedPeer;
                var messageIndex = conv.IsGroup ? conv.Messages.FindLastIndex(static post => post.GroupMembersAdded == null)
                    : conv.Messages.Count - 1;
                var hasMsgs = messageIndex >= 0;
                var lastMsg = hasMsgs ? conv.Messages[messageIndex] : default;
                var hidden = hasMsgs && account?.BlockedUserIds.Contains(lastMsg.SenderId) == true;
                var preview = hasMsgs && !hidden ? TruncatePreview(lastMsg.Text) : string.Empty;
                var lastId = hasMsgs ? lastMsg.Id : -1;
                var lastAt = hasMsgs ? lastMsg.SentAt : TimeSpan.Zero;
                var unread = ent.Comp.Unread.GetValueOrDefault(conv.Id)?.Count ?? 0;

                summaries.Add(new PdaMessengerConversationSummary(
                    conv.Id,
                    displayPeer,
                    preview,
                    lastAt,
                    lastId,
                    unread,
                    !conv.IsGroup && (isOnline || ent.Comp.OnlineHiddenPeers.Contains(storedPeer.UserId)),
                    conv.IsGroup,
                    conv.Participants.Count,
                    hasMsgs && lastMsg.SenderId == self.UserId,
                    lastMsg.IsRead,
                    !hidden && lastMsg.ImageId != null,
                    conv.IsGroup ? conv.GroupIcon : null,
                    conv.IsGroup && conv.CreatorId == self.UserId,
                    hidden,
                    conv.IsGroup ? conv.CreatorId : null));

                if (openId == conv.Id)
                {
                    validOpenId = conv.Id;
                    activeMessages = new List<PdaMessengerMessage>(conv.Messages);
                    pinned = conv.PinnedMessageId;
                    if (conv.IsGroup && status == PdaMessengerStatus.Connected)
                        onlineGroupMembers = 0;
                    foreach (var participant in conv.Participants)
                    {
                        if (onlineGroupMembers != null && (participant.UserId == self.UserId ||
                            onlineById.ContainsKey(participant.UserId) || ent.Comp.OnlineHiddenPeers.Contains(participant.UserId)))
                            onlineGroupMembers++;
                        activeParticipants.Add(participant.UserId == self.UserId
                            ? self
                            : onlineById.GetValueOrDefault(participant.UserId, participant));
                    }
                }
            }

            summaries.Sort(static (a, b) =>
            {
                var unreadCmp = (b.UnreadCount > 0).CompareTo(a.UnreadCount > 0);
                if (unreadCmp != 0)
                    return unreadCmp;
                var idCmp = b.LastMessageId.CompareTo(a.LastMessageId);
                return idCmp != 0 ? idCmp : string.CompareOrdinal(a.ConversationId, b.ConversationId);
            });
        }

        // The user can open a listed direct contact before either side has ever posted.
        // Expose that selection to the BUI without creating a conversation or revealing hidden contacts.
        if (validOpenId == null && user is { } accountUser && openId is { } selected &&
            IsListedDirectThread(ent.Comp, accountUser.UserId, selected))
            validOpenId = selected;

        ent.Comp.SendBlocked = GetHolderSendBlock(loader);

        var state = new PdaMessengerUiState(
            status,
            user,
            new List<PdaMessengerContact>(ent.Comp.Contacts),
            summaries,
            validOpenId,
            activeMessages,
            ent.Comp.SendBlocked)
        {
            FirstUnreadMessageId = ent.Comp.FirstUnreadMessageId,
            ReplyFocusVersion = ent.Comp.ReplyFocusVersion,
            PinnedMessageId = pinned,
            ActiveParticipants = activeParticipants,
            ActiveGroupOnlineCount = onlineGroupMembers,
            Gallery = _gallery.GetEntries(loader),
        };
        if (account != null)
        {
            state.BlockedUserIds = new HashSet<string>(account.BlockedUserIds);
            state.MutedConversationIds = new HashSet<string>(account.MutedConversationIds);
        }
        _cartridgeLoader.UpdateCartridgeUiState(loader, state, loaderComp);
    }

    private void EnqueueCartridges(EntityUid loader)
    {
        foreach (var messenger in GetMessengers(loader))
            _pendingSync.Add(messenger.Owner);
    }

    private void UnregisterUserFromLoader(EntityUid loader, string userId, string? explicitServer = null)
    {
        if (!TryComp<DeviceNetworkComponent>(loader, out var device) || string.IsNullOrEmpty(device.Address))
            return;

        var server = explicitServer;
        if (server == null && !TryGetServer(loader, out server))
            return;

        var payload = new PdaMessengerUnregisterPayload { UserId = userId };
        _deviceNetwork.SendPacket((loader, device), server, ref payload, _prototype.Index(ServerFrequency).Frequency);
    }

    private bool HasMountedCard(EntityUid loader)
    {
        return TryComp<PdaComponent>(loader, out var pda) && pda.ContainedId != null;
    }

    private bool IsProgramActivelyViewed(EntityUid programUid, EntityUid loader)
    {
        return TryComp<CartridgeLoaderComponent>(loader, out var loaderComp)
               && loaderComp.ActiveProgram == programUid
               && _ui.IsUiOpen(loader, PdaUiKey.Key);
    }

    private LocId? GetHolderSendBlock(EntityUid loader)
    {
        return _container.TryGetContainingContainer(loader, out var container) ? GetSendBlock(container.Owner) : null;
    }

    private LocId? GetSendBlock(EntityUid user)
    {
        if (TryComp<ActorComponent>(user, out var actor) && _mutedPlayers.Contains(actor.PlayerSession.UserId))
            return MutedMessage;

        if (TryComp<BlockWritingComponent>(user, out var blockWriting))
            return blockWriting.FailWriteMessage;

        return null;
    }

    private PdaMessengerContact? GetUser(EntityUid loader)
        => GetUser(loader, out _);

    private PdaMessengerContact? GetUser(EntityUid loader, out bool listed)
    {
        listed = false;
        if (!TryComp<PdaComponent>(loader, out var pda)
            || pda.ContainedId is not { } id
            || !TryComp<IdCardComponent>(id, out var card)
            || !TryComp<PdaMessengerIdComponent>(id, out var messengerId)
            || messengerId.UserId == null)
        {
            return null;
        }

        listed = messengerId.Listed;
        var name = string.IsNullOrWhiteSpace(card.FullName)
            ? Loc.GetString("pda-messenger-unknown-name")
            : card.FullName;
        return new PdaMessengerContact(messengerId.UserId, name, card.JobTitle, card.CustomJobTitle,
            messengerId.Presence, messengerId.Portrait);
    }

    private bool TryGetServer(EntityUid loader, [NotNullWhen(true)] out string? address)
    {
        address = null;
        return _station.GetOwningStation(loader) is { } station
               && _singletonServer.TryGetActiveServerAddress<PdaMessengerServerComponent>(station, out address, allowPriorityPreemption: true);
    }

    private IEnumerable<Entity<PdaMessengerCartridgeComponent>> GetMessengers(EntityUid loader)
    {
        if (!TryComp<CartridgeLoaderComponent>(loader, out _))
            yield break;

        foreach (var program in _cartridgeLoader.GetAllPrograms(loader))
        {
            if (TryComp<PdaMessengerCartridgeComponent>(program, out var messenger))
                yield return (program, messenger);
        }
    }

    private static Dictionary<string, HashSet<int>> BuildKnownMessageIds(PdaMessengerCartridgeComponent comp, string userId)
    {
        var result = new Dictionary<string, HashSet<int>>();
        if (!comp.History.TryGetValue(userId, out var history))
            return result;

        foreach (var (convId, conv) in history)
        {
            if (conv.Messages.Count == 0)
                continue;

            var ids = new HashSet<int>(conv.Messages.Count);
            for (var i = 0; i < conv.Messages.Count; i++)
                ids.Add(conv.Messages[i].Id);

            result[convId] = ids;
        }

        return result;
    }

    private static bool TryGetConversation(
        Entity<PdaMessengerCartridgeComponent> ent,
        string? conversationId,
        [NotNullWhen(true)] out PdaMessengerConversation? conversation)
    {
        conversation = null;
        return conversationId != null
               && ent.Comp.User is { } user
               && ent.Comp.History.TryGetValue(user.UserId, out var history)
               && history.TryGetValue(conversationId, out conversation);
    }

    private static PdaMessengerConversation GetOrCreateConversation(
        Entity<PdaMessengerCartridgeComponent> ent,
        string conversationId)
    {
        var userId = ent.Comp.User!.Value.UserId;
        if (!ent.Comp.History.TryGetValue(userId, out var history))
            ent.Comp.History[userId] = history = new Dictionary<string, PdaMessengerConversation>();

        if (!history.TryGetValue(conversationId, out var conversation))
            history[conversationId] = conversation = new PdaMessengerConversation { Id = conversationId };

        return conversation;
    }

    private static bool HasNewOwnMessage(List<PdaMessengerMessage> messages, int newestBefore, string senderId)
    {
        for (var i = messages.Count - 1; i >= 0; i--)
        {
            var msg = messages[i];
            if (msg.Id <= newestBefore)
                break;

            if (msg.SenderId == senderId)
                return true;
        }

        return false;
    }

    private static bool TryFindPeer(
        List<PdaMessengerContact> participants,
        string selfId,
        out PdaMessengerContact peer)
    {
        for (var i = 0; i < participants.Count; i++)
        {
            if (participants[i].UserId != selfId)
            {
                peer = participants[i];
                return true;
            }
        }

        peer = default;
        return false;
    }

    private static string? FindParticipantName(List<PdaMessengerContact> participants, string userId)
    {
        for (var i = 0; i < participants.Count; i++)
        {
            if (participants[i].UserId == userId)
                return participants[i].Name;
        }

        return null;
    }

    private static string? FindParticipantJob(List<PdaMessengerContact> participants, string userId)
    {
        for (var i = 0; i < participants.Count; i++)
        {
            if (participants[i].UserId == userId)
                return participants[i].FormatJobTitle();
        }

        return null;
    }

    private static string TruncatePreview(string text)
    {
        return text.Length <= PreviewMaxLength
            ? text
            : string.Concat(text.AsSpan(0, PreviewMaxLength - 3), "...");
    }
}
