#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Content.Arcane.Client.PdaMessenger;
using Content.Arcane.Shared.PdaMessenger;
using Content.Shared.Access.Systems;
using Content.Shared.PDA;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._Arcane;

public sealed partial class PdaMessengerTest
{
    private const string TypingAuthorName = "Typing Author";
    private const string TypingViewerName = "Typing Viewer";

    [Test]
    public async Task TypingRoutesOnlyToOpenMatchingPdaAndClearsOnSwitchAndExpiry()
    {
        var pair = await SetupTypingPair();
        var outsider = await SpawnMessengerPda();
        await OpenMessenger(outsider);
        var receipts = await CaptureTyping();
        try
        {
            await Send(pair.Sender, new PdaMessengerTypingRequest(pair.Conversation, pair.RecipientId, true));
            await AdvanceTypingTime(0.35);
            await Client.WaitAssertion(() =>
            {
                var pulse = receipts.Messages.Single(message => message.Name != null);
                Assert.That(pulse.Entity, Is.EqualTo(pair.Recipient));
                Assert.That(pulse.Viewer, Is.EqualTo(pair.RecipientId));
                Assert.That(pulse.Author, Is.EqualTo(pair.SenderId));
                Assert.That(pulse.Conversation, Is.EqualTo(pair.Conversation));
                Assert.That(pulse.Name, Is.EqualTo(TypingAuthorName));
                var label = ViewerTypingLabel();
                Assert.That(label.VisibleInTree, Is.True);
                Assert.That(ViewerSubtitleLabel().VisibleInTree, Is.False);
                Assert.That(label.Text, Is.EqualTo(Loc.GetString("pda-messenger-ui-typing-one", ("name", TypingAuthorName))));
                receipts.Messages.Clear();
            });

            await Send(pair.Sender, new PdaMessengerOpenConversation(null));
            await AdvanceTypingTime(0.35);
            await AssertTypingCleared(receipts, pair);

            await AdvanceTypingTime(1.05);
            await Send(pair.Sender, new PdaMessengerOpenConversation(pair.Conversation));
            await Send(pair.Sender, new PdaMessengerTypingRequest(pair.Conversation, pair.RecipientId, true));
            await AdvanceTypingTime(0.35);
            await Client.WaitAssertion(() =>
            {
                Assert.That(receipts.Messages.Single(item => item.Name != null).Entity, Is.EqualTo(pair.Recipient));
                Assert.That(ViewerTypingLabel().VisibleInTree, Is.True);
                receipts.Messages.Clear();
            });

            // Use simulation ticks rather than the wall clock or a delayed task.
            await AdvanceTypingTime(3.2);
            await AssertTypingCleared(receipts, pair);
            await Server.WaitAssertion(() => Assert.That(Relay.Conversations[pair.Conversation].Messages, Has.Count.EqualTo(1),
                "Only the ordinary setup message belongs to chat history."));
        }
        finally
        {
            await Client.WaitPost(receipts.EndCapture);
        }
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task TypingDoesNotReachAnAbsentViewerOrEitherDirectionOfDirectBlock(bool viewerBlocks)
    {
        var pair = await SetupTypingPair();
        var receipts = await CaptureTyping();
        try
        {
            await Send(pair.Recipient, new PdaMessengerOpenConversation(null));
            await Send(pair.Sender, new PdaMessengerTypingRequest(pair.Conversation, pair.RecipientId, true));
            await AdvanceTypingTime(0.35);
            await Client.WaitAssertion(() => Assert.That(receipts.Messages, Is.Empty));

            if (viewerBlocks)
                await Send(pair.Recipient, new PdaMessengerSetBlocked(pair.SenderId, true));
            else
                await Send(pair.Sender, new PdaMessengerSetBlocked(pair.RecipientId, true));
            await Send(pair.Recipient, new PdaMessengerOpenConversation(pair.Conversation));
            await AdvanceTypingTime(1.05);
            await Server.WaitAssertion(() =>
            {
                Assert.That(Cartridge(pair.Recipient).OpenConversation, Is.EqualTo(pair.Conversation));
                Assert.That(Cartridge(pair.Sender).OpenConversation, Is.EqualTo(pair.Conversation));
                Assert.That(Card(viewerBlocks ? pair.Recipient : pair.Sender).BlockedUserIds,
                    Does.Contain(viewerBlocks ? pair.SenderId : pair.RecipientId));
            });
            await Send(pair.Sender, new PdaMessengerTypingRequest(pair.Conversation, pair.RecipientId, true));
            await AdvanceTypingTime(0.35);
            // Inspect the delivered BUI events, not just the client label's block-list rendering.
            await Client.WaitAssertion(() =>
            {
                Assert.That(receipts.Messages, Is.Empty);
                Assert.That(ViewerTypingLabel().Visible, Is.False);
            });
        }
        finally
        {
            await Client.WaitPost(receipts.EndCapture);
        }
    }

    private async Task<(NetEntity Sender, NetEntity Recipient, string SenderId, string RecipientId, string Conversation)> SetupTypingPair(bool withHistory = true)
    {
        await SetupRelay("TelecomServerFilledCommon");
        var sender = await SpawnMessengerPda();
        var recipient = await SpawnMessengerPda(held: true);
        string senderId = null!, recipientId = null!, conversation = null!;
        await Server.WaitAssertion(() =>
        {
            var names = SEntMan.System<SharedIdCardSystem>();
            names.TryChangeFullName(SEntMan.GetComponent<PdaComponent>(ToServer(sender)).ContainedId!.Value, TypingAuthorName);
            names.TryChangeFullName(SEntMan.GetComponent<PdaComponent>(ToServer(recipient)).ContainedId!.Value, TypingViewerName);
            senderId = Card(sender).UserId!;
            recipientId = Card(recipient).UserId!;
            conversation = PdaMessengerConversation.GetId(senderId, recipientId);
        });
        await RunTicks(30);
        await OpenMessenger(sender);
        if (withHistory)
            await Send(sender, new PdaMessengerSendMessage(recipientId, "typing-test-setup"));
        await OpenMessenger(recipient);
        await Send(sender, new PdaMessengerOpenConversation(conversation));
        await Send(recipient, new PdaMessengerOpenConversation(conversation));
        await Pair.RunUntilSynced();
        await Server.WaitAssertion(() =>
        {
            Assert.That(Cartridge(sender).OpenConversation, Is.EqualTo(conversation));
            Assert.That(Cartridge(recipient).OpenConversation, Is.EqualTo(conversation));
        });
        await Client.WaitAssertion(() => Assert.That(ViewerTypingLabel().Visible, Is.False));
        return (sender, recipient, senderId, recipientId, conversation);
    }

    [Test]
    public async Task TypingBeforeTheFirstMessageDoesNotCreateHistory()
    {
        var pair = await SetupTypingPair(withHistory: false);
        var receipts = await CaptureTyping();
        try
        {
            await Client.WaitPost(() =>
            {
                var sender = Controls<PdaMessengerUiFragment>(UiMan.WindowRoot).Single(fragment =>
                    Controls<Label>(fragment).Any(label => label.Name == "StatusLabel" &&
                        label.Text?.Contains(TypingAuthorName, StringComparison.Ordinal) == true));
                var input = Controls<LineEdit>(sender).Single(line => line.Name == "MessageInput");
                input.GrabKeyboardFocus();
                input.SetText("Draft only", invokeEvent: true);
            });
            await AdvanceTypingTime(0.35);
            await Client.WaitAssertion(() =>
            {
                Assert.That(receipts.Messages.Single(message => message.Name != null).Entity, Is.EqualTo(pair.Recipient));
                Assert.That(ViewerTypingLabel().VisibleInTree, Is.True);
                receipts.Messages.Clear();
            });
            await Send(pair.Sender, new PdaMessengerOpenConversation(null));
            await AdvanceTypingTime(0.35);
            await AssertTypingCleared(receipts, pair);
            await Server.WaitAssertion(() =>
            {
                Assert.That(Relay.Conversations.Keys, Does.Not.Contain(pair.Conversation));
                Assert.That(Card(pair.Sender).History, Is.Empty);
                Assert.That(Card(pair.Recipient).History, Is.Empty);
            });
        }
        finally
        {
            await Client.WaitPost(receipts.EndCapture);
        }
    }

    private Label ViewerTypingLabel()
    {
        var viewer = Controls<PdaMessengerUiFragment>(UiMan.WindowRoot)
            .Single(fragment => Controls<Label>(fragment).Any(label => label.Name == "StatusLabel" &&
                label.Text?.Contains(TypingViewerName, StringComparison.Ordinal) == true));
        return Controls<Label>(viewer).Single(label => label.Name == "TypingStatusLabel");
    }

    private Label ViewerSubtitleLabel() =>
        ViewerTypingLabel().Parent!.Children.OfType<Label>().Single(label => label.Name == "ChatJobLabel");

    private async Task<PdaMessengerTypingReceiptSystem> CaptureTyping()
    {
        PdaMessengerTypingReceiptSystem receipts = null!;
        await Client.WaitPost(() =>
        {
            receipts = CEntMan.System<PdaMessengerTypingReceiptSystem>();
            receipts.BeginCapture();
        });
        return receipts;
    }

    private async Task AdvanceTypingTime(double seconds)
    {
        await RunTicks((int) Math.Ceiling(seconds / Server.Timing.TickPeriod.TotalSeconds));
        await Pair.RunUntilSynced();
    }

    private async Task AssertTypingCleared(PdaMessengerTypingReceiptSystem receipts,
        (NetEntity Sender, NetEntity Recipient, string SenderId, string RecipientId, string Conversation) pair)
    {
        await Client.WaitAssertion(() =>
        {
            var clear = receipts.Messages.Single();
            Assert.That(clear.Entity, Is.EqualTo(pair.Recipient));
            Assert.That(clear.Viewer, Is.EqualTo(pair.RecipientId));
            Assert.That(clear.Name, Is.Null);
            Assert.That(ViewerTypingLabel().Visible, Is.False);
            Assert.That(ViewerSubtitleLabel().VisibleInTree, Is.True);
            receipts.Messages.Clear();
        });
    }
}

/// <summary>
/// Observes incoming messages after actual BUI transport even when the fragment filters them out.
/// </summary>
public sealed partial class PdaMessengerTypingReceiptSystem : EntitySystem
{
    private bool _capture;
    public List<PdaMessengerTypingUiMessage> Messages { get; } = new();

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PdaMessengerTypingUiMessage>(OnTypingMessage);
    }

    public void BeginCapture()
    {
        Messages.Clear();
        _capture = true;
    }

    public void EndCapture()
    {
        _capture = false;
        Messages.Clear();
    }

    private void OnTypingMessage(PdaMessengerTypingUiMessage message)
    {
        if (_capture)
            Messages.Add(message);
    }
}
