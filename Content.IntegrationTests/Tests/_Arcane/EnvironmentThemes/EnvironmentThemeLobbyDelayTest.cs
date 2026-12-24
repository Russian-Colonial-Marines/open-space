#nullable enable
using Content.Arcane.Server.EnvironmentThemes;

namespace Content.IntegrationTests.Tests._Arcane.EnvironmentThemes;

[TestFixture]
public sealed class EnvironmentThemeLobbyDelayTest
{
    [Test]
    public void RejectedDelayRequestsConsumeNoBudgetAndPositiveRequestsCannotExceedIt()
    {
        var used = TimeSpan.Zero;
        var limit = TimeSpan.FromSeconds(60);
        var requested = TimeSpan.Zero;
        used += EnvironmentThemeVoteSystem.RequestLobbyDelay(TimeSpan.FromSeconds(100), limit - used, delta =>
        {
            requested = delta;
            return false;
        });
        Assert.That(requested, Is.EqualTo(limit));
        Assert.That(used, Is.EqualTo(TimeSpan.Zero));
        used += EnvironmentThemeVoteSystem.RequestLobbyDelay(TimeSpan.FromSeconds(100), limit - used, _ => true);
        Assert.That(used, Is.EqualTo(limit));
        used += EnvironmentThemeVoteSystem.RequestLobbyDelay(TimeSpan.FromSeconds(100), limit - used, _ => throw new AssertionException("Exhausted budget must not reach DelayStart."));
        Assert.That(used, Is.EqualTo(limit));
    }
}
