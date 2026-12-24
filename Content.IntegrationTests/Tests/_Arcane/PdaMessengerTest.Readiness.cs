#nullable enable
using System;
using System.Linq;
using Content.Arcane.Client.PdaMessenger;
using Content.Arcane.Shared.PdaMessenger;
using Content.Shared.Access.Systems;
using Content.Shared.PDA;
using Robust.Client.UserInterface.Controls;

namespace Content.IntegrationTests.Tests._Arcane;

public sealed partial class PdaMessengerTest
{
    [Test]
    public async Task ForwardRequiresTheConfirmedVersionAndKeepsTheForwardedEntryReadOnly()
    {
        await SetupRelay();
        var author = await SpawnMessengerPda();
        var forwarder = await SpawnMessengerPda();
        var recipient = await SpawnMessengerPda();
        await RunTicks(30);

        string authorId = null!, forwarderId = null!, recipientId = null!, source = null!, target = null!;
        await Server.WaitAssertion(() =>
        {
            authorId = Card(author).UserId!;
            forwarderId = Card(forwarder).UserId!;
            recipientId = Card(recipient).UserId!;
            source = PdaMessengerConversation.GetId(authorId, forwarderId);
            target = PdaMessengerConversation.GetId(forwarderId, recipientId);
        });

        await OpenMessenger(author);
        await Send(author, new PdaMessengerSendMessage(forwarderId, "Meet at cargo"));
        PdaMessengerMessage previous = default;
        await Server.WaitAssertion(() => previous = Card(forwarder).History[source].Messages.Single());
        await WaitToPost();
        await Send(author, new PdaMessengerCommand(PdaMessengerAction.Edit, source, previous.Id, "Meet at medbay"));
        await CloseBui(PdaUiKey.Key, author);
        var currentVersion = -1;
        await Server.WaitAssertion(() =>
        {
            var current = Card(forwarder).History[source].Messages.Single();
            currentVersion = current.ContentRevision;
            Assert.That(currentVersion, Is.GreaterThan(previous.ContentRevision));
        });

        await OpenMessenger(forwarder);
        var stale = new PdaMessengerForwardMessage(Guid.NewGuid(), source, previous.Id, recipientId,
            "The meeting point", false, previous.ContentRevision);
        await Send(forwarder, stale);
        await Server.WaitAssertion(() =>
        {
            Assert.That(Relay.Conversations.Keys, Does.Not.Contain(target));
            Assert.That(Card(recipient).History.Keys, Does.Not.Contain(target));
        });

        await WaitToPost();
        await Send(forwarder, stale with { RequestId = Guid.NewGuid(), SourceContentRevision = currentVersion });
        var commentId = -1;
        await Server.WaitAssertion(() =>
        {
            var conversation = Relay.Conversations[target];
            var forwarded = conversation.Messages[1];
            commentId = conversation.Messages[0].Id;
            Assert.That(Card(recipient).History[target].Messages.Select(post => post.Text),
                Is.EqualTo(new[] { stale.Comment, "Meet at medbay" }));
            Assert.That(forwarded.ForwardedAuthor, Is.EqualTo(Relay.Directory[authorId].Contact.Name));
            Assert.That(conversation.TryChange(forwarderId,
                new PdaMessengerCommand(PdaMessengerAction.Edit, target, forwarded.Id, "Changed note"), 100), Is.False);
            Assert.That(conversation.Messages[1], Is.EqualTo(forwarded));
        });

        await WaitToPost();
        await Send(forwarder, new PdaMessengerCommand(PdaMessengerAction.Edit, target, commentId, "Updated meeting note"));
        await Server.WaitAssertion(() =>
        {
            Assert.That(Card(recipient).History[target].Messages.Select(post => post.Text),
                Is.EqualTo(new[] { "Updated meeting note", "Meet at medbay" }));
            Assert.That(Card(recipient).History[target].Messages[0].Forwarded, Is.False);
        });
    }

    [Test]
    public async Task DepartingOwnerLeavesTheOldNameAndHandsManagementToTheFirstRemainingMember()
    {
        await SetupRelay();
        var owner = await SpawnMessengerPda();
        var successor = await SpawnMessengerPda();
        var member = await SpawnMessengerPda();
        var newcomer = await SpawnMessengerPda();
        await RunTicks(30);

        const string ownerName = "Group founder";
        const string oldText = "Check the spare supplies";
        const string renamed = "Remaining crew";
        string ownerId = null!, successorId = null!, memberId = null!, newcomerId = null!, groupId = null!;
        await Server.WaitAssertion(() =>
        {
            ownerId = Card(owner).UserId!;
            successorId = Card(successor).UserId!;
            memberId = Card(member).UserId!;
            newcomerId = Card(newcomer).UserId!;
            var id = SEntMan.GetComponent<PdaComponent>(ToServer(owner)).ContainedId!.Value;
            Assert.That(SEntMan.System<SharedIdCardSystem>().TryChangeFullName(id, ownerName), Is.True);
        });

        await OpenMessenger(owner);
        await Server.WaitAssertion(() => Assert.That(Relay.Directory[ownerId].Contact.Name, Is.EqualTo(ownerName)));
        await Send(owner, new PdaMessengerCreateGroup("Supplies", [successorId, memberId]));
        await Server.WaitAssertion(() => groupId = Relay.Conversations.Values.Single(group => group.Title == "Supplies").Id);
        await WaitToPost();
        await Send(owner, new PdaMessengerSendMessage(groupId, oldText));
        var oldId = -1;
        await Server.WaitAssertion(() => oldId = Relay.Conversations[groupId].Messages.Single().Id);
        await Send(owner, new PdaMessengerCommand(PdaMessengerAction.Leave, groupId, 0));
        await CloseBui(PdaUiKey.Key, owner);
        await Server.WaitAssertion(() =>
        {
            var group = Card(member).History[groupId];
            Assert.That(group.Participants.Select(contact => contact.UserId), Is.EqualTo(new[] { successorId, memberId }));
            Assert.That(group.CreatorId, Is.EqualTo(successorId));
            Assert.That(group.Messages.Single().FormerSenderName, Is.EqualTo(ownerName));
            Assert.That(Card(owner).History.Keys, Does.Not.Contain(groupId));
            Assert.That(Card(newcomer).History.Keys, Does.Not.Contain(groupId));
        });

        await OpenMessenger(member);
        await Send(member, new PdaMessengerOpenConversation(groupId));
        await Send(member, new PdaMessengerEditGroup(groupId, "Unauthorized title", null));
        await Server.WaitAssertion(() => Assert.That(Relay.Conversations[groupId].Title, Is.EqualTo("Supplies")));
        await WaitToPost();
        await Send(member, new PdaMessengerSendMessage(groupId, "On it", ReplyToId: oldId));
        await Pair.RunUntilSynced();
        await Client.WaitAssertion(() =>
        {
            var fragment = GetControlFromChildren<PdaMessengerUiFragment>(_ => true, UiMan.WindowRoot);
            var original = Controls<ContainerButton>(fragment).Single(button => button.Name == "NanoMaxMessage-" + oldId);
            Assert.That(Controls<Label>(original).Any(label => label.Text == ownerName && label.VisibleInTree), Is.True);
            Assert.That(Controls<Button>(original).Any(button => button.Text == ownerName), Is.False);
            Assert.That(Controls<Label>(fragment).Any(label => label.Name == "NanoMaxQuoteAuthor" &&
                label.Text == ownerName && label.VisibleInTree), Is.True);
        });

        await WaitToPost();
        await Send(member, new PdaMessengerForwardMessage(Guid.NewGuid(), groupId, oldId, successorId, "", false, 0));
        var direct = PdaMessengerConversation.GetId(memberId, successorId);
        await Server.WaitAssertion(() =>
            Assert.That(Card(successor).History[direct].Messages.Single().ForwardedAuthor, Is.EqualTo(ownerName)));
        await CloseBui(PdaUiKey.Key, member);

        await OpenMessenger(successor);
        await Send(successor, new PdaMessengerEditGroup(groupId, renamed, PdaMessengerGroupIcon.Cargo));
        await WaitToPost();
        await Send(successor, new PdaMessengerAddGroupMembers(groupId, [newcomerId]));
        await Server.WaitAssertion(() =>
        {
            var group = Relay.Conversations[groupId];
            Assert.That(group.Title, Is.EqualTo(renamed));
            Assert.That(group.GroupIcon, Is.EqualTo(PdaMessengerGroupIcon.Cargo));
            Assert.That(group.Participants.Select(contact => contact.UserId),
                Is.EqualTo(new[] { successorId, memberId, newcomerId }));
            Assert.That(Card(newcomer).History[groupId].Messages.Single().GroupMembersAdded, Is.Not.Null);
            Assert.That(Card(newcomer).History[groupId].Messages.Any(post => post.FormerSenderName != null), Is.False);
        });
    }

    [Test]
    public async Task DeletingTheOnlyUnreadPostDoesNotMarkAnOldReadMessageUnread()
    {
        await SetupRelay();
        var sender = await SpawnMessengerPda();
        var reader = await SpawnMessengerPda();
        await RunTicks(30);

        string readerId = null!, direct = null!;
        await Server.WaitAssertion(() =>
        {
            readerId = Card(reader).UserId!;
            direct = PdaMessengerConversation.GetId(Card(sender).UserId!, readerId);
        });

        await OpenMessenger(sender);
        await Send(sender, new PdaMessengerSendMessage(readerId, "Old, already read"));
        await OpenMessenger(reader);
        await Send(reader, new PdaMessengerOpenConversation(direct));
        await Send(reader, new PdaMessengerOpenConversation(null));
        await WaitToPost();
        await Send(sender, new PdaMessengerSendMessage(readerId, "New, remove before opening"));

        var unreadId = -1;
        await Server.WaitAssertion(() =>
        {
            unreadId = Relay.Conversations[direct].Messages[^1].Id;
            Assert.That(Relay.Conversations[direct].Messages[0].IsRead, Is.True);
            Assert.That(Card(reader).Unread[direct], Is.EquivalentTo(new[] { unreadId }));
        });

        await WaitToPost();
        await Send(sender, new PdaMessengerCommand(PdaMessengerAction.Delete, direct, unreadId));
        await Server.WaitAssertion(() =>
        {
            Assert.That(Card(reader).History[direct].Messages.Single().Text, Is.EqualTo("Old, already read"));
            Assert.That(Card(reader).Unread.Keys, Does.Not.Contain(direct));
        });
        await Send(reader, new PdaMessengerOpenConversation(direct));
        await Server.WaitAssertion(() => Assert.That(Cartridge(reader).FirstUnreadMessageId, Is.Null));
    }
}
