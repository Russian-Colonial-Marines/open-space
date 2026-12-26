#nullable enable
using System.Linq;
using System.Net;
using System.Threading;
using Content.Goobstation.Client.Polls.UI;
using Content.Goobstation.Shared.Polls;
using Content.IntegrationTests.Tests.Interaction;
using Content.OpenSpace.Shared.Polls;
using Content.Server.Administration.Managers;
using Content.Server.Database;
using Content.Server.Polls;
using Moq;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.IoC;
using Robust.Shared.Localization;
using Robust.Shared.Network;
using ClientPollManager = Content.Goobstation.Client.Polls.PollManager;
using ServerPollManager = Content.Goobstation.Server.Polls.PollManager;
using Editor = Content.OpenSpace.Server.Polls.PollEditorSystem;

namespace Content.IntegrationTests.Tests._OpenSpace;

public sealed class PollEditorPublicationRaceTest : InteractionTest
{
    public override PoolSettings PoolSettings => new()
    {
        Connected = true,
        DummyTicker = false,
        AdminLogsEnabled = true,
        Fresh = true,
        Dirty = true,
        Destructive = true,
    };

    private sealed class ControlledPublisher(ServerPollManager manager) : IGlobalPollPublisher
    {
        public Task<PollData?>? Publication { get; private set; }

        public Task PublishAsync(string title, string description, List<string> options, DateTime? endsAtUtc,
            bool allowMultiple, NetUserId creator, Action<int> onCommitted)
            => Publication = manager.CreatePoll(title, description, options, endsAtUtc, allowMultiple, creator, onCommitted);
    }

    [Test]
    public async Task ReceiptPrecedesReadBackAndCloseCannotBeUndoneByDelayedPublication()
    {
        var db = Server.ResolveDependency<IServerDbManager>();
        var session = ServerSession!;
        await db.UpdatePlayerRecordAsync(session.UserId, session.Name, IPAddress.Loopback, null);
        var title = $"Delayed poll {Guid.NewGuid():N}";
        var manager = new ServerPollManager();
        var publisher = new ControlledPublisher(manager);
        var readStarted = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRead = new TaskCompletionSource<Dictionary<int, int>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var proxy = new Mock<IServerDbManager>();
        proxy.Setup(store => store.CreatePollAsync(It.IsAny<Poll>()))
            .Returns((Poll poll) => db.CreatePollAsync(poll));
        proxy.Setup(store => store.GetPollResultsAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns((int id, CancellationToken _) =>
            {
                readStarted.TrySetResult(id);
                return releaseRead.Task;
            });
        proxy.Setup(store => store.UpdatePollStatusAsync(It.IsAny<int>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .Returns((int id, bool active, CancellationToken cancel) => db.UpdatePollStatusAsync(id, active, cancel));
        proxy.Setup(store => store.GetPollAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns((int id, CancellationToken cancel) => db.GetPollAsync(id, cancel));
        proxy.Setup(store => store.GetPollSeenCountAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns((int id, CancellationToken cancel) => db.GetPollSeenCountAsync(id, cancel));
        proxy.Setup(store => store.GetPlayerRecordByUserId(It.IsAny<NetUserId>(), It.IsAny<CancellationToken>()))
            .Returns((NetUserId id, CancellationToken cancel) => db.GetPlayerRecordByUserId(id, cancel));

        var client = Client.ResolveDependency<ClientPollManager>();
        var editor = SEntMan.System<Editor>();
        var committedId = 0;
        var wire = new List<string>();
        void Closed(int id)
        {
            if (id == committedId)
                wire.Add("closed");
        }
        void Updated(PollData poll)
        {
            if (poll.Title == title)
                wire.Add(poll.Active ? "active-update" : "closed-update");
        }
        await Client.WaitPost(() =>
        {
            client.OnPollClosed += Closed;
            client.OnPollUpdated += Updated;
        });
        try
        {
            Task<PollEditorResultEvent> receipt = null!;
            await Server.WaitPost(() =>
            {
                // A separate poll manager keeps the normal registered manager's database
                // and request handlers untouched. The test only delays this creation's read-back.
                var managerDeps = IDependencyCollection.CreateFrom(Server.InstanceDependencyCollection);
                managerDeps.RegisterInstance<IServerDbManager>(proxy.Object);
                managerDeps.BuildGraph();
                managerDeps.InjectDependencies(manager, oneOff: true);

                var editorDeps = IDependencyCollection.CreateFrom(SEntMan.EntitySysManager.DependencyCollection);
                editorDeps.RegisterInstance<IGlobalPollPublisher>(publisher);
                editorDeps.BuildGraph();
                editorDeps.InjectDependencies(editor, oneOff: true);
                Server.ResolveDependency<IAdminManager>().PromoteHost(session);
                var ticket = editor.TryOpen(session)!.Value;
                receipt = editor.SubmitAsync(session,
                    new PollEditorCreateEvent(ticket, title, "Description", ["One", "Two"], null, false));
            });
            await WaitFor(Task.WhenAll(receipt, readStarted.Task));
            var result = await receipt;
            Assert.That(result.ErrorKey, Is.Null);
            Assert.That(result.PollId, Is.Not.Null);
            committedId = result.PollId!.Value;
            Assert.That(await readStarted.Task, Is.EqualTo(committedId));
            Assert.That(publisher.Publication, Is.Not.Null);
            Assert.That(publisher.Publication!.IsCompleted, Is.False,
                "A durable success receipt must be available before delayed read-back or broadcast completes.");
            Assert.That((await db.GetPollAsync(committedId))!.Active, Is.True);

            Task close = null!;
            await Server.WaitPost(() => close = manager.ClosePoll(committedId));
            await WaitFor(close);
            await close;
            Assert.That((await db.GetPollAsync(committedId))!.Active, Is.False);
            await Pair.ReallyBeIdle(5);
            await Client.WaitAssertion(() => Assert.That(wire, Is.EqualTo(new[] { "closed" }),
                "The actual close notification must arrive before the blocked publication update."));

            releaseRead.TrySetResult(await db.GetPollResultsAsync(committedId));
            await WaitFor(publisher.Publication);
            Assert.That((await publisher.Publication)!.Active, Is.False);
            await Pair.ReallyBeIdle(5);
            await Client.WaitAssertion(() =>
            {
                Assert.That(wire, Is.EqualTo(new[] { "closed", "closed-update" }));
                Assert.That(client.ActivePolls[committedId].Active, Is.False,
                    "A post-close read-back must not resurrect Active in the real client cache.");
            });
        }
        finally
        {
            // Never strand a background operation in a failed assertion path.
            releaseRead.TrySetResult(new Dictionary<int, int>());
            if (publisher.Publication is { } pending)
                await WaitFor(pending);
            await Server.WaitPost(() => SEntMan.EntitySysManager.DependencyCollection.InjectDependencies(editor, oneOff: true));
            await Client.WaitPost(() =>
            {
                client.OnPollClosed -= Closed;
                client.OnPollUpdated -= Updated;
            });
        }
    }

    [Test]
    public async Task LiveClosedNotificationUpdatesVisibleSummaryWithoutRefreshing()
    {
        var manager = Server.ResolveDependency<ServerPollManager>();
        Task<PollData?> first = null!;
        Task<PollData?> second = null!;
        await Server.WaitPost(() =>
        {
            first = manager.CreatePoll($"Live close {Guid.NewGuid():N}", string.Empty, ["Yes", "No"], null, false);
            second = manager.CreatePoll($"Still active {Guid.NewGuid():N}", string.Empty, ["Yes", "No"], null, false);
        });
        await WaitFor(Task.WhenAll(first, second));
        var closingId = (await first)!.PollId;
        var otherId = (await second)!.PollId;
        var previousCulture = Client.CfgMan.GetCVar(Robust.Shared.CVars.LocCultureName);
        PollVotingWindow window = null!;
        var client = Client.ResolveDependency<ClientPollManager>();
        var closed = false;
        void OnClosed(int id) { if (id == closingId) closed = true; }
        await Client.WaitPost(() =>
        {
            client.OnPollClosed += OnClosed;
            window = new PollVotingWindow();
            window.OpenCentered();
        });
        try
        {
            var status = window.FindControl<RichTextLabel>("StatusLabel");
            var list = window.FindControl<BoxContainer>("PollsList");
            for (var i = 0; i < 100; i++)
            {
                await Pair.ReallyBeIdle(2);
                var loaded = false;
                await Client.WaitPost(() => loaded = list.Children.OfType<PollControl>().Any(card => card.PollId == closingId)
                    && list.Children.OfType<PollControl>().Any(card => card.PollId == otherId));
                if (loaded)
                    break;
            }
            var active = 0;
            var inactive = 0;
            await Client.WaitAssertion(() =>
            {
                var cards = list.Children.OfType<PollControl>().ToArray();
                Assert.That(cards.Select(card => card.PollId), Does.Contain(closingId));
                Assert.That(cards.Select(card => card.PollId), Does.Contain(otherId));
                active = cards.Count(card => client.ActivePolls[card.PollId].Active);
                inactive = cards.Length - active;
                Assert.That(active, Is.GreaterThanOrEqualTo(2));
                Assert.That(status.GetMessage(), Is.EqualTo(Loc.GetString("os-community-poll-counts", ("active", active), ("closed", inactive))));
            });
            Task close = null!;
            await Server.WaitPost(() => close = manager.ClosePoll(closingId));
            await WaitFor(close);
            await close;
            for (var i = 0; i < 100 && !closed; i++)
                await Pair.ReallyBeIdle(2);
            await Pair.ReallyBeIdle(5);
            await Client.WaitAssertion(() =>
            {
                Assert.That(closed, Is.True, "A real MsgPollClosed must drive the change, no explicit refresh.");
                Assert.That(client.ActivePolls[closingId].Active, Is.False);
                Assert.That(client.ActivePolls[otherId].Active, Is.True);
                Assert.That(status.GetMessage(), Is.EqualTo(Loc.GetString("os-community-poll-counts", ("active", active - 1), ("closed", inactive + 1))));
            });
            await Client.WaitAssertion(() =>
            {
                Client.CfgMan.SetCVar(Robust.Shared.CVars.LocCultureName, previousCulture == "ru-RU" ? "en-US" : "ru-RU");
                Assert.That(status.GetMessage(), Is.EqualTo(Loc.GetString("os-community-poll-counts", ("active", active - 1), ("closed", inactive + 1))));
            });
        }
        finally
        {
            await Client.WaitPost(() =>
            {
                Client.CfgMan.SetCVar(Robust.Shared.CVars.LocCultureName, previousCulture);
                client.OnPollClosed -= OnClosed;
                window.Close();
                window.Dispose();
            });
        }
    }

    private async Task WaitFor(Task task)
    {
        for (var i = 0; i < 100 && !task.IsCompleted; i++)
            await Pair.ReallyBeIdle(2);
        Assert.That(task.IsCompleted, Is.True, "Timed out waiting for poll operation.");
    }
}
