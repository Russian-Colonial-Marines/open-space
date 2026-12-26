using System.Linq;
using Content.Arcane.Client.PdaMessenger;
using Content.Arcane.Shared.PdaMessenger;
using Content.Shared.PDA;
using Content.Trauma.Common.CCVar;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Configuration;
using Robust.Shared.Localization;

namespace Content.IntegrationTests.Tests._Arcane;

public sealed partial class PdaMessengerTest
{
    [Test]
    public async Task MessageDayComesFromTheStationCalendarAndGroupsVisibleHistory()
    {
        await SetupRelay();
        var sender = await SpawnMessengerPda(held: true);
        var recipient = await SpawnMessengerPda();
        await RunTicks(30);

        var config = Server.ResolveDependency<IConfigurationManager>();
        var originalOffset = 0;
        var firstDay = default(DateTime);
        var secondDay = default(DateTime);
        string recipientId = null!, groupId = null!;
        await OpenMessenger(sender);
        await Server.WaitAssertion(() =>
        {
            originalOffset = config.GetCVar(TraumaCVars.YearOffset);
            recipientId = Card(recipient).UserId!;
            firstDay = SEntMan.GetComponent<PdaComponent>(ToServer(sender)).CurrentDate.Date;
            Assert.That(firstDay, Is.Not.EqualTo(default(DateTime)));
        });

        await Send(sender, new PdaMessengerCreateGroup("Daily history", [recipientId]));
        await Server.WaitAssertion(() => groupId = Relay.Conversations.Values.Single(group => group.Title == "Daily history").Id);
        const string legacy = "Historical note without a date";
        const string first = "First dated note";
        const string sameDay = "Another note on the first day";
        const string newDay = "Second calendar day";
        var firstId = -1;
        var secondId = -1;
        try
        {
            foreach (var text in new[] { legacy, first, sameDay })
            {
                await WaitToPost();
                await Send(sender, new PdaMessengerSendMessage(groupId, text));
            }

            await Pair.RunUntilSynced();
            await Server.WaitAssertion(() =>
            {
                var history = Relay.Conversations[groupId].Messages;
                Assert.That(history.Select(post => post.SentOn), Is.EqualTo(new[] { firstDay, firstDay, firstDay }));
                firstId = history[1].Id;

                // Simulate records persisted before SentOn existed, without sending an artificial date.
                ClearLegacyDate(history);
                ClearLegacyDate(Card(sender).History[groupId].Messages);
                ClearLegacyDate(Card(recipient).History[groupId].Messages);
            });

            // Change the server's station calendar deterministically, without waiting until real midnight.
            await CloseBui(PdaUiKey.Key, sender);
            await Server.WaitPost(() => config.SetCVar(TraumaCVars.YearOffset, originalOffset + 1));
            await OpenMessenger(sender);
            await Send(sender, new PdaMessengerOpenConversation(groupId));
            await Server.WaitAssertion(() =>
            {
                secondDay = SEntMan.GetComponent<PdaComponent>(ToServer(sender)).CurrentDate.Date;
                Assert.That(secondDay, Is.Not.EqualTo(firstDay));
            });
            await WaitToPost();
            await Send(sender, new PdaMessengerSendMessage(groupId, newDay));
            await Pair.RunUntilSynced();
            await Server.WaitAssertion(() =>
            {
                var delivered = Card(recipient).History[groupId].Messages;
                Assert.That(delivered.Select(post => post.SentOn),
                    Is.EqualTo(new DateTime?[] { null, firstDay, firstDay, secondDay }));
                secondId = delivered[^1].Id;
            });

            await Client.WaitAssertion(() =>
            {
                var culture = Client.ResolveDependency<ILocalizationManager>().DefaultCulture;
                Assert.That(Days().Select(day => day.Name),
                    Is.EqualTo(new[] { "NanoMaxMessageDay-" + firstId, "NanoMaxMessageDay-" + secondId }));
                Assert.That(Days().Select(day => day.Text), Is.EqualTo(new[] { DayText(firstDay), DayText(secondDay) }));
                string DayText(DateTime day) => Loc.GetString("pda-messenger-ui-message-day", ("date", day.ToString("d", culture)));
            });

            // Filtering the transcript must not leave the separator for a hidden day behind.
            await Client.WaitPost(() =>
                Controls<LineEdit>(Fragment()).Single(input => input.Name == "ChatSearchInput").SetText(newDay, invokeEvent: true));
            await Client.WaitAssertion(() => Assert.That(Days().Select(day => day.Name),
                Is.EqualTo(new[] { "NanoMaxMessageDay-" + secondId })));
        }
        finally
        {
            await Server.WaitPost(() => config.SetCVar(TraumaCVars.YearOffset, originalOffset));
        }

        PdaMessengerUiFragment Fragment() => GetControlFromChildren<PdaMessengerUiFragment>(_ => true, UiMan.WindowRoot);

        IEnumerable<Label> Days() => Controls<Label>(Fragment()).Where(label =>
            label.VisibleInTree && label.Name?.StartsWith("NanoMaxMessageDay-", StringComparison.Ordinal) == true);

        static void ClearLegacyDate(List<PdaMessengerMessage> history)
        {
            Assert.That(history[0].Text, Is.EqualTo(legacy));
            history[0] = history[0] with { SentOn = null };
        }
    }
}
