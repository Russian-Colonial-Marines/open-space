#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Content.Arcane.Client.NanoGallery;
using Content.Arcane.Client.PdaMessenger;
using Content.Arcane.Server.NanoGallery;
using Content.Arcane.Server.PdaMessenger;
using Content.Arcane.Shared.NanoGallery;
using Content.Arcane.Shared.Paint;
using Content.Arcane.Shared.PdaMessenger;
using Content.Client.ContextMenu.UI;
using Content.Client.PDA;
using Content.Client.UserInterface.Systems.Chat;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server.DeviceNetwork.Systems;
using Content.Server.Power.EntitySystems;
using Content.Server.Station.Systems;
using Content.Shared.Access.Systems;
using Content.Shared.CartridgeLoader;
using Content.Shared.Chat;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.DeviceNetwork.Components;
using Content.Shared.GameTicking;
using Content.Shared.Paper;
using Content.Shared.PDA;
using Content.Shared.PDA.Ringer;
using Content.Shared.Preferences;
using Robust.Client.Console;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.GameObjects;
using Robust.Shared.Input;

namespace Content.IntegrationTests.Tests._Arcane;

public sealed partial class PdaMessengerTest : InteractionTest
{
    private EntityUid _relay;
    private EntityUid _station;

    private async Task SetupRelay(string prototype = "PdaMessengerServer")
    {
        await Server.WaitAssertion(() =>
        {
            var stations = SEntMan.System<ServerStationSystem>();
            var center = SEntMan.GetCoordinates(TargetCoords);
            _station = SEntMan.SpawnAttachedTo("TestStation", center);
            stations.AddGridToStation(_station, MapData.Grid);
            _relay = SEntMan.SpawnAttachedTo(prototype, center);
            SEntMan.System<PowerReceiverSystem>().SetNeedsPower(_relay, false);
        });
    }

    [Test]
    public async Task GroupHistoryAndRecipientBoundariesSurviveStationRelayFailover()
    {
        await SetupRelay();
        var firstRelay = _relay;
        var owner = await SpawnMessengerPda(held: true);
        var member = await SpawnMessengerPda();
        var newcomer = await SpawnMessengerPda();
        await RunTicks(30);

        string memberId = null!, newcomerId = null!, groupId = null!;
        await Server.WaitAssertion(() =>
        {
            memberId = Card(member).UserId!;
            newcomerId = Card(newcomer).UserId!;
        });
        await OpenMessenger(owner);
        await Send(owner, new PdaMessengerCreateGroup("Across relays", new() { memberId }));
        await Pair.RunUntilSynced();
        await Server.WaitAssertion(() => groupId = Relay.Conversations.Values.Single(group => group.Title == "Across relays").Id);

        await WaitToPost();
        await Send(owner, new PdaMessengerSendMessage(groupId, "Before joining"));
        await WaitToPost();
        await Send(owner, new PdaMessengerAddGroupMembers(groupId, new() { newcomerId }));
        await Pair.RunUntilSynced();

        EntityUid secondRelay = default;
        await Server.WaitAssertion(() =>
        {
            Assert.That(Relay.Conversations[groupId].Participants.Select(contact => contact.UserId), Does.Contain(newcomerId));
            secondRelay = SEntMan.SpawnAttachedTo("TelecomServerFilledCommon", SEntMan.GetCoordinates(TargetCoords));
            SEntMan.System<PowerReceiverSystem>().SetNeedsPower(secondRelay, false);
        });
        await RunTicks(10);
        await Server.WaitAssertion(() => SEntMan.System<PowerReceiverSystem>().SetNeedsPower(firstRelay, true));
        await RunTicks(40);
        await Pair.RunUntilSynced();

        await Server.WaitAssertion(() =>
        {
            var singleton = SEntMan.System<Content.Server.DeviceNetwork.Systems.SingletonDeviceNetServerSystem>();
            Assert.That(singleton.IsActiveServer(firstRelay), Is.False);
            Assert.That(singleton.IsActiveServer(secondRelay), Is.True);
            var active = SEntMan.GetComponent<PdaMessengerServerComponent>(secondRelay);
            Assert.That(active.Conversations[groupId].Participants.Select(contact => contact.UserId), Does.Contain(newcomerId));
            _relay = secondRelay;
        });

        await WaitToPost();
        await Send(owner, new PdaMessengerSendMessage(groupId, "After failover"));
        await Pair.RunUntilSynced();
        await Server.WaitAssertion(() =>
        {
            Assert.That(Relay.Conversations[groupId].Messages.Select(post => post.Text), Does.Contain("Before joining"));
            Assert.That(Card(member).History[groupId].Messages.Select(post => post.Text), Does.Contain("After failover"));
            var newHistory = Card(newcomer).History[groupId].Messages.Select(post => post.Text).ToArray();
            Assert.That(newHistory, Does.Contain("After failover"));
            Assert.That(newHistory, Does.Not.Contain("Before joining"));
        });

        await Server.WaitAssertion(() => SEntMan.System<PowerReceiverSystem>().SetNeedsPower(firstRelay, false));
        await RunTicks(10);
        await Pair.RunUntilSynced();
        await Server.WaitAssertion(() =>
        {
            var singleton = SEntMan.System<SingletonDeviceNetServerSystem>();
            Assert.That(singleton.IsActiveServer(firstRelay), Is.True);
            Assert.That(singleton.IsActiveServer(secondRelay), Is.False);
            var primary = SEntMan.GetComponent<DeviceNetworkComponent>(firstRelay);
            Assert.That(Cartridge(owner).Server, Is.EqualTo(primary.Address));
        });
    }

    [Test]
    public async Task AuxiliaryPanesKeepIncomingMessagesUnreadUntilChatIsVisible()
    {
        await SetupRelay();
        var sender = await SpawnMessengerPda();
        var recipient = await SpawnMessengerPda(held: true);
        await RunTicks(30);

        string senderId = null!, recipientId = null!, id = null!;
        await Server.WaitAssertion(() =>
        {
            senderId = Card(sender).UserId!;
            recipientId = Card(recipient).UserId!;
            id = PdaMessengerConversation.GetId(senderId, recipientId);
        });

        await OpenMessenger(recipient);
        await Send(recipient, new PdaMessengerSendMessage(senderId, "Initial outgoing message"));
        await Send(recipient, new PdaMessengerOpenConversation(id));
        await RunTicks(15);
        await AssertDivider(expected: false);

        await DeliverIncoming("Received while visible");
        await AssertUnread("Received while visible", expected: false);
        await AssertDivider(expected: false);

        await Click(button => button.Name == "FindButton");
        await Client.WaitAssertion(() => Controls<LineEdit>(Fragment())
            .Single(control => control.Name == "ChatSearchInput").SetText("No matching chat messages", invokeEvent: true));
        await DeliverIncoming("Filtered incoming message");
        await Client.WaitAssertion(() => Assert.That(Controls<RichTextLabel>(Fragment())
            .Any(control => control.VisibleInTree && control.Text?.Contains("Filtered incoming message", StringComparison.Ordinal) == true),
            Is.False));
        await AssertUnread("Filtered incoming message", expected: true);
        await Click(button => button.Name == "FindButton");
        await RunTicks(15);
        await AssertUnread("Filtered incoming message", expected: false);
        await AssertDivider(expected: true);

        await Click(button => button.Name == "AttachButton");
        await DeliverWhileHidden("While attachments are open");
        await CloseBui(PdaUiKey.Key, recipient);
        await RunTicks(10);
        await AssertUnread("While attachments are open", expected: true);

        await OpenMessenger(recipient);
        await Send(recipient, new PdaMessengerOpenConversation(id));
        await RunTicks(15);
        await AssertUnread("While attachments are open", expected: false);

        await Click(button => button.Name == "ChatProfileButton");
        await DeliverWhileHidden("While profile is open");
        await Click(button => button.ToolTip == Loc.GetString("pda-messenger-ui-back"));
        await RunTicks(15);
        await AssertUnread("While profile is open", expected: false);
        await AssertDivider(expected: true);

        PdaMessengerUiFragment Fragment() => GetControlFromChildren<PdaMessengerUiFragment>(_ => true, UiMan.WindowRoot);

        async Task Click(Func<BaseButton, bool> predicate)
        {
            BaseButton button = null!;
            await Client.WaitAssertion(() =>
            {
                button = Controls<BaseButton>(Fragment()).Single(control => control.VisibleInTree && predicate(control));
                button.Mode = BaseButton.ActionMode.Press;
            });
            await ClickControl(button);
        }

        async Task DeliverWhileHidden(string message)
        {
            await Client.WaitAssertion(() => Assert.That(Controls<Control>(Fragment())
                .Single(control => control.Name == "ActiveChatPane").VisibleInTree, Is.False));
            await DeliverIncoming(message);
            await AssertUnread(message, expected: true);
        }

        async Task DeliverIncoming(string message)
        {
            await OpenMessenger(sender);
            await WaitToPost();
            await Send(sender, new PdaMessengerSendMessage(recipientId, message));
            await CloseBui(PdaUiKey.Key, sender);
            await RunTicks(10);
        }

        async Task AssertDivider(bool expected)
        {
            await Client.WaitAssertion(() => Assert.That(Controls<Label>(Fragment()).Any(control =>
                control.VisibleInTree && control.Text == Loc.GetString("pda-messenger-ui-unread-marker")),
                Is.EqualTo(expected)));
        }

        async Task AssertUnread(string message, bool expected)
        {
            await Server.WaitAssertion(() =>
            {
                var post = Relay.Conversations[id].Messages.Single(post => post.Text == message);
                Assert.That(post.IsRead, Is.EqualTo(!expected));
                IReadOnlyDictionary<string, HashSet<int>> unreadByConversation = Cartridge(recipient).Unread;
                Assert.That(unreadByConversation.TryGetValue(id, out var unread) && unread.Contains(post.Id), Is.EqualTo(expected));
            });
        }
    }

    [Test]
    public async Task FirstSnapshotCountsUnreadWhenInitialDeliveryWasMissed()
    {
        await SetupRelay();
        var sender = await SpawnMessengerPda();
        var recipient = await SpawnMessengerPda();
        await RunTicks(30);
        await OpenMessenger(sender);

        string recipientId = null!, id = null!;
        uint? receiveFrequency = null;
        await Server.WaitAssertion(() =>
        {
            recipientId = Card(recipient).UserId!;
            id = PdaMessengerConversation.GetId(Card(sender).UserId!, recipientId);
            Assert.That(Relay.Directory.Keys, Does.Contain(recipientId));
            var uid = SEntMan.GetEntity(recipient);
            var network = SEntMan.GetComponent<DeviceNetworkComponent>(uid);
            receiveFrequency = network.ReceiveFrequency;
            Assert.That(receiveFrequency, Is.Not.Null);
            Assert.That(network.ReceiveAll, Is.False);
            SEntMan.System<DeviceNetworkSystem>().SetReceiveFrequency(uid, null);
        });

        await Send(sender, new PdaMessengerSendMessage(recipientId, "First missed delivery"));
        int postId = default;
        await Server.WaitAssertion(() =>
        {
            postId = Relay.Conversations[id].Messages.Single().Id;
            IReadOnlyDictionary<string, PdaMessengerConversation> history = Card(recipient).History;
            Assert.That(history.ContainsKey(id), Is.False);
            SEntMan.System<DeviceNetworkSystem>().SetReceiveFrequency(SEntMan.GetEntity(recipient), receiveFrequency);
        });

        // A genuine pin refresh can be the first snapshot after reception resumes, before the next keepalive.
        await WaitToPost();
        await Send(sender, new PdaMessengerCommand(PdaMessengerAction.Pin, id, postId));
        await Pair.RunUntilSynced();
        await Server.WaitAssertion(() =>
        {
            Assert.That(Relay.Conversations[id].PinnedMessageId, Is.EqualTo(postId));
            IReadOnlyDictionary<string, PdaMessengerConversation> history = Card(recipient).History;
            Assert.That(history.TryGetValue(id, out var conversation), Is.True);
            Assert.That(conversation!.PinnedMessageId, Is.EqualTo(postId));
            Assert.That(conversation.Messages.Single().IsRead, Is.False);
            IReadOnlyDictionary<string, HashSet<int>> unread = Cartridge(recipient).Unread;
            Assert.That(unread.TryGetValue(id, out var ids) && ids.SetEquals(new[] { postId }), Is.True);
        });
    }

    [Test]
    public async Task IssuedIdGetsOnePrivateChatLineAndReplyOpensOnlyItsThread()
    {
        await SetupRelay("TelecomServerFilledCommon");
        var sender = await SpawnMessengerPda();
        var recipient = await SpawnMessengerPda(held: true);
        string recipientId = null!;
        string id = null!;
        await Server.WaitAssertion(() =>
        {
            SEntMan.EventBus.RaiseEvent(EventSource.Local, new PlayerSpawnCompleteEvent(
                SPlayer, ServerSession!, "Passenger", false, true, 1, _station,
                HumanoidCharacterProfile.DefaultWithSpecies("Human")));
            var card = Card(recipient);
            Assert.That(card.ChatOwner, Is.EqualTo(ServerSession!.UserId));
            Assert.That(card.Portrait?.Job.Id, Is.EqualTo("Passenger"));
            recipientId = card.UserId!;
            id = PdaMessengerConversation.GetId(Card(sender).UserId!, recipientId);
        });
        await RunTicks(30);
        await OpenMessenger(sender);
        var text = "PDA " + Guid.NewGuid().ToString("N");
        await Send(sender, new PdaMessengerSendMessage(recipientId, text));
        await Pair.RunUntilSynced();

        Guid token = default;
        await Client.WaitAssertion(() =>
        {
            var history = UiMan.GetUIController<ChatUIController>().History;
            var line = history.Single(item => item.Msg.Message == text).Msg;
            Assert.That(line.Channel, Is.EqualTo(ChatChannel.Server));
            Assert.That(line.WrappedMessage, Does.Contain(text));
            Assert.That(line.WrappedMessage, Does.Contain(Loc.GetString("pda-messenger-chat-reply")));
            const string prefix = "command=\"nanomax-reply ";
            var start = line.WrappedMessage.IndexOf(prefix, StringComparison.Ordinal);
            Assert.That(start, Is.GreaterThanOrEqualTo(0));
            token = Guid.ParseExact(line.WrappedMessage.Substring(start + prefix.Length, 32), "N");
        });

        await Client.WaitPost(() => Client.ResolveDependency<IClientConsoleHost>()
            .RemoteExecuteCommand(null, $"nanomax-reply {token:N}"));
        await RunTicks(15);
        await Pair.RunUntilSynced();
        await Server.WaitAssertion(() =>
        {
            Assert.That(SUiSys.IsUiOpen(ToServer(recipient), PdaUiKey.Key, SPlayer), Is.True);
            Assert.That(Cartridge(recipient).OpenConversation, Is.EqualTo(id));
            Assert.That(Relay.Conversations[id].Messages, Has.Count.EqualTo(1));
            Assert.That(Relay.Conversations[id].Messages.Single().IsRead, Is.True);
        });

        await Send(recipient, new PdaMessengerSetPresence(PdaMessengerPresence.DoNotDisturb));
        await CloseBui(PdaUiKey.Key, recipient);
        await OpenMessenger(sender);
        await WaitToPost();
        // Wait for the first, audible message's ringtone so an already active ringer cannot mask a restart.
        var ringing = true;
        for (var i = 0; i < 10 && ringing; i++)
        {
            await RunTicks((int) Math.Ceiling(1 / Server.Timing.TickPeriod.TotalSeconds));
            await Server.WaitAssertion(() => ringing = SEntMan.GetComponent<RingerComponent>(ToServer(recipient)).Active);
        }
        Assert.That(ringing, Is.False, "The original ringtone must have stopped before exercising Do Not Disturb.");
        await Send(sender, new PdaMessengerSendMessage(recipientId, text + " silent"));
        await Pair.RunUntilSynced();
        await Client.WaitAssertion(() =>
        {
            var history = UiMan.GetUIController<ChatUIController>().History;
            Assert.That(history.Any(item => item.Msg.Message == text + " silent"), Is.False);
        });

        await Server.WaitAssertion(() =>
        {
            Assert.That(Card(recipient).History[id].Messages, Has.Count.EqualTo(2));
            Assert.That(SEntMan.GetComponent<RingerComponent>(ToServer(recipient)).Active, Is.False,
                "Do Not Disturb must deliver the message without starting the PDA ringtone or vibration.");
            Assert.That(SEntMan.System<ItemSlotsSystem>().TryEject(ToServer(recipient),
                PdaComponent.PdaIdSlotId, null, out _, doAfter: false), Is.True);
            var system = SEntMan.System<PdaMessengerCartridgeSystem>();
            Assert.That(system.TryOpenChatReply(ServerSession!, token), Is.False);
            Assert.That(SUiSys.IsUiOpen(ToServer(recipient), PdaUiKey.Key, SPlayer), Is.False);
        });
    }

    [Test]
    public async Task BlockedGroupPostStaysInHistoryAndRequiresExplicitReveal()
    {
        await SetupRelay("TelecomServerFilledCommon");
        var sender = await SpawnMessengerPda();
        var recipient = await SpawnMessengerPda(held: true);
        string senderId = null!;
        string recipientId = null!;
        await Server.WaitAssertion(() =>
        {
            SEntMan.EventBus.RaiseEvent(EventSource.Local, new PlayerSpawnCompleteEvent(
                SPlayer, ServerSession!, "Passenger", false, true, 1, _station,
                HumanoidCharacterProfile.DefaultWithSpecies("Human")));
            senderId = Card(sender).UserId!;
            recipientId = Card(recipient).UserId!;
            Assert.That(Card(recipient).ChatOwner, Is.EqualTo(ServerSession!.UserId));
        });
        await RunTicks(30);
        await OpenMessenger(sender);
        await Send(sender, new PdaMessengerCreateGroup("Blocked author test", new() { recipientId }));
        string groupId = null!;
        await Server.WaitAssertion(() =>
            groupId = Relay.Conversations.Values.Single(group => group.Title == "Blocked author test").Id);
        await OpenMessenger(recipient);
        await Send(recipient, new PdaMessengerSetBlocked(senderId, true));
        await Server.WaitAssertion(() =>
        {
            Assert.That(Card(recipient).BlockedUserIds, Does.Contain(senderId));
            Assert.That(Card(recipient).Presence, Is.EqualTo(PdaMessengerPresence.Active));
            Assert.That(Card(recipient).MutedConversationIds, Does.Not.Contain(groupId));
            Assert.That(SEntMan.GetComponent<CartridgeLoaderComponent>(ToServer(recipient)).NotificationsEnabled, Is.True);
        });
        await CloseBui(PdaUiKey.Key, recipient);

        Guid image = default;
        await Server.WaitAssertion(() =>
        {
            var media = SEntMan.System<PdaMediaStoreSystem>();
            image = media.Store("Cargo", PdaMediaSourceKind.Photo, new PdaMediaImage(96, 96, null, new byte[96 * 96 * 3]))!.ImageId;
            Assert.That(SEntMan.System<NanoGallerySystem>().SaveFromChat(ToServer(sender), SPlayer, image), Is.True);
        });
        await WaitToPost();
        const string text = "Hidden cargo receipt";
        await Send(sender, new PdaMessengerSendMessage(groupId, text, image));
        await Pair.RunUntilSynced();
        var post = 0;
        await Server.WaitAssertion(() =>
        {
            var delivered = Card(recipient).History[groupId].Messages.Single();
            post = delivered.Id;
            Assert.That(delivered.Text, Is.EqualTo(text));
            Assert.That(delivered.ImageId, Is.EqualTo(image));
            Assert.That(SEntMan.GetComponent<RingerComponent>(ToServer(recipient)).Active, Is.False);
        });
        await Client.WaitAssertion(() => Assert.That(UiMan.GetUIController<ChatUIController>().History
            .Any(item => item.Msg.Message == text || item.Msg.WrappedMessage.Contains(text, StringComparison.Ordinal)), Is.False));
        await Send(sender, new PdaMessengerCommand(PdaMessengerAction.Pin, groupId, post));
        await CloseBui(PdaUiKey.Key, sender);

        await OpenMessenger(recipient);
        await Send(recipient, new PdaMessengerOpenConversation(groupId));
        await Pair.RunUntilSynced();

        PdaMessengerUiFragment fragment = null!;
        string reveal = null!, hidden = null!, hide = null!;
        ContainerButton placeholder = null!;
        await Client.WaitAssertion(() =>
        {
            reveal = Loc.GetString("pda-messenger-ui-reveal-blocked-message");
            hidden = Loc.GetString("pda-messenger-ui-blocked-message");
            hide = Loc.GetString("pda-messenger-ui-hide-blocked-message");
            fragment = GetControlFromChildren<PdaMessengerUiFragment>(_ => true, UiMan.WindowRoot);
            placeholder = FindPlaceholder();
            Assert.That(GetControlFromChildren<Label>(label => label.Name == "PinnedLabel", fragment).Text, Does.Contain(hidden));
            Assert.That(GetControlFromChildren<LineEdit>(input => input.Name == "MessageInput", fragment).Editable,
                Is.True, "Blocking a participant must not disable the shared conversation.");
            Assert.That(HasBody(), Is.False);
            Assert.That(HasThumbnail(), Is.False);
        });

        await ClickControl(placeholder);
        await Client.WaitAssertion(() =>
        {
            Assert.That(HasBody(), Is.True);
            Assert.That(HasThumbnail(), Is.True);
            Assert.That(GetControlFromChildren<Label>(label => label.Name == "PinnedLabel", fragment).Text, Does.Not.Contain(text));
        });
        Button hideButton = null!;
        await Client.WaitPost(() => hideButton = GetControlFromChildren<Button>(button => button.Text == hide, fragment));
        await ClickControl(hideButton);
        await Client.WaitAssertion(() =>
        {
            Assert.That(FindPlaceholder().VisibleInTree, Is.True);
            Assert.That(HasBody(), Is.False);
            Assert.That(HasThumbnail(), Is.False);
        });

        Button findButton = null!;
        await Client.WaitPost(() => findButton = GetControlFromChildren<Button>(button => button.Name == "FindButton", fragment));
        await ClickControl(findButton);
        await Client.WaitPost(() =>
        {
            var search = GetControlFromChildren<LineEdit>(input => input.Name == "ChatSearchInput", fragment);
            search.SetText(text, invokeEvent: true);
        });
        await Client.WaitAssertion(() =>
        {
            Assert.That(HasBody(), Is.False);
            Assert.That(HasThumbnail(), Is.False);
            Assert.That(TryGetControlFromChildren<ContainerButton>(button => button.ToolTip == reveal, fragment, out _),
                Is.False, "Searching for covered text must not give a match.");
        });
        await ClickControl(findButton);
        await Client.WaitAssertion(() => Assert.That(FindPlaceholder().VisibleInTree, Is.True,
            "Closing search must restore the unfiltered conversation."));
        await CloseBui(PdaUiKey.Key, recipient);

        ContainerButton FindPlaceholder() => GetControlFromChildren<ContainerButton>(button => button.ToolTip == reveal, fragment);
        bool HasBody() => TryGetControlFromChildren<RichTextLabel>(label => label.Text?.Contains(text, StringComparison.Ordinal) == true,
            fragment, out _);
        bool HasThumbnail() => TryGetControlFromChildren<PdaMediaThumbnail>(_ => true, fragment, out _);
    }

    [Test]
    public async Task DirectBlockRejectsBothDirectionsAndCoversOldIncomingMessages()
    {
        await SetupRelay();
        var sender = await SpawnMessengerPda();
        var recipient = await SpawnMessengerPda(held: true);
        await RunTicks(30);

        string senderId = null!, recipientId = null!, conversation = null!;
        await Server.WaitAssertion(() =>
        {
            senderId = Card(sender).UserId!;
            recipientId = Card(recipient).UserId!;
            conversation = PdaMessengerConversation.GetId(senderId, recipientId);
        });

        const string oldText = "Prior direct message";
        await OpenMessenger(sender);
        await Send(sender, new PdaMessengerSendMessage(recipientId, oldText));
        await CloseBui(PdaUiKey.Key, sender);

        await OpenMessenger(recipient);
        await Send(recipient, new PdaMessengerOpenConversation(conversation));
        await Send(recipient, new PdaMessengerSetBlocked(senderId, true));
        await Pair.RunUntilSynced();

        PdaMessengerUiFragment fragment = null!;
        ContainerButton placeholder = null!;
        await Client.WaitAssertion(() =>
        {
            fragment = GetControlFromChildren<PdaMessengerUiFragment>(_ => true, UiMan.WindowRoot);
            var reveal = Loc.GetString("pda-messenger-ui-reveal-blocked-message");
            placeholder = GetControlFromChildren<ContainerButton>(button => button.ToolTip == reveal, fragment);
            Assert.That(GetControlFromChildren<LineEdit>(input => input.Name == "MessageInput", fragment).Editable, Is.False);
            Assert.That(GetControlFromChildren<Button>(button => button.Name == "AttachButton", fragment).Disabled, Is.True);
            Assert.That(HasIncomingBody(), Is.False);
            Assert.That(TryGetControlFromChildren<Label>(label => label.Text == oldText, fragment, out _),
                Is.False, "The sidebar must not show the covered message preview.");
        });
        await ClickControl(placeholder);
        await Client.WaitAssertion(() => Assert.That(HasIncomingBody(), Is.True));

        await WaitToPost();
        await Send(recipient, new PdaMessengerSendMessage(senderId, "Blocked attempted reply"));
        await CloseBui(PdaUiKey.Key, recipient);
        await OpenMessenger(sender);
        await WaitToPost();
        await Send(sender, new PdaMessengerSendMessage(recipientId, "Blocked attempted message"));
        await Pair.RunUntilSynced();
        await Server.WaitAssertion(() =>
        {
            Assert.That(Card(recipient).BlockedUserIds, Does.Contain(senderId));
            Assert.That(Relay.Conversations[conversation].Messages.Single().Text, Is.EqualTo(oldText));
            Assert.That(Card(recipient).History[conversation].Messages.Single().Text, Is.EqualTo(oldText));
            Assert.That(Card(sender).History[conversation].Messages.Single().Text, Is.EqualTo(oldText));
        });
        await CloseBui(PdaUiKey.Key, sender);

        await OpenMessenger(recipient);
        await Send(recipient, new PdaMessengerSetBlocked(senderId, false));
        await WaitToPost();
        await Send(recipient, new PdaMessengerSendMessage(senderId, "Direct reply after unblocking"));
        await CloseBui(PdaUiKey.Key, recipient);
        await OpenMessenger(sender);
        await WaitToPost();
        await Send(sender, new PdaMessengerSendMessage(recipientId, "Direct message after unblocking"));
        await Pair.RunUntilSynced();
        await Server.WaitAssertion(() => Assert.That(Relay.Conversations[conversation].Messages.Select(message => message.Text),
            Is.EqualTo(new[] { oldText, "Direct reply after unblocking", "Direct message after unblocking" })));
        await CloseBui(PdaUiKey.Key, sender);

        bool HasIncomingBody() => TryGetControlFromChildren<RichTextLabel>(
            label => label.Text?.Contains(oldText, StringComparison.Ordinal) == true, fragment, out _);
    }

    [Test]
    public async Task FourPersonChatShowsTheAuthorOfEachIncomingMessage()
    {
        await SetupRelay();
        var viewer = await SpawnMessengerPda(held: true);
        var authors = new (NetEntity Pda, string Name, string Message)[]
        {
            (await SpawnMessengerPda(), "Alex Finch", "Yes"),
            (await SpawnMessengerPda(), "Fran Dale", "Ready"),
            (await SpawnMessengerPda(), "Sam Hale", "On it"),
        };
        var authorIds = new List<string>();
        await Server.WaitAssertion(() =>
        {
            var idCards = SEntMan.System<SharedIdCardSystem>();
            foreach (var (pda, name, _) in authors)
            {
                var physicalId = SEntMan.GetComponent<PdaComponent>(ToServer(pda)).ContainedId!.Value;
                Assert.That(idCards.TryChangeFullName(physicalId, name), Is.True);
                authorIds.Add(Card(pda).UserId!);
            }
        });
        await RunTicks(30);

        await OpenMessenger(viewer);
        const string title = "Four station workers";
        await Send(viewer, new PdaMessengerCreateGroup(title, authorIds));
        string conversation = null!;
        await Server.WaitAssertion(() =>
        {
            var group = Relay.Conversations.Values.Single(group => group.Title == title);
            conversation = group.Id;
            Assert.That(group.Participants, Has.Count.EqualTo(4));
        });
        await CloseBui(PdaUiKey.Key, viewer);

        foreach (var (pda, _, message) in authors)
        {
            await OpenMessenger(pda);
            await Send(pda, new PdaMessengerSendMessage(conversation, message));
            await CloseBui(PdaUiKey.Key, pda);
        }

        await OpenMessenger(viewer);
        await Send(viewer, new PdaMessengerOpenConversation(conversation));
        const string ownReply = "Thanks, everyone";
        await WaitToPost();
        await Send(viewer, new PdaMessengerSendMessage(conversation, ownReply));
        await Pair.RunUntilSynced();
        await Server.WaitAssertion(() => Assert.That(Relay.Conversations[conversation].Messages, Has.Count.EqualTo(4)));
        await Client.WaitAssertion(() =>
        {
            var fragment = GetControlFromChildren<PdaMessengerUiFragment>(_ => true, UiMan.WindowRoot);
            var messages = GetControlFromChildren<BoxContainer>(control => control.Name == "MessageList", fragment);
            Assert.That(Controls<RichTextLabel>(messages).Any(label => label.Text?.Contains(ownReply, StringComparison.Ordinal) == true),
                Is.True, "The fourth participant must still see their own outgoing message.");
            foreach (var (_, name, message) in authors)
            {
                var bubble = Controls<ContainerButton>(messages).Single(button =>
                    Controls<RichTextLabel>(button).Any(label => label.Text?.Contains(message, StringComparison.Ordinal) == true));
                var author = Controls<Label>(bubble).Single(label => label.Text == name);
                Assert.That(author.VisibleInTree && author.Width > 0, Is.True,
                    $"A short message must still leave room to draw the name {name} beside its portrait.");
            }
        });
        await CloseBui(PdaUiKey.Key, viewer);
    }

    [Test]
    public async Task PrivateGroupAndSettingsFollowTheIssuedIdBetweenPdas()
    {
        await SetupRelay();
        var creator = await SpawnMessengerPda();
        var recipient = await SpawnMessengerPda();
        var outsider = await SpawnMessengerPda();
        await RunTicks(30);

        string creatorId = null!;
        string recipientId = null!;
        string outsiderId = null!;
        await Server.WaitAssertion(() =>
        {
            creatorId = Card(creator).UserId!;
            recipientId = Card(recipient).UserId!;
            outsiderId = Card(outsider).UserId!;
            Assert.That(Relay.Directory.Keys, Is.SupersetOf(new[] { creatorId, recipientId, outsiderId }));
        });

        await OpenMessenger(creator);
        await Send(creator, new PdaMessengerCreateGroup("Shift notes", new() { recipientId }));
        string groupId = null!;
        await Server.WaitAssertion(() =>
        {
            var group = Relay.Conversations.Values.Single(thread => thread.Title == "Shift notes");
            groupId = group.Id;
            Assert.That(group.Participants.Select(contact => contact.UserId), Is.EquivalentTo(new[] { creatorId, recipientId }));
        });
        Guid image = default;
        await Server.WaitAssertion(() =>
        {
            // The original is available only in the creator's gallery, not to other callers of the cartridge.
            var media = SEntMan.System<PdaMediaStoreSystem>();
            var entry = media.Store("Cargo", PdaMediaSourceKind.Photo, new PdaMediaImage(96, 96, null, new byte[96 * 96 * 3]));
            image = entry!.ImageId;
            Assert.That(SEntMan.System<NanoGallerySystem>().SaveFromChat(SEntMan.GetEntity(creator), SPlayer, image), Is.True);
        });
        await WaitToPost();
        await Send(creator, new PdaMessengerSendMessage(groupId, "Check the cargo manifest.", image));

        await Server.WaitAssertion(() =>
        {
            var history = Cartridge(recipient).History[recipientId][groupId];
            Assert.That(history.Messages.Single().Text, Is.EqualTo("Check the cargo manifest."));
            Assert.That(Cartridge(outsider).History[outsiderId].Keys, Does.Not.Contain(groupId));
        });

        await OpenMessenger(recipient);
        var post = -1;
        await Server.WaitAssertion(() =>
        {
            var delivered = Card(recipient).History[groupId].Messages.Single();
            Assert.That(delivered.ImageId, Is.EqualTo(image));
            post = delivered.Id;
        });
        await Send(recipient, new PdaMessengerCommand(PdaMessengerAction.SaveImage, groupId, post));
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.System<NanoGallerySystem>().Contains(SEntMan.GetEntity(recipient), image), Is.True);
        });
        await Send(recipient, new PdaMessengerSetPresence(PdaMessengerPresence.DoNotDisturb));
        await Send(recipient, new PdaMessengerSendMessage(outsiderId, "Private note."));
        await Send(recipient, new PdaMessengerCommand(PdaMessengerAction.Mute, groupId));
        await Send(recipient, new PdaMessengerSetBlocked(creatorId, true));
        await Server.WaitAssertion(() => AssertPreferences(Card(recipient)));

        // A registered non-member can't post to the group by supplying its actual ID.
        await OpenMessenger(outsider);
        await Send(outsider, new PdaMessengerSendMessage(groupId, "Not a member."));
        await WaitToPost();
        await Send(outsider, new PdaMessengerSendMessage(creatorId, "Unowned image.", image));
        await Send(outsider, new PdaMessengerCommand(PdaMessengerAction.SaveImage, groupId, post));
        await Server.WaitAssertion(() =>
        {
            Assert.That(Relay.Conversations.Keys, Does.Not.Contain(PdaMessengerConversation.GetId(creatorId, outsiderId)));
            Assert.That(SEntMan.System<NanoGallerySystem>().Contains(SEntMan.GetEntity(outsider), image), Is.False);
        });
        await OpenMessenger(creator);
        await Send(creator, new PdaMessengerSendMessage(recipientId, "Blocked DM."));
        await Server.WaitAssertion(() =>
        {
            Assert.That(Relay.Conversations[groupId].Messages, Has.Count.EqualTo(1));
            Assert.That(Relay.Conversations.Keys, Does.Not.Contain(PdaMessengerConversation.GetId(creatorId, recipientId)));
        });

        // DND and group mute silence alerts but do not stop message delivery or unread accounting.
        await CloseBui(PdaUiKey.Key, recipient);
        await RunTicks((int) System.Math.Ceiling(3 / Server.Timing.TickPeriod.TotalSeconds));
        await Send(creator, new PdaMessengerSendMessage(groupId, "A notice while muted."));
        await Server.WaitAssertion(() =>
        {
            var device = Cartridge(recipient);
            Assert.That(device.History[recipientId][groupId].Messages.Select(message => message.Text),
                Is.EqualTo(new[] { "Check the cargo manifest.", "A notice while muted." }));
            Assert.That(device.Unread[groupId], Is.Not.Empty);
        });

        var replacement = await SpawnMessengerPda();
        await Server.WaitAssertion(() =>
        {
            var slots = SEntMan.System<ItemSlotsSystem>();
            var source = SEntMan.GetEntity(recipient);
            var target = SEntMan.GetEntity(replacement);
            Assert.That(slots.TryEject(source, PdaComponent.PdaIdSlotId, null, out var original, doAfter: false), Is.True);
            Assert.That(slots.TryEject(target, PdaComponent.PdaIdSlotId, null, out _, doAfter: false), Is.True);
            Assert.That(slots.TryInsert(target, PdaComponent.PdaIdSlotId, original!.Value, null), Is.True);
        });

        await OpenMessenger(replacement);
        await Server.WaitAssertion(() =>
        {
            var card = Card(replacement);
            Assert.That(card.UserId, Is.EqualTo(recipientId));
            AssertPreferences(card);
            var direct = PdaMessengerConversation.GetId(recipientId, outsiderId);
            Assert.That(card.History[direct].Messages.Single().Text, Is.EqualTo("Private note."));
            Assert.That(Cartridge(replacement).History[recipientId][groupId].Messages.Select(message => message.Text),
                Is.EqualTo(new[] { "Check the cargo manifest.", "A notice while muted." }));
        });

        void AssertPreferences(PdaMessengerIdComponent card)
        {
            Assert.That(card.Presence, Is.EqualTo(PdaMessengerPresence.DoNotDisturb));
            Assert.That(card.MutedConversationIds, Does.Contain(groupId));
            Assert.That(card.BlockedUserIds, Does.Contain(creatorId));
        }
    }

    [Test]
    public async Task ShippedPdaRejectsDuplicateNanoMaxInstallation()
    {
        var pda = await Spawn("PassengerPDA");
        var alias = await Spawn("PdaMessengerCartridge");
        await RunTicks(5);
        await Server.WaitAssertion(() =>
        {
            var uid = SEntMan.GetEntity(pda);
            var loader = SEntMan.GetComponent<CartridgeLoaderComponent>(uid);
            var system = SEntMan.System<CartridgeLoaderSystem>();
            var nanoMax = system.GetAllPrograms(uid)
                .Single(program => SEntMan.HasComponent<PdaMessengerCartridgeComponent>(program));
            Assert.That(SEntMan.GetComponent<MetaDataComponent>(nanoMax).EntityPrototype!.ID, Is.EqualTo("NanoChatCartridge"));
            Assert.That(system.InstallProgram((uid, loader), "PdaMessengerCartridge"), Is.False);
            Assert.That(system.InstallProgram((uid, loader), "NanoChatCartridge"), Is.False);
            Assert.That(SEntMan.System<ItemSlotsSystem>().TryInsert(uid, CartridgeLoaderComponent.CartridgeSlotId,
                SEntMan.GetEntity(alias), SPlayer), Is.False);
        });
    }

    [Test]
    public async Task GroupEditorKeepsDraftAcrossPickerAndCommitsOnlyOnSave()
    {
        await SetupRelay();
        var creator = await SpawnMessengerPda(held: true);
        var member = await SpawnMessengerPda();
        await RunTicks(30);

        string memberId = null!, groupId = null!;
        await Server.WaitAssertion(() => memberId = Card(member).UserId!);
        await OpenMessenger(creator);
        await Send(creator, new PdaMessengerCreateGroup("Shipping", [memberId]));
        await WaitToPost();
        await Server.WaitAssertion(() => groupId = Relay.Conversations.Values.Single(group => group.Title == "Shipping").Id);

        await ClickWindow("chat-menu");
        await Click(root => Controls<Button>(root.Root!.ModalRoot)
            .Single(button => button.VisibleInTree && button.Text == Text("group-info")));
        await Client.WaitAssertion(() =>
        {
            var window = GetWindow<PdaMenu>();
            Assert.That(Controls<Label>(window).Any(label => label.VisibleInTree && label.Text == Text("group-owner")), Is.True);
            var count = Loc.GetString("pda-messenger-ui-group-member-total", ("count", 2));
            var presence = Loc.GetString("pda-messenger-ui-group-member-presence", ("total", count), ("online", 2));
            Assert.That(Controls<Label>(window).Any(label => label.VisibleInTree && label.Text == presence), Is.True);
        });
        await ClickWindow("manage-group");
        await Rename("Draft");
        await ClickWindow("choose-group-icon");
        await ClickWindow("group-icon-cargo");
        await AssertInput("Draft");
        await ClickWindow("group-edit-cancel");
        await Server.WaitAssertion(() =>
        {
            var group = Relay.Conversations[groupId];
            Assert.That(group.Title, Is.EqualTo("Shipping"));
            Assert.That(group.GroupIcon, Is.Null);
        });

        await ClickWindow("manage-group");
        await AssertInput("Shipping");
        await Rename("New shipping");
        await ClickWindow("choose-group-icon");
        await ClickWindow("group-icon-medical");
        await AssertInput("New shipping");

        // A normal writing restriction must not discard the editor's title or chosen badge.
        await Server.WaitPost(() => SEntMan.EnsureComponent<BlockWritingComponent>(SPlayer));
        await ClickWindow("group-edit-save");
        await Pair.RunUntilSynced();
        await AssertInput("New shipping");
        await Client.WaitAssertion(() => Assert.That(Controls<Label>(GetWindow<PdaMenu>())
            .Any(label => label.Name == "GroupEditError" && label.VisibleInTree), Is.True));
        await Server.WaitAssertion(() => Assert.That(Relay.Conversations[groupId].Title, Is.EqualTo("Shipping")));

        await Server.WaitPost(() => SEntMan.RemoveComponent<BlockWritingComponent>(SPlayer));
        await ClickWindow("group-edit-save");
        await Pair.RunUntilSynced();
        await Server.WaitAssertion(() =>
        {
            var group = Card(member).History[groupId];
            Assert.That(group.Title, Is.EqualTo("New shipping"));
            Assert.That(group.GroupIcon, Is.EqualTo(PdaMessengerGroupIcon.Medical));
        });

        await OpenMessenger(member);
        await Send(member, new PdaMessengerEditGroup(groupId, "New shipping", PdaMessengerGroupIcon.Cargo));
        await Send(member, new PdaMessengerEditGroup(groupId, "Member cannot edit", null));
        await CloseBui(PdaUiKey.Key, member);
        await OpenMessenger(creator);
        await WaitToPost();
        await Send(creator, new PdaMessengerEditGroup(groupId, new string('x', PdaMessengerConversation.MaxTitleLength + 1), null));
        await Send(creator, new PdaMessengerEditGroup(groupId, "Invalid icon", (PdaMessengerGroupIcon) byte.MaxValue));
        await Server.WaitAssertion(() =>
        {
            var group = Relay.Conversations[groupId];
            Assert.That(group.Title, Is.EqualTo("New shipping"));
            Assert.That(group.GroupIcon, Is.EqualTo(PdaMessengerGroupIcon.Medical));
        });

        await WaitToPost();
        await ClickWindow("manage-group");
        await ClickWindow("choose-group-icon");
        await ClickWindow("remove-group-icon");
        await AssertInput("New shipping");
        await Server.WaitAssertion(() =>
            Assert.That(Relay.Conversations[groupId].GroupIcon, Is.EqualTo(PdaMessengerGroupIcon.Medical)));
        await ClickWindow("group-edit-save");
        await Pair.RunUntilSynced();
        await Server.WaitAssertion(() =>
        {
            var group = Relay.Conversations[groupId];
            var memberGroup = Card(member).History[groupId];
            Assert.That(group.Title, Is.EqualTo("New shipping"));
            Assert.That(group.GroupIcon, Is.Null);
            Assert.That(memberGroup.Title, Is.EqualTo("New shipping"));
            Assert.That(memberGroup.GroupIcon, Is.Null);
        });

        static string Text(string key) => Loc.GetString("pda-messenger-ui-" + key);

        Task ClickWindow(string key) => Click(root => Controls<BaseButton>(root)
            .Last(button => button.VisibleInTree &&
                (button.ToolTip == Text(key) || button is Button textButton && textButton.Text == Text(key))));

        async Task Click(Func<PdaMenu, BaseButton> find)
        {
            BaseButton button = null!;
            await Client.WaitAssertion(() =>
            {
                button = find(GetWindow<PdaMenu>());
                button.Mode = BaseButton.ActionMode.Press;
            });
            await ClickControl(button);
        }

        LineEdit Input()
            => Controls<LineEdit>(GetWindow<PdaMenu>())
                .Single(control => control.VisibleInTree && control.Name == "GroupTitleInput");

        Task Rename(string title)
            => Client.WaitAssertion(() => Input().SetText(title, invokeEvent: true));

        Task AssertInput(string title)
            => Client.WaitAssertion(() => Assert.That(Input().Text, Is.EqualTo(title)));
    }

    [Test]
    public async Task AddingGroupMembersDoesNotShareHistoryOrAttachmentsFromBeforeJoining()
    {
        await SetupRelay();
        var creator = await SpawnMessengerPda(held: true);
        var member = await SpawnMessengerPda();
        var newcomer = await SpawnMessengerPda();
        await RunTicks(30);

        string groupId = null!, newcomerName = null!, newcomerId = null!, memberId = null!;
        Guid image = default;
        await Server.WaitAssertion(() =>
        {
            newcomerId = Card(newcomer).UserId!;
            newcomerName = "New crew member";
            var newcomerCard = SEntMan.GetComponent<PdaComponent>(ToServer(newcomer)).ContainedId!.Value;
            Assert.That(SEntMan.System<SharedIdCardSystem>().TryChangeFullName(newcomerCard, newcomerName), Is.True);
            memberId = Card(member).UserId!;
            var media = SEntMan.System<PdaMediaStoreSystem>();
            image = media.Store("Old attachment", PdaMediaSourceKind.Photo,
                new PdaMediaImage(96, 96, null, new byte[96 * 96 * 3]))!.ImageId;
            Assert.That(SEntMan.System<NanoGallerySystem>().SaveFromChat(ToServer(creator), SPlayer, image), Is.True);
        });

        // The relay first saw the stock ID name. An open/close registers the renamed card
        // through the real PDA path, rather than relying on an idle keepalive timer.
        await OpenMessenger(newcomer);
        await CloseBui(PdaUiKey.Key, newcomer);
        await Server.WaitAssertion(() =>
            Assert.That(Relay.Directory[newcomerId].Contact.Name, Is.EqualTo(newcomerName)));
        await OpenMessenger(creator);
        await Server.WaitAssertion(() => Assert.That(Cartridge(creator).Contacts.Single(contact =>
            contact.UserId == newcomerId).Name, Is.EqualTo(newcomerName)));

        await Send(creator, new PdaMessengerCreateGroup("Member history", [memberId]));
        await WaitToPost();
        await Server.WaitAssertion(() => groupId = Relay.Conversations.Values.Single(group => group.Title == "Member history").Id);
        await Send(creator, new PdaMessengerSendMessage(groupId, "Before the invitation", image));
        await WaitToPost();

        var old = -1;
        await Server.WaitAssertion(() => old = Relay.Conversations[groupId].Messages.Single().Id);
        await Send(creator, new PdaMessengerCommand(PdaMessengerAction.Pin, groupId, old));

        await OpenMessenger(member);
        await Send(member, new PdaMessengerAddGroupMembers(groupId, [newcomerId]));
        await CloseBui(PdaUiKey.Key, member);
        await OpenMessenger(creator);
        await WaitToPost();
        await Send(creator, new PdaMessengerAddGroupMembers(groupId, [newcomerId, newcomerId]));
        await WaitToPost();
        await Server.WaitAssertion(() =>
        {
            Assert.That(Relay.Conversations[groupId].Participants, Has.Count.EqualTo(2));
            Assert.That(Card(newcomer).History.Keys, Does.Not.Contain(groupId));
        });

        string Text(string key) => Loc.GetString("pda-messenger-ui-" + key);
        await Click(root => Controls<BaseButton>(root).Last(button =>
            button.VisibleInTree && button.ToolTip == Text("chat-menu")));
        await Click(root => Controls<Button>(root.Root!.ModalRoot).Single(button =>
            button.VisibleInTree && button.Text == Text("group-info")));
        await Click(root => Controls<BaseButton>(root).Single(button =>
            button.VisibleInTree && button.ToolTip == Text("group-add-members")));
        await Click(root => Controls<Button>(root).Single(button => button.VisibleInTree && button.ToolTip == newcomerName));
        await Click(root => Controls<Button>(root).Single(button =>
            button.VisibleInTree && button.Text == Text("group-add-confirm")));
        await Pair.RunUntilSynced();
        await Server.WaitAssertion(() =>
        {
            Assert.That(Relay.Conversations[groupId].Participants, Has.Count.EqualTo(3));
            Assert.That(Card(member).History[groupId].PinnedMessageId, Is.EqualTo(old));
            var notice = Card(newcomer).History[groupId].Messages.Single();
            Assert.That(notice.GroupMembersAdded, Is.EqualTo(newcomerName));
            Assert.That(notice.SentOn, Is.EqualTo(SEntMan.GetComponent<PdaComponent>(ToServer(creator)).CurrentDate.Date));
            Assert.That(notice.SenderId, Is.Empty);
            Assert.That(notice.Text, Is.Empty);
            Assert.That(Card(newcomer).History[groupId].PinnedMessageId, Is.Null);
        });

        await Click(root => Controls<BaseButton>(root).Last(button =>
            button.VisibleInTree && button.ToolTip == Text("back")));
        await Client.WaitAssertion(() =>
        {
            var notice = Controls<Label>(GetWindow<PdaMenu>()).Single(label => label.VisibleInTree &&
                label.Text == Loc.GetString("pda-messenger-ui-group-members-added", ("names", newcomerName)));
            Assert.That(notice.MouseFilter, Is.EqualTo(Control.MouseFilterMode.Ignore));
        });

        var noticeId = -1;
        await Server.WaitAssertion(() => noticeId = Relay.Conversations[groupId].Messages.Last().Id);
        await WaitToPost();
        await Send(creator, new PdaMessengerCommand(PdaMessengerAction.Pin, groupId, noticeId));
        await WaitToPost();
        await Send(creator, new PdaMessengerSendMessage(groupId, "Not a replyable entry", ReplyToId: noticeId));
        await Server.WaitAssertion(() =>
        {
            Assert.That(Relay.Conversations[groupId].Messages, Has.Count.EqualTo(2));
            Assert.That(Relay.Conversations[groupId].PinnedMessageId, Is.EqualTo(old));
        });

        // A live reply reaches the new member without the pre-join quote reference.
        await WaitToPost();
        await Send(creator, new PdaMessengerSendMessage(groupId, "After the invitation", ReplyToId: old));
        await OpenMessenger(newcomer);
        await Send(newcomer, new PdaMessengerOpenConversation(groupId));
        await Send(newcomer, new PdaMessengerCommand(PdaMessengerAction.SaveImage, groupId, old));
        await Server.WaitAssertion(() =>
        {
            var visible = Card(newcomer).History[groupId];
            Assert.That(visible.Messages, Has.Count.EqualTo(2));
            Assert.That(visible.Messages.Last().Text, Is.EqualTo("After the invitation"));
            Assert.That(visible.Messages.Last().ReplyToId, Is.Null);
            Assert.That(visible.PinnedMessageId, Is.Null);
            Assert.That(Card(member).History[groupId].Messages.Last().ReplyToId, Is.EqualTo(old));
            Assert.That(SEntMan.System<NanoGallerySystem>().Contains(ToServer(newcomer), image), Is.False);
        });

        // Drop the PDA's registration, mutate group metadata, then reopen with its original ID.
        // The stale revision forces the server's full per-member snapshot rather than an append delta.
        EntityUid savedCard = default;
        await CloseBui(PdaUiKey.Key, newcomer);
        await Server.WaitAssertion(() =>
        {
            var slots = SEntMan.System<ItemSlotsSystem>();
            Assert.That(slots.TryEject(ToServer(newcomer), PdaComponent.PdaIdSlotId, null, out var saved, doAfter: false), Is.True);
            savedCard = saved!.Value;
        });
        await OpenMessenger(creator);
        await WaitToPost();
        await Send(creator, new PdaMessengerEditGroup(groupId, "Renamed during reconnect", null));
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.System<ItemSlotsSystem>().TryInsert(ToServer(newcomer), PdaComponent.PdaIdSlotId, savedCard, null), Is.True);
        });
        await OpenMessenger(newcomer);
        await Server.WaitAssertion(() =>
        {
            var refreshed = Card(newcomer).History[groupId];
            Assert.That(refreshed.Title, Is.EqualTo("Renamed during reconnect"));
            Assert.That(refreshed.Messages, Has.Count.EqualTo(2));
            Assert.That(refreshed.Messages[0].GroupMembersAdded, Is.EqualTo(newcomerName));
            Assert.That(refreshed.Messages.Last().Text, Is.EqualTo("After the invitation"));
            Assert.That(refreshed.Messages.Last().ReplyToId, Is.Null);
            Assert.That(refreshed.PinnedMessageId, Is.Null);
        });

        async Task Click(Func<PdaMenu, BaseButton> find)
        {
            BaseButton button = null!;
            await Client.WaitAssertion(() =>
            {
                button = find(GetWindow<PdaMenu>());
                button.Mode = BaseButton.ActionMode.Press;
            });
            await ClickControl(button);
        }
    }

    [Test]
    public async Task EditComposerKeepsTextAfterARejectedEditAndRestoresDraftOnAcceptance()
    {
        await SetupRelay();
        var sender = await SpawnMessengerPda(held: true);
        var recipient = await SpawnMessengerPda();
        await RunTicks(30);

        string recipientId = null!, id = null!;
        await Server.WaitAssertion(() =>
        {
            recipientId = Card(recipient).UserId!;
            id = PdaMessengerConversation.GetId(Card(sender).UserId!, recipientId);
        });

        const string original = "Before editing";
        const string draft = "Unsent draft";
        const string replacement = "Corrected text";
        await OpenMessenger(sender);
        await Send(sender, new PdaMessengerSendMessage(recipientId, original));
        await Send(sender, new PdaMessengerOpenConversation(id));
        await Pair.RunUntilSynced();

        int postId = default;
        await Server.WaitAssertion(() => postId = Relay.Conversations[id].Messages.Single().Id);
        await Client.WaitPost(() => Input().SetText(draft, invokeEvent: true));
        await Click(() => Controls<ContainerButton>(Fragment()).Single(button =>
            button.Name == "NanoMaxMessage-" + postId), EngineKeyFunctions.UIRightClick);
        await Click(() => Controls<ContextMenuElement>(Fragment().Root!.ModalRoot).Single(button =>
            button.Name == "NanoMaxMessageMenu-edit" && button.VisibleInTree));
        await Client.WaitPost(() => Input().SetText(replacement, invokeEvent: true));

        await WaitToPost();
        const string cooldownPost = "A quick follow-up";
        await Client.WaitPost(() =>
        {
            Assert.That(TryGetBui(PdaUiKey.Key, out var bui, sender), Is.True);
            bui!.SendMessage(new CartridgeUiMessage(new PdaMessengerUiMessageEvent(
                new PdaMessengerSendMessage(recipientId, cooldownPost))));
        });
        // Submit within the same cooldown window, without the normal Send helper's extra ticks.
        await Click(SendButton);
        await Pair.RunUntilSynced();
        await RunTicks(10);
        await Server.WaitAssertion(() =>
        {
            var messages = Relay.Conversations[id].Messages;
            Assert.That(messages.Single(post => post.Id == postId).Text, Is.EqualTo(original));
            Assert.That(messages.Select(post => post.Text), Does.Contain(cooldownPost));
        });
        await Client.WaitAssertion(() =>
        {
            Assert.That(Input().Text, Is.EqualTo(replacement));
            Assert.That(SendButton().Disabled, Is.False);
        });

        await WaitToPost();
        await Click(SendButton);
        await Pair.RunUntilSynced();
        await RunTicks(10);
        await Server.WaitAssertion(() => Assert.That(Relay.Conversations[id].Messages.Single(post => post.Id == postId).Text,
            Is.EqualTo(replacement)));
        await Client.WaitAssertion(() => Assert.That(Input().Text, Is.EqualTo(draft)));

        PdaMessengerUiFragment Fragment() => GetControlFromChildren<PdaMessengerUiFragment>(_ => true, UiMan.WindowRoot);
        LineEdit Input() => Controls<LineEdit>(Fragment()).Single(input => input.Name == "MessageInput");
        Button SendButton() => Controls<Button>(Fragment()).Single(button => button.Name == "SendButton");

        async Task Click(Func<BaseButton> find, BoundKeyFunction? key = null)
        {
            BaseButton button = null!;
            await Client.WaitAssertion(() =>
            {
                button = find();
                Assert.That(button.VisibleInTree, Is.True);
                button.Mode = BaseButton.ActionMode.Press;
            });
            await ClickControl(button, key);
        }
    }

    [Test]
    public async Task GroupMemberProfileBackAndMuteTargetThePerson()
    {
        await SetupRelay();
        var creator = await SpawnMessengerPda(held: true);
        var member = await SpawnMessengerPda();
        await RunTicks(30);

        string memberId = null!, creatorId = null!, groupId = null!, memberName = null!;
        await Server.WaitAssertion(() =>
        {
            memberId = Card(member).UserId!;
            creatorId = Card(creator).UserId!;
        });
        await OpenMessenger(creator);
        await Send(creator, new PdaMessengerCreateGroup("Member profile", new() { memberId }));
        await Pair.RunUntilSynced();
        await Server.WaitAssertion(() =>
        {
            var group = Card(creator).History.Values.Single(group => group.Title == "Member profile");
            groupId = group.Id;
            memberName = group.Participants.Single(person => person.UserId == memberId).Name;
        });

        BaseButton FindWindowControl(string toolTip)
            => Controls<BaseButton>(GetWindow<PdaMenu>())
                .Last(button => button.VisibleInTree && button.ToolTip == toolTip);

        async Task Click(Func<BaseButton> find)
        {
            BaseButton button = null!;
            await Client.WaitAssertion(() =>
            {
                button = find();
                button.Mode = BaseButton.ActionMode.Press;
            });
            await ClickControl(button);
        }

        BaseButton AuxButton(string key) => FindWindowControl(Loc.GetString("pda-messenger-ui-" + key));

        await Client.WaitAssertion(() =>
        {
            var window = GetWindow<PdaMenu>();
            var dot = Controls<PanelContainer>(window).Single(panel => panel.Name == "ChatPeerDot");
            Assert.That(dot.Visible, Is.False);
        });
        await Click(() => FindWindowControl(Loc.GetString("pda-messenger-ui-chat-menu")));
        await Click(() => Controls<Button>(GetWindow<PdaMenu>().Root!.ModalRoot)
            .Single(button => button.VisibleInTree && button.Text == Loc.GetString("pda-messenger-ui-group-info")));
        await Click(() => FindWindowControl(memberName));
        await Client.WaitAssertion(() => Assert.That(AuxButton("profile-message").VisibleInTree, Is.True));
        await Click(() => AuxButton("back"));
        await Client.WaitAssertion(() => Assert.That(FindWindowControl(memberName).VisibleInTree, Is.True));
        await Click(() => FindWindowControl(memberName));
        await Click(() => AuxButton("mute"));
        await Pair.RunUntilSynced();
        await Client.WaitAssertion(() => Assert.That(AuxButton("unmute").VisibleInTree, Is.True));
        await Click(() => AuxButton("profile-more"));
        await Click(() => Controls<Button>(GetWindow<PdaMenu>().Root!.ModalRoot)
            .Single(button => button.VisibleInTree && button.Text == Loc.GetString("pda-messenger-ui-block")));
        await Pair.RunUntilSynced();
        await Server.WaitAssertion(() => Assert.That(Card(creator).BlockedUserIds, Does.Contain(memberId)));
        await Client.WaitAssertion(() => Assert.That(AuxButton("profile-message").VisibleInTree, Is.True));

        await Click(() => AuxButton("profile-more"));
        await Click(() => Controls<Button>(GetWindow<PdaMenu>().Root!.ModalRoot)
            .Single(button => button.VisibleInTree && button.Text == Loc.GetString("pda-messenger-ui-unblock")));
        await Pair.RunUntilSynced();
        await Server.WaitAssertion(() =>
        {
            Assert.That(Card(creator).MutedConversationIds, Does.Contain(PdaMessengerConversation.GetId(creatorId, memberId)));
            Assert.That(Card(creator).MutedConversationIds, Does.Not.Contain(groupId));
            Assert.That(Card(creator).BlockedUserIds, Does.Not.Contain(memberId));
            Assert.That(Cartridge(creator).OpenConversation, Is.EqualTo(groupId));
        });
    }

    [Test]
    public async Task GalleryPreviewCanCancelAndSendOneCaptionedMessage()
    {
        await SetupRelay();
        var sender = await SpawnMessengerPda(held: true);
        var recipient = await SpawnMessengerPda();
        await RunTicks(30);

        const string imageTitle = "Shift crew photo";
        const string draft = "A work in progress";
        const string caption = "The crew after shift";
        string recipientId = null!, groupId = null!;
        Guid image = default;
        await Server.WaitAssertion(() =>
        {
            recipientId = Card(recipient).UserId!;
            var media = SEntMan.System<PdaMediaStoreSystem>();
            image = media.Store(imageTitle, PdaMediaSourceKind.Photo, new PdaMediaImage(96, 96, null, new byte[96 * 96 * 3]))!.ImageId;
            Assert.That(SEntMan.System<NanoGallerySystem>().SaveFromChat(ToServer(sender), SPlayer, image), Is.True);
        });
        await OpenMessenger(sender);
        await Send(sender, new PdaMessengerCreateGroup("Photo preview", new() { recipientId }));
        await Pair.RunUntilSynced();
        await Server.WaitAssertion(() =>
            groupId = Card(sender).History.Values.Single(group => group.Title == "Photo preview").Id);

        PdaMessengerUiFragment Fragment() => GetControlFromChildren<PdaMessengerUiFragment>(_ => true, UiMan.WindowRoot);
        LineEdit Input(string name) => Controls<LineEdit>(Fragment()).Single(input => input.Name == name);
        Button Action(string key) => Controls<Button>(Fragment()).Single(button =>
            button.VisibleInTree && button.Text == Loc.GetString("pda-messenger-ui-" + key));

        async Task Click(Func<BaseButton> find)
        {
            BaseButton button = null!;
            await Client.WaitAssertion(() =>
            {
                button = find();
                Assert.That(button.VisibleInTree, Is.True);
                button.Mode = BaseButton.ActionMode.Press;
            });
            await ClickControl(button);
        }

        async Task OpenPreview()
        {
            await Click(() => Controls<Button>(Fragment()).Single(button => button.Name == "AttachButton"));
            await Click(() => Controls<ContainerButton>(Fragment()).Single(button => button.VisibleInTree && button.ToolTip == imageTitle));
        }

        await Client.WaitPost(() => Input("MessageInput").SetText(draft, invokeEvent: true));
        await OpenPreview();
        await Client.WaitAssertion(() => Assert.That(Input("AttachmentCaptionInput").Text, Is.EqualTo(draft)));
        await Client.WaitPost(() => Input("AttachmentCaptionInput").SetText("Discarded caption", invokeEvent: true));
        await Click(() => Action("cancel"));
        await Client.WaitAssertion(() => Assert.That(Input("MessageInput").Text, Is.EqualTo(draft)));
        await Server.WaitAssertion(() =>
        {
            Assert.That(Relay.Conversations[groupId].Messages, Is.Empty);
            Assert.That(Card(recipient).History[groupId].Messages, Is.Empty);
        });

        await OpenPreview();
        await Client.WaitPost(() => Input("AttachmentCaptionInput").SetText(caption, invokeEvent: true));
        await WaitToPost();
        await Click(() => Action("send"));
        await Pair.RunUntilSynced();
        await Server.WaitAssertion(() =>
        {
            var post = Relay.Conversations[groupId].Messages.Single();
            var delivered = Card(recipient).History[groupId].Messages.Single();
            Assert.That(post.Text, Is.EqualTo(caption));
            Assert.That(post.ImageId, Is.EqualTo(image));
            Assert.That(delivered.Id, Is.EqualTo(post.Id));
            Assert.That(delivered.Text, Is.EqualTo(caption));
            Assert.That(delivered.ImageId, Is.EqualTo(image));
        });
        await Client.WaitAssertion(() => Assert.That(Input("MessageInput").Text, Is.Empty));
    }

    [Test]
    public async Task BackgroundCaptureRefreshesTheOpenNanoMaxAttachmentPicker()
    {
        await SetupRelay();
        await SpawnTarget("PaintCanvasSmall");
        var sender = await SpawnMessengerPda(held: true);
        var recipient = await SpawnMessengerPda();
        await RunTicks(30);

        const string title = "Background capture";
        var recipientId = string.Empty;
        await Server.WaitAssertion(() =>
        {
            recipientId = Card(recipient).UserId!;
            var surface = SEntMan.GetComponent<PaintSurfaceComponent>(STarget!.Value);
            surface.Image = new PaintImage(surface.Size.X, surface.Size.Y, Robust.Shared.Maths.Color.Red);
            surface.Title = title;
        });

        await OpenMessenger(sender);
        await Send(sender, new PdaMessengerCreateGroup("Live gallery", new() { recipientId }));
        await Pair.RunUntilSynced();

        PdaMessengerUiFragment Fragment() => GetControlFromChildren<PdaMessengerUiFragment>(_ => true, UiMan.WindowRoot);
        Button attach = null!;
        await Client.WaitAssertion(() =>
        {
            attach = Controls<Button>(Fragment()).Single(button => button.Name == "AttachButton" && button.VisibleInTree);
            Assert.That(attach.Disabled, Is.False);
            attach.Mode = BaseButton.ActionMode.Press;
        });
        await ClickControl(attach);
        await Client.WaitAssertion(() => Assert.That(HasCapture(), Is.False));

        await Interact();
        await Pair.RunUntilSynced();
        await Client.WaitAssertion(() => Assert.That(HasCapture(), Is.True));

        bool HasCapture() => Controls<ContainerButton>(Fragment()).Any(button =>
            button.VisibleInTree && button.ToolTip == title);
    }

    [Test]
    public async Task FullMediaPoolReclaimsOrphansWithoutLosingGalleryOrChatImages()
    {
        await SetupRelay();
        var sender = await SpawnMessengerPda(held: true);
        var recipient = await SpawnMessengerPda();
        await RunTicks(30);

        Guid chatImage = default, galleryImage = default;
        string recipientId = null!, id = null!;
        var pixels = new PdaMediaImage(1, 1, null, new byte[3]);
        await Server.WaitAssertion(() =>
        {
            recipientId = Card(recipient).UserId!;
            id = PdaMessengerConversation.GetId(Card(sender).UserId!, recipientId);
            var media = SEntMan.System<PdaMediaStoreSystem>();
            chatImage = media.Store("Chat original", PdaMediaSourceKind.Photo, pixels)!.ImageId;
            galleryImage = media.Store("Gallery original", PdaMediaSourceKind.Photo, pixels)!.ImageId;
            var gallery = SEntMan.System<NanoGallerySystem>();
            Assert.That(gallery.SaveFromChat(ToServer(sender), SPlayer, chatImage), Is.True);
            Assert.That(gallery.SaveFromChat(ToServer(recipient), SPlayer, galleryImage), Is.True);
        });

        await OpenMessenger(sender);
        await Send(sender, new PdaMessengerSendMessage(recipientId, "", chatImage));
        await Pair.RunUntilSynced();
        await Server.WaitAssertion(() =>
        {
            Assert.That(Relay.Conversations[id].Messages.Single().ImageId, Is.EqualTo(chatImage));
            var uid = ToServer(sender);
            var loader = SEntMan.GetComponent<CartridgeLoaderComponent>(uid);
            var cartridges = SEntMan.System<CartridgeLoaderSystem>();
            var gallery = cartridges.TryGetProgram<NanoGalleryCartridgeComponent>(uid)!.Value.Owner;
            cartridges.ActivateProgram((uid, loader), gallery);
        });
        await RunTicks(5);
        await SendBui(PdaUiKey.Key, new CartridgeUiMessage(new NanoGalleryEditMessage(chatImage, null)), sender);
        await RunTicks(5);
        await Server.WaitAssertion(() =>
        {
            var gallery = SEntMan.System<NanoGallerySystem>();
            Assert.That(gallery.GetEntries(ToServer(sender)), Is.Empty);
            Assert.That(gallery.Contains(ToServer(recipient), galleryImage), Is.True);
            var media = SEntMan.System<PdaMediaStoreSystem>();
            // The recycled pair can already contain other tests' images. Observe compaction
            // by following an orphan inserted before this fill, not by guessing the initial count.
            var orphan = media.Store("No owner", PdaMediaSourceKind.Photo, pixels)!.ImageId;
            Assert.That(media.GetEntry(orphan), Is.Not.Null);
            PdaMediaEntry? capture = null;
            for (var i = 0; i < 1024; i++)
            {
                capture = media.Store("New capture", PdaMediaSourceKind.Photo, pixels);
                Assert.That(capture, Is.Not.Null, "A capture should succeed while filling or reclaiming this pool.");
                if (media.GetEntry(orphan) == null)
                    break;
            }

            Assert.That(media.GetEntry(orphan), Is.Null, "A capacity-triggering capture should collect the earlier orphan.");
            Assert.That(capture, Is.Not.Null);
            Assert.That(media.GetEntry(capture!.ImageId), Is.Not.Null);
            Assert.That(media.GetEntry(chatImage), Is.Not.Null);
            Assert.That(media.GetEntry(galleryImage), Is.Not.Null);
        });
    }

    [Test]
    public async Task QuotedAttachmentUsesAuthorizedHistoryAndNeverRevealsBlockedOrDeletedPost()
    {
        await SetupRelay();
        var viewer = await SpawnMessengerPda(held: true);
        var author = await SpawnMessengerPda();
        await RunTicks(30);

        const string caption = "The original picture";
        string authorId = null!, groupId = null!, authorName = null!;
        Guid image = default;
        await Server.WaitAssertion(() =>
        {
            authorId = Card(author).UserId!;
            var media = SEntMan.System<PdaMediaStoreSystem>();
            image = media.Store("Security photo", PdaMediaSourceKind.Photo, new PdaMediaImage(96, 96, null, new byte[96 * 96 * 3]))!.ImageId;
            Assert.That(SEntMan.System<NanoGallerySystem>().SaveFromChat(ToServer(author), SPlayer, image), Is.True);
        });
        await OpenMessenger(viewer);
        await Send(viewer, new PdaMessengerCreateGroup("Quote history", new() { authorId }));
        await Pair.RunUntilSynced();
        await Server.WaitAssertion(() =>
        {
            var group = Card(viewer).History.Values.Single(group => group.Title == "Quote history");
            groupId = group.Id;
            authorName = group.Participants.Single(person => person.UserId == authorId).Name;
        });

        await OpenMessenger(author);
        await WaitToPost();
        await Send(author, new PdaMessengerSendMessage(groupId, caption, image));
        await CloseBui(PdaUiKey.Key, author);
        await Pair.RunUntilSynced();
        var sourceId = -1;
        await Server.WaitAssertion(() => sourceId = Card(viewer).History[groupId].Messages.Single(post => post.ImageId == image).Id);

        PdaMessengerUiFragment Fragment() => GetControlFromChildren<PdaMessengerUiFragment>(_ => true, UiMan.WindowRoot);
        PanelContainer Quote() => Controls<PanelContainer>(Fragment()).Single(panel => panel.Name == "NanoMaxQuote" && panel.VisibleInTree);
        bool HasAuthor(PanelContainer quote, string expected) => Controls<Label>(quote)
            .Any(label => label.Name == "NanoMaxQuoteAuthor" && label.Text?.Contains(expected, StringComparison.Ordinal) == true);
        bool HasThumbnail(PanelContainer quote) => Controls<PdaMediaThumbnail>(quote).Any(x => x.Name == "NanoMaxQuoteThumbnail");
        string Snippet(PanelContainer quote) => Controls<Label>(quote).Single(label => label.Name == "NanoMaxQuoteSnippet").Text!;

        ContainerButton bubble = null!;
        await Client.WaitAssertion(() => bubble = Controls<ContainerButton>(Fragment())
            .Single(button => button.Name == "NanoMaxMessage-" + sourceId && button.VisibleInTree));
        await ClickControl(bubble, EngineKeyFunctions.UIRightClick);

        ContextMenuElement reply = null!;
        await Client.WaitAssertion(() =>
        {
            var menus = Controls<ContextMenuElement>(Fragment().Root!.ModalRoot).Where(item => item.VisibleInTree).ToArray();
            reply = menus.Single(item => item.Name == "NanoMaxMessageMenu-reply");
            Assert.That(menus.Select(item => item.Name), Does.Contain("NanoMaxMessageMenu-forward"));
            Assert.That(menus.Select(item => item.Name), Does.Not.Contain("NanoMaxMessageMenu-delete"));
            reply.Mode = BaseButton.ActionMode.Press;
        });
        await ClickControl(reply);

        await Client.WaitAssertion(() =>
        {
            var quote = Quote();
            Assert.That(HasAuthor(quote, authorName), Is.True);
            Assert.That(Snippet(quote), Is.EqualTo(caption));
            Assert.That(HasThumbnail(quote), Is.True);
        });

        await WaitToPost();
        await Client.WaitPost(() =>
        {
            var input = Controls<LineEdit>(Fragment()).Single(input => input.Name == "MessageInput");
            input.SetText("Thanks!", invokeEvent: true);
            input.ForceSubmitText();
        });
        await Pair.RunUntilSynced();
        await Server.WaitAssertion(() =>
            Assert.That(Card(viewer).History[groupId].Messages.Single(post => post.Text == "Thanks!").ReplyToId, Is.EqualTo(sourceId)));
        await Client.WaitAssertion(() =>
        {
            var quote = Quote();
            Assert.That(HasAuthor(quote, authorName), Is.True);
            Assert.That(Snippet(quote), Is.EqualTo(caption));
            Assert.That(HasThumbnail(quote), Is.True);
        });

        await Send(viewer, new PdaMessengerSetBlocked(authorId, true));
        await Pair.RunUntilSynced();
        await Client.WaitAssertion(() =>
        {
            var quote = Quote();
            Assert.That(HasAuthor(quote, authorName), Is.False);
            Assert.That(Snippet(quote), Is.EqualTo(Loc.GetString("pda-messenger-ui-blocked-message")));
            Assert.That(HasThumbnail(quote), Is.False);
        });

        await OpenMessenger(author);
        await Send(author, new PdaMessengerCommand(PdaMessengerAction.Delete, groupId, sourceId));
        await CloseBui(PdaUiKey.Key, author);
        await Pair.RunUntilSynced();
        await Client.WaitAssertion(() =>
        {
            var quote = Quote();
            Assert.That(HasAuthor(quote, authorName), Is.False);
            Assert.That(Snippet(quote), Is.EqualTo(Loc.GetString("pda-messenger-ui-reply-missing")));
            Assert.That(HasThumbnail(quote), Is.False);
        });
    }

    [Test]
    public async Task ForwardConfirmationSendsSeparateCommentAndRejectsWithoutPartialDelivery()
    {
        await SetupRelay();
        var forwarder = await SpawnMessengerPda(held: true);
        var author = await SpawnMessengerPda();
        var recipient = await SpawnMessengerPda();
        await RunTicks(30);

        const string original = "Picture from the original author";
        const string comment = "A separate note";
        string authorId = null!, recipientId = null!, forwarderId = null!, source = null!, target = null!;
        Guid image = default;
        await Server.WaitAssertion(() =>
        {
            authorId = Card(author).UserId!;
            recipientId = Card(recipient).UserId!;
            forwarderId = Card(forwarder).UserId!;
            target = PdaMessengerConversation.GetId(forwarderId, recipientId);
            var media = SEntMan.System<PdaMediaStoreSystem>();
            image = media.Store("Forward test photo", PdaMediaSourceKind.Photo, new PdaMediaImage(96, 96, null, new byte[96 * 96 * 3]))!.ImageId;
            Assert.That(SEntMan.System<NanoGallerySystem>().SaveFromChat(ToServer(author), SPlayer, image), Is.True);
        });

        await OpenMessenger(forwarder);
        await Send(forwarder, new PdaMessengerCreateGroup("Forward source", new() { authorId }));
        await Pair.RunUntilSynced();
        await Server.WaitAssertion(() =>
            source = Card(forwarder).History.Values.Single(group => group.Title == "Forward source").Id);

        await OpenMessenger(author);
        await WaitToPost();
        await Send(author, new PdaMessengerSendMessage(source, original, image));
        await CloseBui(PdaUiKey.Key, author);
        await Pair.RunUntilSynced();
        var postId = -1;
        await Server.WaitAssertion(() => postId = Card(forwarder).History[source].Messages.Single(post => post.ImageId == image).Id);

        PdaMessengerUiFragment Fragment() => GetControlFromChildren<PdaMessengerUiFragment>(_ => true, UiMan.WindowRoot);
        Button SendButton() => Controls<Button>(Fragment()).Single(button => button.Name == "SendButton");

        async Task Click(Func<BaseButton> find)
        {
            BaseButton button = null!;
            await Client.WaitAssertion(() =>
            {
                button = find();
                Assert.That(button.VisibleInTree, Is.True);
                button.Mode = BaseButton.ActionMode.Press;
            });
            await ClickControl(button);
        }

        ContainerButton bubble = null!;
        await Client.WaitAssertion(() => bubble = Controls<ContainerButton>(Fragment())
            .Single(button => button.Name == "NanoMaxMessage-" + postId && button.VisibleInTree));
        await ClickControl(bubble, EngineKeyFunctions.UIRightClick);
        await Click(() => Controls<ContextMenuElement>(Fragment().Root!.ModalRoot)
            .Single(item => item.Name == "NanoMaxMessageMenu-forward" && item.VisibleInTree));
        await Click(() => Controls<Button>(Fragment()).Single(button => button.Name == "NanoMaxForward-" + recipientId));
        await Pair.RunUntilSynced();

        await Server.WaitAssertion(() =>
        {
            var history = Card(recipient).History;
            Assert.That(history.ContainsKey(target), Is.False, "Choosing the recipient must not send anything.");
        });
        await Client.WaitAssertion(() => Assert.That(SendButton().Disabled, Is.False,
            "A pending forward enables the send action with no typed comment."));
        await Click(() => Controls<CheckBox>(Fragment()).Single(button =>
            button.VisibleInTree && button.Text == Loc.GetString("pda-messenger-ui-forward-hide-author")));
        await Client.WaitPost(() => Controls<LineEdit>(Fragment()).Single(input => input.Name == "MessageInput")
            .SetText(comment, invokeEvent: true));
        await WaitToPost();
        await Click(SendButton);
        await Pair.RunUntilSynced();
        await Client.WaitAssertion(() => Assert.That(Controls<LineEdit>(Fragment())
            .Single(input => input.Name == "MessageInput").Text, Is.Empty,
            "The accepted forward must clear its submitted comment."));

        await Server.WaitAssertion(() =>
        {
            var messages = Card(recipient).History[target].Messages;
            Assert.That(messages.Select(post => post.Text), Is.EqualTo(new[] { comment, original }));
            var stationDay = SEntMan.GetComponent<PdaComponent>(ToServer(forwarder)).CurrentDate.Date;
            Assert.That(messages.Select(post => post.SentOn), Is.EqualTo(new[] { stationDay, stationDay }));
            Assert.That(messages[0].Forwarded, Is.False);
            Assert.That(messages[0].ImageId, Is.Null);
            Assert.That(messages[1].Forwarded, Is.True);
            Assert.That(messages[1].ForwardedAuthor, Is.Null);
            Assert.That(messages[1].SenderId, Is.EqualTo(forwarderId));
            Assert.That(messages[1].ImageId, Is.EqualTo(image));
        });

        await OpenMessenger(recipient);
        await Send(recipient, new PdaMessengerSetBlocked(forwarderId, true));
        await CloseBui(PdaUiKey.Key, recipient);
        await WaitToPost();
        await Send(forwarder, new PdaMessengerForwardMessage(Guid.NewGuid(), source, postId, recipientId, "Never deliver just this", false, 0));
        await Server.WaitAssertion(() => Assert.That(Card(recipient).History[target].Messages, Has.Count.EqualTo(2)));

        await OpenMessenger(author);
        await Send(author, new PdaMessengerCommand(PdaMessengerAction.Delete, source, postId));
        await CloseBui(PdaUiKey.Key, author);
        await WaitToPost();
        await Send(forwarder, new PdaMessengerForwardMessage(Guid.NewGuid(), source, postId, authorId, "Post was deleted", false, 0));
        await Server.WaitAssertion(() =>
        {
            var history = Card(author).History;
            Assert.That(history.ContainsKey(PdaMessengerConversation.GetId(forwarderId, authorId)), Is.False);
        });
    }

    [Test]
    public async Task CommonGroupsProfileShowsOnlyMutualMembershipToItsCurrentCard()
    {
        await SetupRelay();
        var viewer = await SpawnMessengerPda(held: true);
        var peer = await SpawnMessengerPda();
        var third = await SpawnMessengerPda();
        var other = await SpawnMessengerPda();
        const string shared = "Shared rehearsal";
        const string peersOnly = "Peer's private rehearsal";
        const string viewersOnly = "My separate rehearsal";
        const string peerName = "Music technician";
        string peerId = null!, otherId = null!, sharedId = null!;
        await Server.WaitAssertion(() =>
        {
            peerId = Card(peer).UserId!;
            otherId = Card(other).UserId!;
            var id = SEntMan.GetComponent<PdaComponent>(ToServer(peer)).ContainedId!.Value;
            Assert.That(SEntMan.System<SharedIdCardSystem>().TryChangeFullName(id, peerName), Is.True);
        });
        await RunTicks(30);

        await OpenMessenger(peer);
        await Send(peer, new PdaMessengerCreateGroup(peersOnly, [otherId]));
        await CloseBui(PdaUiKey.Key, peer);
        await OpenMessenger(viewer);
        await Send(viewer, new PdaMessengerCreateGroup(viewersOnly, [otherId]));
        await WaitToPost();
        await Send(viewer, new PdaMessengerCreateGroup(shared, [peerId]));
        await Pair.RunUntilSynced();
        await Server.WaitAssertion(() =>
        {
            sharedId = Relay.Conversations.Values.Single(group => group.Title == shared).Id;
            Assert.That(Relay.Directory[peerId].Contact.Name, Is.EqualTo(peerName));
        });

        await Click(root => Controls<ContainerButton>(root).Single(button => button.VisibleInTree && button.Name == "ChatProfileButton"));
        await Click(root => Controls<ContainerButton>(root).Single(button => button.VisibleInTree && button.ToolTip == peerName));
        await Pair.RunUntilSynced();
        await Click(root => Controls<Button>(root).Single(button => button.VisibleInTree && button.ToolTip == Text("common-groups")));
        await Pair.RunUntilSynced();
        await Client.WaitAssertion(() =>
        {
            var buttons = Controls<Button>(GetWindow<PdaMenu>()).Where(button => button.VisibleInTree).Select(button => button.Text);
            Assert.That(buttons, Does.Contain(shared));
            Assert.That(buttons, Does.Not.Contain(peersOnly));
            Assert.That(buttons, Does.Not.Contain(viewersOnly));
        });
        await Click(root => Controls<Button>(root).Single(button => button.VisibleInTree && button.Text == shared));
        await Pair.RunUntilSynced();
        await Server.WaitAssertion(() => Assert.That(Cartridge(viewer).OpenConversation, Is.EqualTo(sharedId)));

        // The same subject is a known contact on another ID, but the result is not carried across cards.
        await CloseBui(PdaUiKey.Key, viewer);
        await OpenMessenger(third);
        await Click(root => Controls<ContainerButton>(root).Single(button => button.VisibleInTree &&
            Controls<Label>(button).Any(label => label.VisibleInTree && label.Text == peerName)));
        await Pair.RunUntilSynced();
        await Click(root => Controls<ContainerButton>(root).Single(button => button.VisibleInTree && button.Name == "ChatProfileButton"));
        await Pair.RunUntilSynced();
        await Client.WaitAssertion(() =>
        {
            var root = GetWindow<PdaMenu>();
            Assert.That(Controls<ContainerButton>(root).Any(button =>
                button.VisibleInTree && button.ToolTip == Text("profile-message")), Is.True);
            Assert.That(Controls<Button>(root).Any(button =>
                button.VisibleInTree && button.ToolTip == Text("common-groups")), Is.False);
        });

        static string Text(string key) => Loc.GetString("pda-messenger-ui-" + key);

        async Task Click(Func<PdaMenu, BaseButton> find)
        {
            BaseButton button = null!;
            await Client.WaitAssertion(() =>
            {
                button = find(GetWindow<PdaMenu>());
                button.Mode = BaseButton.ActionMode.Press;
            });
            await ClickControl(button);
        }
    }

    private static IEnumerable<T> Controls<T>(Control control)
        where T : Control
    {
        foreach (var child in control.Children)
        {
            if (child is T match)
                yield return match;

            foreach (var descendant in Controls<T>(child))
                yield return descendant;
        }
    }

    [Test]
    public async Task MessageSelectionCopiesCurrentVisibleTextAndLeavesTheDraftIntact()
    {
        await SetupRelay();
        var viewer = await SpawnMessengerPda(held: true);
        var author = await SpawnMessengerPda();
        await RunTicks(30);

        string authorId = null!, groupId = null!;
        await Server.WaitAssertion(() => authorId = Card(author).UserId!);
        await OpenMessenger(viewer);
        await Send(viewer, new PdaMessengerCreateGroup("Selection", new() { authorId }));
        await Pair.RunUntilSynced();
        await Server.WaitAssertion(() => groupId = Card(viewer).History.Values.Single(group => group.Title == "Selection").Id);

        const string first = "First visible message";
        const string deleted = "This will be deleted";
        const string last = "Last visible message";
        const string hidden = "This author will be blocked";
        const string draft = "Unsent draft";
        foreach (var line in new[] { first, deleted, last })
        {
            await WaitToPost();
            await Send(viewer, new PdaMessengerSendMessage(groupId, line));
        }

        await CloseBui(PdaUiKey.Key, viewer);
        await OpenMessenger(author);
        await WaitToPost();
        await Send(author, new PdaMessengerSendMessage(groupId, hidden));
        await CloseBui(PdaUiKey.Key, author);
        await OpenMessenger(viewer);
        await Send(viewer, new PdaMessengerOpenConversation(groupId));
        await Pair.RunUntilSynced();

        Dictionary<string, int> ids = null!;
        await Server.WaitAssertion(() => ids = Relay.Conversations[groupId].Messages
            .Where(post => post.GroupMembersAdded == null).ToDictionary(post => post.Text, post => post.Id));

        PdaMessengerUiFragment Fragment() => GetControlFromChildren<PdaMessengerUiFragment>(_ => true, UiMan.WindowRoot);
        T Named<T>(string name) where T : Control => Controls<T>(Fragment()).Single(control => control.Name == name);
        ContainerButton Bubble(string line) => Named<ContainerButton>("NanoMaxMessage-" + ids[line]);

        async Task Click(Func<BaseButton> find, BoundKeyFunction? key = null)
        {
            BaseButton button = null!;
            await Client.WaitAssertion(() =>
            {
                button = find();
                Assert.That(button.VisibleInTree, Is.True);
                button.Mode = BaseButton.ActionMode.Press;
            });
            await ClickControl(button, key);
        }

        async Task Begin(string line)
        {
            await Click(() => Bubble(line), EngineKeyFunctions.UIRightClick);
            await Click(() => Controls<ContextMenuElement>(Fragment().Root!.ModalRoot)
                .Single(item => item.VisibleInTree && item.Name == "NanoMaxMessageMenu-message-selection-select"));
        }

        await Client.WaitPost(() => Named<LineEdit>("MessageInput").SetText(draft, invokeEvent: true));
        await Begin(last);
        foreach (var line in new[] { deleted, first, hidden })
            await Click(() => Named<ContainerButton>("NanoMaxSelectionMark-" + ids[line]));

        await Client.WaitAssertion(() =>
        {
            Assert.That(Fragment().GetSelectedMessageText(), Is.EqualTo(string.Join("\n\n", first, deleted, last, hidden)));
            Assert.That(Named<Label>("MessageSelectionCount").Text,
                Is.EqualTo(Loc.GetString("pda-messenger-ui-message-selection-count", ("count", 4))));
            Assert.That(Named<LineEdit>("MessageInput").VisibleInTree, Is.False);
        });

        await Send(viewer, new PdaMessengerCommand(PdaMessengerAction.Delete, groupId, ids[deleted]));
        await Send(viewer, new PdaMessengerSetBlocked(authorId, true));
        await Pair.RunUntilSynced();
        await Client.WaitAssertion(() =>
        {
            Assert.That(Fragment().GetSelectedMessageText(), Is.EqualTo(first + "\n\n" + last));
            Assert.That(Named<Label>("MessageSelectionCount").Text,
                Is.EqualTo(Loc.GetString("pda-messenger-ui-message-selection-count", ("count", 2))));
        });

        await Click(() => Named<Button>("SelectionCopyButton"));
        await Client.WaitAssertion(() =>
        {
            Assert.That(Fragment().GetSelectedMessageText(), Is.Empty);
            Assert.That(Named<BoxContainer>("MessageSelectionBar").VisibleInTree, Is.False);
            Assert.That(Named<LineEdit>("MessageInput").Text, Is.EqualTo(draft));
        });

        await Begin(first);
        await Click(() => Named<Button>("SelectionCancelButton"), EngineKeyFunctions.CloseModals);
        await Client.WaitAssertion(() =>
        {
            Assert.That(Fragment().GetSelectedMessageText(), Is.Empty);
            Assert.That(Named<BoxContainer>("MessageSelectionBar").VisibleInTree, Is.False);
            Assert.That(Named<LineEdit>("MessageInput").Text, Is.EqualTo(draft));
        });

        await Begin(first);
        await CloseBui(PdaUiKey.Key, viewer);
        await OpenMessenger(viewer);
        await Send(viewer, new PdaMessengerOpenConversation(groupId));
        await Pair.RunUntilSynced();
        await Client.WaitAssertion(() =>
        {
            Assert.That(Fragment().GetSelectedMessageText(), Is.Empty);
            Assert.That(Named<BoxContainer>("MessageSelectionBar").VisibleInTree, Is.False);
        });
    }

    private PdaMessengerServerComponent Relay => SEntMan.GetComponent<PdaMessengerServerComponent>(_relay);

    private PdaMessengerIdComponent Card(NetEntity pda)
    {
        var card = SEntMan.GetComponent<PdaComponent>(SEntMan.GetEntity(pda)).ContainedId;
        return SEntMan.GetComponent<PdaMessengerIdComponent>(card!.Value);
    }

    private PdaMessengerCartridgeComponent Cartridge(NetEntity pda)
        => SEntMan.System<CartridgeLoaderSystem>()
            .TryGetProgram<PdaMessengerCartridgeComponent>(SEntMan.GetEntity(pda))!.Value.Comp;

    private async Task<NetEntity> SpawnMessengerPda(bool held = false)
    {
        return held ? await PlaceInHands("PassengerPDA") : await Spawn("PassengerPDA");
    }

    private async Task OpenMessenger(NetEntity pda)
    {
        await Server.WaitAssertion(() =>
        {
            var uid = SEntMan.GetEntity(pda);
            var loader = SEntMan.GetComponent<CartridgeLoaderComponent>(uid);
            var programs = SEntMan.System<CartridgeLoaderSystem>();
            var messenger = programs.TryGetProgram<PdaMessengerCartridgeComponent>(uid)!.Value.Owner;
            var ui = SEntMan.System<SharedUserInterfaceSystem>();
            if (!ui.IsUiOpen(uid, PdaUiKey.Key, SPlayer))
                Assert.That(ui.TryOpenUi(uid, PdaUiKey.Key, SPlayer), Is.True);
            if (loader.ActiveProgram != messenger)
                programs.ActivateProgram((uid, loader), messenger);
        });
        await RunTicks(5);
        await Pair.RunUntilSynced();
    }

    private async Task WaitToPost()
    {
        await RunTicks((int) Math.Ceiling(0.3 / Server.Timing.TickPeriod.TotalSeconds));
    }

    private async Task Send(NetEntity pda, IPdaMessengerUiMessagePayload action)
    {
        await SendBui(PdaUiKey.Key, new CartridgeUiMessage(new PdaMessengerUiMessageEvent(action)), pda);
        await RunTicks(10);
    }
}
