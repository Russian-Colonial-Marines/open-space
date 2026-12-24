using Content.Server.GameTicking;
using Content.Server.StationEvents;

namespace Content.IntegrationTests.Tests._Arcane;

public sealed class StationEventRecurrenceTest : GameTest
{
    [TestPrototypes]
    private const string TestEvent = """
        - type: entity
          parent: BaseGameRule
          id: TestArcaneStationEventHistory
          name: station event with a display name
          components:
          - type: StationEvent
            minimumPlayers: 10000
            earliestStart: 0
            reoccurrenceDelay: 10
            maxOccurrences: 2
            weight: 0
        """;

    public override PoolSettings PoolSettings => new() { InLobby = true, DummyTicker = false, Dirty = true };

    [Test]
    public async Task CooldownAndCapSurviveRuleDeletion()
    {
        await Server.WaitAssertion(() =>
        {
            var ticker = Server.System<ServerGameTicker>();
            var events = Server.System<EventManagerSystem>();
            EntProtoId eventId = "TestArcaneStationEventHistory";
            EntProtoId[] candidates = [eventId];
            var start = ticker.GetRoundTime();
            bool Eligible(int minutes) => events.TryBuildLimitedEvents(candidates, out _,
                currentTime: start + TimeSpan.FromMinutes(minutes), playerCount: 10000);

            Assert.That(Eligible(0), Is.True);
            var cancelled = ticker.AddGameRule(eventId)!.Value;
            Assert.That(Eligible(0), Is.False, "A waiting event must not be added twice.");
            Assert.That(ticker.EndGameRule(cancelled.AsNullable()), Is.True);
            SEntMan.DeleteEntity(cancelled);
            Assert.That(Eligible(0), Is.True, "Cancelling before the start must not consume an occurrence.");

            Assert.That(ticker.StartGameRule(eventId, out var first), Is.True);
            Assert.That(Eligible(10), Is.False, "An active event cannot stack with itself.");
            SEntMan.DeleteEntity(first!.Value);
            Assert.That(Eligible(9), Is.False);
            Assert.That(Eligible(10), Is.True);

            Assert.That(ticker.StartGameRule(eventId, out var second), Is.True);
            Assert.That(ticker.EndGameRule(second!.Value.AsNullable()), Is.True);
            SEntMan.DeleteEntity(second.Value);
            Assert.That(Eligible(30), Is.False, "Deleting both completed rules must not restore the round limit.");
        });
    }
}
