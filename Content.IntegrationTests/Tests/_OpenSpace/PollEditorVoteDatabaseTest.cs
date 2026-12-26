#nullable enable
using System.Linq;
using System.Net;
using System.Reflection;
using Content.Server.Database;
using Content.Shared.CCVar;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Robust.Shared.Configuration;
using Robust.Shared.IoC;
using Robust.Shared.Log;
using Robust.Shared.Network;
using Robust.Shared.Serialization.Manager;
using Robust.UnitTesting;

namespace Content.IntegrationTests.Tests._OpenSpace;

public sealed class PollEditorVoteDatabaseTest : RobustUnitTest
{
    protected override Assembly[] GetContentAssemblies() => [typeof(CCVars).Assembly];

    [Test]
    public async Task VotesStayImmutableAfterCloseOrExpiry()
    {
        var dependencies = IoCManager.Instance!;
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<SqliteServerDbContext>().UseSqlite(connection).Options;
        var db = new ServerDbSqlite(() => options, inMemory: true, dependencies.Resolve<IConfigurationManager>(),
            synchronous: false, dependencies.Resolve<ILogManager>().GetSawmill("db.ops"),
            dependencies.Resolve<ISerializationManager>(), snapshot: false);
        try
        {
            var voter = new NetUserId(Guid.NewGuid());
            await db.UpdatePlayerRecord(voter, "Ballot voter", IPAddress.Loopback, null);
            foreach (var expired in new[] { false, true })
            {
                var poll = NewPoll();
                var id = await db.CreatePollAsync(poll);
                var first = poll.Options[0].Id;
                var second = poll.Options[1].Id;
                var third = poll.Options[2].Id;
                Assert.That(await db.AddPollVoteAsync(id, first, voter), Is.True);
                Assert.That(await db.AddPollVoteAsync(id, second, voter), Is.True);
                // The added lifecycle guard must not prevent ordinary active removal.
                Assert.That(await db.RemovePollVoteAsync(id, first, voter), Is.True);
                Assert.That(await db.AddPollVoteAsync(id, first, voter), Is.True);

                if (expired)
                {
                    // Give an already-voted poll a past deadline without using a sleep.
                    await using var context = new SqliteServerDbContext(options);
                    var stored = await context.Polls.SingleAsync(p => p.Id == id);
                    stored.EndTime = DateTime.UtcNow.AddMinutes(-1);
                    await context.SaveChangesAsync();
                }
                else
                {
                    Assert.That(await db.UpdatePollStatusAsync(id, false), Is.True);
                }

                var frozen = await db.GetPollResultsAsync(id);
                Assert.That(frozen, Is.EquivalentTo(new Dictionary<int, int> { [first] = 1, [second] = 1 }));
                var attempts = await Task.WhenAll(db.RemovePollVoteAsync(id, first, voter),
                    db.RemovePollVoteAsync(id, second, voter), db.AddPollVoteAsync(id, third, voter));
                Assert.That(attempts, Is.All.False, expired ? "expired" : "closed");
                Assert.That(await db.GetPollResultsAsync(id), Is.EquivalentTo(frozen),
                    "A final result must survive direct database mutation attempts.");
                Assert.That((await db.GetPlayerVotesAsync(id, voter)).Select(vote => vote.PollOptionId),
                    Is.EquivalentTo(new[] { first, second }));
            }
            Assert.That(await db.UpdatePollStatusAsync(int.MaxValue, false), Is.False);
        }
        finally
        {
            db.Shutdown();
        }
    }

    [Test]
    public async Task CompetingCloseAndVoteLeaveFinalResultsStable()
    {
        var dependencies = IoCManager.Instance!;
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<SqliteServerDbContext>().UseSqlite(connection).Options;
        var db = new ServerDbSqlite(() => options, inMemory: true, dependencies.Resolve<IConfigurationManager>(),
            synchronous: false, dependencies.Resolve<ILogManager>().GetSawmill("db.ops"),
            dependencies.Resolve<ISerializationManager>(), snapshot: false);
        try
        {
            var voter = new NetUserId(Guid.NewGuid());
            await db.UpdatePlayerRecord(voter, "Racing voter", IPAddress.Loopback, null);
            var poll = NewPoll();
            var id = await db.CreatePollAsync(poll);
            var first = poll.Options[0].Id;
            var second = poll.Options[1].Id;
            Assert.That(await db.AddPollVoteAsync(id, first, voter), Is.True);

            var close = db.UpdatePollStatusAsync(id, false);
            var remove = db.RemovePollVoteAsync(id, first, voter);
            var add = db.AddPollVoteAsync(id, second, voter);
            await Task.WhenAll(close, remove, add);
            Assert.That(await close, Is.True);
            var final = await db.GetPollResultsAsync(id);
            // Competing operations can linearize on either side of the close, but the
            // reported successes must agree with the stored result, never half a vote.
            Assert.That(final.GetValueOrDefault(first), Is.EqualTo(await remove ? 0 : 1));
            Assert.That(final.GetValueOrDefault(second), Is.EqualTo(await add ? 1 : 0));
            Assert.That((await db.GetPollAsync(id))!.Active, Is.False);
            Assert.That(await db.RemovePollVoteAsync(id, first, voter), Is.False);
            Assert.That(await db.RemovePollVoteAsync(id, second, voter), Is.False);
            Assert.That(await db.AddPollVoteAsync(id, poll.Options[2].Id, voter), Is.False);
            Assert.That(await db.GetPollResultsAsync(id), Is.EquivalentTo(final));
        }
        finally
        {
            db.Shutdown();
        }
    }

    private static Poll NewPoll() => new()
    {
        Title = "Vote lifecycle regression", Description = "Final results remain immutable",
        StartTime = DateTime.UtcNow.AddHours(-2), EndTime = DateTime.UtcNow.AddDays(1),
        CreatedAt = DateTime.UtcNow, Active = true, AllowMultipleChoices = true,
        Options =
        [
            new PollOption { OptionText = "First", DisplayOrder = 0 },
            new PollOption { OptionText = "Second", DisplayOrder = 1 },
            new PollOption { OptionText = "Third", DisplayOrder = 2 },
        ]
    };
}
