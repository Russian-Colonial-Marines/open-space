#nullable enable
using System.Linq;
using System.Net;
using Content.Client.Administration.UI;
using Content.Client.Administration.UI.CustomControls;
using Content.Client.UserInterface.Systems.Admin;
using Content.IntegrationTests.Tests.Interaction;
using Content.OpenSpace.Client.Polls;
using Content.OpenSpace.Shared.Polls;
using Content.Server.Administration.Logs;
using Content.Server.Administration.Managers;
using Content.Server.Database;
using Content.Server.GameTicking;
using Content.Shared.Database;
using Robust.Client.Console;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Input;
using Robust.Shared.Map;
using Robust.UnitTesting;
using Editor = Content.OpenSpace.Server.Polls.PollEditorSystem;

namespace Content.IntegrationTests.Tests._OpenSpace;

public sealed class PollEditorTest : InteractionTest
{
    // Tests write persistent polls and change the session's admin status.
    public override PoolSettings PoolSettings => new()
    {
        Connected = true,
        DummyTicker = false,
        AdminLogsEnabled = true,
        Fresh = true,
        Dirty = true,
        Destructive = true,
    };

    [Test]
    public async Task RechecksPermissionAndPublishesOnlyOncePerTicket()
    {
        var db = Server.ResolveDependency<IServerDbManager>();
        var admins = Server.ResolveDependency<IAdminManager>();
        var session = ServerSession!;
        var title = $"Editor {Guid.NewGuid():N}";
        await db.UpdatePlayerRecordAsync(session.UserId, session.Name, IPAddress.Loopback, null);
        await Server.WaitPost(() => admins.PromoteHost(session));
        await Pair.ReallyBeIdle(5);

        var token = Guid.Empty;
        await Server.WaitAssertion(() =>
        {
            var editor = SEntMan.System<Editor>();
            var opened = editor.TryOpen(session);
            Assert.That(opened, Is.Not.Null);
            token = opened!.Value;
            Assert.That(editor.TryOpen(session), Is.EqualTo(token));
            admins.DeAdmin(session);
            Assert.That(editor.TryOpen(session), Is.Null);
        });

        var req = new PollEditorCreateEvent(token, title, "Description", ["Second", "First"], null, true);
        Task<PollEditorResultEvent> Submit(PollEditorCreateEvent message) => SEntMan.System<Editor>().SubmitAsync(session, message);
        Task<PollEditorResultEvent> submit = null!;
        await Server.WaitPost(() => { submit = Submit(req); });
        var denied = await submit;
        Assert.That(denied.ErrorKey, Is.EqualTo("os-poll-editor-error-permission"));
        Assert.That((await db.GetAllPollsAsync()).Any(p => p.Title == title), Is.False);
        await Server.WaitPost(() => admins.ReAdmin(session));

        await Server.WaitPost(() =>
        {
            submit = Submit(new PollEditorCreateEvent(token, title, "Description", ["Same", " same "], null, true));
        });
        Assert.That((await submit).ErrorKey, Is.EqualTo("os-poll-editor-error-duplicate"));
        Task<PollEditorResultEvent> retry = null!;
        await Server.WaitPost(() =>
        {
            submit = Submit(req);
            retry = Submit(req);
        });
        var completed = Task.WhenAll(submit, retry);
        for (var i = 0; i < 100 && !completed.IsCompleted; i++)
            await Pair.ReallyBeIdle(2);
        Assert.That(completed.IsCompleted, Is.True, "Timed out waiting for poll publication.");
        var replies = await completed;
        Assert.That(replies.All(r => r.ErrorKey == null && r.PollId == replies[0].PollId), Is.True);
        Assert.That(replies[0].PollId, Is.Not.Null);

        var poll = (await db.GetAllPollsAsync()).Single(p => p.Title == title);
        Assert.Multiple(() =>
        {
            Assert.That(poll.Id, Is.EqualTo(replies[0].PollId));
            Assert.That(poll.CreatedById, Is.EqualTo(session.UserId.UserId));
            Assert.That(poll.Description, Is.EqualTo(req.Description));
            Assert.That(poll.AllowMultipleChoices, Is.True);
            Assert.That(poll.EndTime, Is.Null);
            Assert.That(poll.Options.OrderBy(o => o.DisplayOrder).Select(o => o.OptionText), Is.EqualTo(req.Options));
        });

        var logs = Server.ResolveDependency<IAdminLogManager>();
        var filter = new LogFilter
        {
            Round = SEntMan.System<ServerGameTicker>().RoundId,
            Types = [LogType.Vote],
            IncludeNonPlayers = true,
            Search = $"created poll #{poll.Id} via the editor",
        };
        await PoolManager.WaitUntil(Server, async () => (await logs.All(filter)).Count == 1);
    }

    [Test]
    public async Task OpenPreviewAndPublishFromTheEditor()
    {
        var session = ServerSession!;
        var db = Server.ResolveDependency<IServerDbManager>();
        var ui = Client.ResolveDependency<IUserInterfaceManager>();
        var title = $"UI {Guid.NewGuid():N}";
        await db.UpdatePlayerRecordAsync(session.UserId, session.Name, IPAddress.Loopback, null);
        await Server.WaitPost(() => Server.ResolveDependency<IAdminManager>().PromoteHost(session));
        await Pair.ReallyBeIdle(5);

        async Task Open()
        {
            await Client.WaitPost(() => Client.ResolveDependency<IClientConsoleHost>().RemoteExecuteCommand(null, "poll_editor"));
            await Pair.ReallyBeIdle(5);
        }

        CommandButton action = null!;
        await Client.WaitAssertion(() =>
        {
            // Toggle is the actual OpenAdminMenu key binding callback (F7 by default).
            ui.GetUIController<AdminUIController>().Toggle();
            var menu = ui.GetFirstWindow<AdminMenuWindow>();
            action = Descendants(menu).OfType<CommandButton>().Single(button => button.Command == "poll_editor");
            Assert.That(action.Visible, Is.True);
        });
        await ClickControl(action);
        await Pair.ReallyBeIdle(5);
        var window = ui.GetFirstWindow<PollEditorWindow>();
        await Open();
        await Client.WaitAssertion(() =>
        {
            Assert.That(ui.GetFirstWindow<PollEditorWindow>(), Is.SameAs(window));
            var rows = window.FindControl<BoxContainer>("OptionsList");
            Assert.That(rows.ChildCount, Is.EqualTo(2));
            window.FindControl<LineEdit>("QuestionInput").SetText(title, true);
            window.FindControl<TextEdit>("DescriptionInput").TextRope = new Rope.Leaf("First line\nSecond line");
            rows.GetChild(0).Children.OfType<LineEdit>().Single().SetText("A", true);
            rows.GetChild(1).Children.OfType<LineEdit>().Single().SetText("B", true);
        });
        await ClickControl(window.FindControl<Button>("AddOption"));
        await Client.WaitAssertion(() =>
        {
            var rows = window.FindControl<BoxContainer>("OptionsList");
            Assert.That(rows.ChildCount, Is.EqualTo(3));
            rows.GetChild(2).Children.OfType<LineEdit>().Single().SetText("C", true);
        });

        var list = window.FindControl<BoxContainer>("OptionsList");
        const int drag = 0, remove = 1;
        Button RowButton(int row, int action) => list.GetChild(row).Children.OfType<BoxContainer>().Single().Children.OfType<Button>().ElementAt(action);
        var handle = RowButton(2, drag);
        var target = list.GetChild(1);
        var start = new ScreenCoordinates(handle.GlobalPixelPosition + handle.PixelSize / 2, handle.Window?.Id ?? default);
        var end = new ScreenCoordinates(new Vector2(start.Position.X, target.GlobalPixelPosition.Y + 2), handle.Window?.Id ?? default);
        GUIBoundKeyEventArgs Pointer(BoundKeyState state, ScreenCoordinates point) =>
            new(EngineKeyFunctions.UIClick, state, point, default,
                point.Position / handle.UIScale - handle.GlobalPosition,
                point.Position - handle.GlobalPixelPosition);
        await Client.DoGuiEvent(handle, Pointer(BoundKeyState.Down, start));
        await RunTicks(1);
        await Client.DoGuiEvent(handle, Pointer(BoundKeyState.Up, end));
        await RunTicks(1);
        await Client.WaitAssertion(() =>
        {
            Assert.That(list.Children.Select(row => row.Children.OfType<LineEdit>().Single().Text), Is.EqualTo(new[] { "A", "C", "B" }));
            Assert.That(RowButton(1, drag), Is.SameAs(handle), "The dragged native handle and its text input must survive the move.");
        });
        await ClickControl(RowButton(0, remove));
        await Client.WaitAssertion(() =>
        {
            Assert.That(list.ChildCount, Is.EqualTo(2));
            Assert.That(RowButton(0, drag).Disabled, Is.False);
            Assert.That(RowButton(0, remove).Disabled, Is.True);
        });

        await ClickControl(window.FindControl<Button>("ShowPreview"));
        await Client.WaitAssertion(() =>
        {
            Assert.That(window.FindControl<PanelContainer>("PreviewPanel").Visible, Is.True);
            Assert.That(window.FindControl<PanelContainer>("FormPanel").Visible, Is.False);
        });
        Assert.That((await db.GetAllPollsAsync()).Any(p => p.Title == title), Is.False,
            "Preview must not persist a poll.");

        await ClickControl(window.FindControl<Button>("CreatePoll"));
        for (var i = 0; i < 100 && window.IsOpen; i++)
            await Pair.ReallyBeIdle(2);
        await Client.WaitAssertion(() => Assert.That(window.IsOpen, Is.False));
        var poll = (await db.GetAllPollsAsync()).Single(p => p.Title == title);
        Assert.That(poll.Options.OrderBy(o => o.DisplayOrder).Select(o => o.OptionText), Is.EqualTo(new[] { "C", "B" }));
        Assert.That(poll.Description, Is.EqualTo("First line\nSecond line"));
        Assert.That(poll.AllowMultipleChoices, Is.False);
    }

    [Test]
    public async Task OriginalCreatePollCommandStillPublishes()
    {
        var session = ServerSession!;
        var db = Server.ResolveDependency<IServerDbManager>();
        await db.UpdatePlayerRecordAsync(session.UserId, session.Name, IPAddress.Loopback, null);
        await Server.WaitPost(() => Server.ResolveDependency<IAdminManager>().PromoteHost(session));
        await Pair.ReallyBeIdle(5);
        var title = $"LegacyEditorRegression-{Guid.NewGuid():N}";
        await Client.WaitPost(() => Client.ResolveDependency<IClientConsoleHost>()
            .RemoteExecuteCommand(null, $"createpoll {title} Description 0 false Yes No"));

        for (var i = 0; i < 100; i++)
        {
            await Pair.ReallyBeIdle(2);
            var poll = (await db.GetAllPollsAsync()).SingleOrDefault(p => p.Title == title);
            if (poll == null)
                continue;

            Assert.That(poll.EndTime, Is.Null);
            Assert.That(poll.AllowMultipleChoices, Is.False);
            Assert.That(poll.Options.OrderBy(o => o.DisplayOrder).Select(o => o.OptionText), Is.EqualTo(new[] { "Yes", "No" }));
            return;
        }

        Assert.Fail("Timed out waiting for the original createpoll command to publish.");
    }

    private static IEnumerable<Control> Descendants(Control control)
    {
        foreach (var child in control.Children)
        {
            yield return child;
            foreach (var descendant in Descendants(child))
                yield return descendant;
        }
    }
}
