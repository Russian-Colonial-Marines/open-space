#nullable enable
using System.Linq;
using System.Net;
using System.Globalization;
using System.Text.RegularExpressions;
using Content.Goobstation.Client.Polls.UI;
using Content.Goobstation.Shared.Polls;
using Content.Client.Administration.Managers;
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
using Content.Server.Polls;
using Content.Shared.Administration;
using Content.Shared.CCVar;
using Content.Shared.Database;
using Moq;
using Robust.Server.Console;
using Robust.Client.Console;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Input;
using Robust.Shared.Localization;
using Robust.Shared.Map;
using Robust.Shared.Player;
using Robust.UnitTesting;
using ClientPollManager = Content.Goobstation.Client.Polls.PollManager;
using ServerPollManager = Content.Goobstation.Server.Polls.PollManager;
using Editor = Content.OpenSpace.Server.Polls.PollEditorSystem;

namespace Content.IntegrationTests.Tests._OpenSpace;

public sealed class PollEditorTest : InteractionTest
{
    private static readonly Regex PreviewDeadlinePattern = new(@"\d{4}-\d{2}-\d{2} \d{2}:\d{2} UTC", RegexOptions.CultureInvariant);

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
        await Server.WaitAssertion(() =>
        {
            var editor = SEntMan.System<Editor>();
            Assert.That(editor.Acknowledge(session, token), Is.False, "Cannot acknowledge an unused ticket.");
            submit = Submit(req);
            // Replaying the same content over the network creates a new event and array.
            retry = Submit(new PollEditorCreateEvent(token, " " + title, "Description ", ["Second ", " First"], null, true, req.AttemptId));
            Assert.That(editor.TryOpen(session), Is.Null, "Reopen must recover the publication, not authorize another insert.");
        });
        var completed = Task.WhenAll(submit, retry);
        for (var i = 0; i < 100 && !completed.IsCompleted; i++)
            await Pair.ReallyBeIdle(2);
        Assert.That(completed.IsCompleted, Is.True, "Timed out waiting for poll publication.");
        var replies = await completed;
        Assert.That(replies.All(r => r.ErrorKey == null && r.PollId == replies[0].PollId), Is.True);
        Assert.That(replies[0].PollId, Is.Not.Null);

        // A result is a receipt for the exact submitted ballot, not just for the ticket.
        var otherTitle = title + " (changed)";
        var changed = new PollEditorCreateEvent[]
        {
            new(token, otherTitle, req.Description, req.Options, null, true, req.AttemptId),
            new(token, title, "Different", req.Options, null, true, req.AttemptId),
            new(token, title, req.Description, ["First", "Second"], null, true, req.AttemptId),
            new(token, title, req.Description, req.Options, DateTime.UtcNow.AddDays(1), true, req.AttemptId),
            new(token, title, req.Description, req.Options, null, false, req.AttemptId),
            new(token, title, req.Description, req.Options, null, true), // Different attempt, same content.
        };
        foreach (var draft in changed)
        {
            await Server.WaitPost(() => { submit = Submit(draft); });
            var rejected = await submit;
            Assert.That(rejected.ErrorKey, Is.EqualTo("os-poll-editor-error-request"));
            Assert.That(rejected.AttemptId, Is.EqualTo(draft.AttemptId));
            Assert.That(rejected.PollId, Is.Null, "A different ballot must never receive the first ballot's success.");
        }

        await Server.WaitAssertion(() =>
        {
            var editor = SEntMan.System<Editor>();
            Assert.That(editor.Acknowledge(session, Guid.NewGuid()), Is.False);
            Assert.That(editor.TryOpen(session), Is.Null, "An unacknowledged result still owns the slot after DB completion.");
            retry = Submit(req);
        });
        Assert.That((await retry).PollId, Is.EqualTo(replies[0].PollId));
        await Server.WaitAssertion(() =>
        {
            var editor = SEntMan.System<Editor>();
            var other = new Mock<ICommonSession>();
            other.SetupGet(candidate => candidate.UserId).Returns(new NetUserId(Guid.NewGuid()));
            Assert.That(editor.Acknowledge(other.Object, token), Is.False, "Another account cannot consume this receipt.");

            admins.DeAdmin(session);
            Assert.That(editor.TryOpen(session), Is.Null);
            Assert.That(editor.Acknowledge(session, Guid.NewGuid()), Is.False);
            Assert.That(editor.Acknowledge(session, token), Is.True,
                "A matching completed receipt can be acknowledged by its owner after permission revocation.");
            Assert.That(editor.Acknowledge(session, token), Is.False);
            Assert.That(editor.TryOpen(session), Is.Null, "Acknowledging does not grant create permission.");
            submit = Submit(req);
        });
        Assert.That((await submit).ErrorKey, Is.EqualTo("os-poll-editor-error-permission"));
        await Server.WaitAssertion(() =>
        {
            admins.ReAdmin(session);
            var editor = SEntMan.System<Editor>();
            var fresh = editor.TryOpen(session);
            Assert.That(fresh, Is.Not.Null, "The first open after regrant must issue a new ticket, not replay the receipt.");
            Assert.That(fresh, Is.Not.EqualTo(token));
            submit = Submit(req);
        });
        Assert.That((await submit).ErrorKey, Is.EqualTo("os-poll-editor-error-request"));

        var polls = await db.GetAllPollsAsync();
        Assert.That(polls.Any(p => p.Title == otherTitle), Is.False);
        var poll = polls.Single(p => p.Title == title);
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

    [TestCase("ru-RU")]
    [TestCase("en-US")]
    [EnsureCVar(Side.Server, typeof(CCVars), nameof(CCVars.ConsoleLoginLocal), false)]
    public async Task OpenPreviewAndPublishFromTheEditor(string culture)
    {
        var cultureCVar = Robust.Shared.CVars.LocCultureName;
        var original = Client.CfgMan.GetCVar(cultureCVar);
        try
        {
            await Client.WaitAssertion(() =>
            {
                Client.CfgMan.SetCVar(cultureCVar, culture);
                Assert.That(Client.ResolveDependency<ILocalizationManager>().DefaultCulture?.Name, Is.EqualTo(culture));
            });
            await CheckEditorWorkflow();
        }
        finally
        {
            await Client.WaitPost(() => Client.CfgMan.SetCVar(cultureCVar, original));
        }
    }

    private async Task CheckEditorWorkflow()
    {
        var session = ServerSession!;
        var db = Server.ResolveDependency<IServerDbManager>();
        var ui = Client.ResolveDependency<IUserInterfaceManager>();
        var title = $"UI {Guid.NewGuid():N}";
        await db.UpdatePlayerRecordAsync(session.UserId, session.Name, IPAddress.Loopback, null);
        await SetPollPermissions(AdminFlags.Admin);
        var groups = Server.ResolveDependency<IConGroupController>();
        await Server.WaitAssertion(() =>
        {
            Assert.That(groups.CanCommand(session, "createpoll"), Is.False);
            Assert.That(groups.CanCommand(session, "poll_editor"), Is.False);
            Assert.That(SEntMan.System<Editor>().TryOpen(session), Is.Null);
        });
        await SetPollPermissions(AdminFlags.Admin | AdminFlags.GlobalPoll);

        async Task Open()
        {
            await Client.WaitPost(() => Client.ResolveDependency<IClientConsoleHost>().RemoteExecuteCommand(null, "poll_editor"));
            await Pair.ReallyBeIdle(5);
        }

        // OpenCentered() attaches a manually constructed editor to WindowRoot, not to
        // the separate registry behind GetFirstWindow<T>() / CreateWindow<T>().
        PollEditorWindow LiveEditor() => ui.WindowRoot.Children.OfType<PollEditorWindow>().Single();

        static void LayOut(Control target)
        {
            // Like ActionBarPortTest, make queued nested layout deterministic without a rendered frame.
            Control owner = target;
            while (true)
            {
                owner.InvalidateMeasure();
                owner.InvalidateArrange();
                if (owner is AdminMenuWindow or PollEditorWindow)
                    break;
                owner = owner.Parent ?? throw new InvalidOperationException("The control has no open window.");
            }
            owner.Measure(owner.SetSize);
            owner.Arrange(UIBox2.FromDimensions(owner.Position, owner.SetSize));
            Assert.That(target.VisibleInTree && target.PixelSize.X > 0 && target.PixelSize.Y > 0, Is.True,
                $"Expected a visible, laid-out {target.GetType().Name}.");
        }

        static void AssertJoinedActions(PollEditorWindow window, string leftAction)
        {
            var left = window.FindControl<Button>(leftAction);
            var create = window.FindControl<Button>("CreatePoll");
            var reset = window.FindControl<Button>("ResetForm");
            var initial = window.SetSize;
            foreach (var size in new[] { window.MinSize, initial })
            {
                window.SetSize = size;
                LayOut(left);
                Assert.That(window.Width, Is.EqualTo(size.X).Within(1), "Test the requested width, not an expanded window.");
                var right = window.GlobalPixelPosition.X + window.PixelWidth;
                var bottom = window.GlobalPixelPosition.Y + window.PixelHeight;
                foreach (var button in new[] { reset, left, create })
                {
                    Assert.That(button.VisibleInTree && button.PixelWidth > 0, Is.True);
                    Assert.That(button.GlobalPixelPosition.X, Is.GreaterThanOrEqualTo(window.GlobalPixelPosition.X));
                    Assert.That(button.GlobalPixelPosition.X + button.PixelWidth, Is.LessThanOrEqualTo(right));
                    Assert.That(button.GlobalPixelPosition.Y + button.PixelHeight, Is.LessThanOrEqualTo(bottom));
                    // Measure the button's actual translated caption without a width constraint.
                    button.Label.Measure(new(float.PositiveInfinity));
                    Assert.That(button.ClipText, Is.False);
                    Assert.That(button.Label.PixelWidth + 1, Is.GreaterThanOrEqualTo(button.Label.DesiredPixelSize.X),
                        $"The caption '{button.Label.Text}' is clipped at width {size.X}.");
                }
                Assert.That(reset.GlobalPixelPosition.X + reset.PixelWidth, Is.LessThanOrEqualTo(left.GlobalPixelPosition.X));
                Assert.That(Math.Abs(left.GlobalPixelPosition.X + left.PixelWidth - create.GlobalPixelPosition.X),
                    Is.LessThanOrEqualTo(1), "The two primary actions must meet at their inner edges.");
            }
        }

        async Task ClickLaidOut(Control target)
        {
            await Client.WaitAssertion(() => LayOut(target));
            await ClickControl(target);
        }

        var pressed = false;
        CommandButton action = null!;
        await Client.WaitAssertion(() =>
        {
            // Toggle is the actual OpenAdminMenu key binding callback (F7 by default).
            ui.GetUIController<AdminUIController>().Toggle();
            var menu = ui.GetFirstWindow<AdminMenuWindow>();
            action = Descendants(menu).OfType<CommandButton>().Single(button => button.Command == "poll_editor");
            Assert.That(menu.FindControl<TabContainer>("MasterTabContainer").CurrentTab, Is.Zero);
            Assert.That(action.Disabled, Is.False);
            action.OnPressed += _ => pressed = true;
        });
        await ClickLaidOut(action);
        await Client.WaitAssertion(() => Assert.That(pressed, Is.True, "F7 must execute the real command button."));
        await Pair.ReallyBeIdle(5);
        PollEditorWindow window = null!;
        await Client.WaitAssertion(() => { window = LiveEditor(); });
        await Open();
        await Client.WaitAssertion(() =>
        {
            Assert.That(LiveEditor(), Is.SameAs(window));
            AssertJoinedActions(window, "ShowPreview");
            var rows = window.FindControl<BoxContainer>("OptionsList");
            Assert.That(rows.ChildCount, Is.EqualTo(2));
            window.FindControl<LineEdit>("QuestionInput").SetText(title, true);
            window.FindControl<TextEdit>("DescriptionInput").TextRope = new Rope.Leaf("First line\nSecond line");
            rows.GetChild(0).Children.OfType<LineEdit>().Single().SetText("A", true);
            rows.GetChild(1).Children.OfType<LineEdit>().Single().SetText("B", true);
        });
        var resetAction = window.FindControl<Button>("ResetForm");
        await ClickLaidOut(resetAction);
        await Client.WaitAssertion(() =>
        {
            Assert.That(resetAction.Label.Text, Is.EqualTo(Loc.GetString("os-poll-editor-confirm-reset")));
            Assert.That(window.FindControl<LineEdit>("QuestionInput").Text, Is.EqualTo(title));
            AssertJoinedActions(window, "ShowPreview");
        });
        await ClickLaidOut(window.FindControl<Button>("AddOption"));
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
        await Client.WaitAssertion(() =>
        {
            LayOut(handle);
            Assert.That(target.PixelSize.Y, Is.GreaterThan(4));
            Assert.That(handle.GlobalPixelPosition.Y, Is.GreaterThan(target.GlobalPixelPosition.Y));
        });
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
        await ClickLaidOut(RowButton(0, remove));
        await Client.WaitAssertion(() =>
        {
            Assert.That(list.ChildCount, Is.EqualTo(2));
            Assert.That(RowButton(0, drag).Disabled, Is.False);
            Assert.That(RowButton(0, remove).Disabled, Is.True);
        });

        // Observe the actual deadline shown to the player. Relative dates are rounded
        // to UTC minutes, so bound each preview with the UTC time immediately before
        // and after the action instead of sleeping until the minute changes.
        DateTime PreviewDeadline()
        {
            var message = window.FindControl<RichTextLabel>("PreviewText").GetMessage();
            Assert.That(message, Is.Not.Null);
            var match = PreviewDeadlinePattern.Match(message!);
            Assert.That(match.Success, Is.True, "Preview must display the explicit UTC deadline.");
            return DateTime.ParseExact(match.Value, "yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
        }

        static DateTime ExpectedDeadline(DateTime now, int days)
        {
            var end = now.AddDays(days);
            return new DateTime(end.Year, end.Month, end.Day, end.Hour, end.Minute, 0, DateTimeKind.Utc);
        }

        async Task<DateTime> PreviewDays(int days)
        {
            var before = DateTime.UtcNow;
            await ClickLaidOut(window.FindControl<Button>("ShowPreview"));
            var after = DateTime.UtcNow;
            var preview = DateTime.MinValue;
            await Client.WaitAssertion(() =>
            {
                preview = PreviewDeadline();
                Assert.That(preview, Is.InRange(ExpectedDeadline(before, days), ExpectedDeadline(after, days)));
            });
            return preview;
        }

        await Client.WaitAssertion(() =>
        {
            window.FindControl<OptionButton>("ExpiryMode").SelectId(1); // Days.
            window.FindControl<LineEdit>("ExpiryInput").SetText("7", true);
        });
        var firstPreview = await PreviewDays(7);
        await ClickLaidOut(window.FindControl<Button>("BackToForm"));
        await Client.WaitAssertion(() =>
        {
            Assert.That(window.FindControl<PanelContainer>("FormPanel").Visible, Is.True);
            Assert.That(window.FindControl<PanelContainer>("PreviewPanel").Visible, Is.False);
        });
        var reopenedPreview = await PreviewDays(7);
        Assert.That(reopenedPreview, Is.GreaterThanOrEqualTo(firstPreview));

        await ClickLaidOut(window.FindControl<Button>("BackToForm"));
        // Do not invoke the text-changed event for this programmatic edit: Changed()
        // independently clears the snapshot and would mask a regression in BackToForm.
        // The only evidence is the observable new preview and eventual sent deadline.
        await Client.WaitAssertion(() =>
        {
            var input = window.FindControl<LineEdit>("ExpiryInput");
            input.SetText("8", invokeEvent: false);
            Assert.That(input.Text, Is.EqualTo("8"));
        });
        var expectedExpiry = await PreviewDays(8);
        Assert.That(expectedExpiry, Is.GreaterThan(reopenedPreview));

        await Client.WaitAssertion(() =>
        {
            Assert.That(window.FindControl<PanelContainer>("PreviewPanel").Visible, Is.True);
            Assert.That(window.FindControl<PanelContainer>("FormPanel").Visible, Is.False);
            AssertJoinedActions(window, "BackToForm");
        });
        Assert.That((await db.GetAllPollsAsync()).Any(p => p.Title == title), Is.False,
            "Preview must not persist a poll.");

        // Removing just GlobalPoll must keep the draft but deny an in-flight submission,
        // even though the session still has F7 and an already-issued editor ticket.
        var ticket = Guid.Empty;
        await Server.WaitAssertion(() =>
        {
            var granted = SEntMan.System<Editor>().TryOpen(session);
            Assert.That(granted, Is.Not.Null);
            ticket = granted!.Value;
        });
        await SetPollPermissions(AdminFlags.Admin);
        await Client.WaitAssertion(() =>
        {
            Assert.That(window.IsOpen, Is.True);
            Assert.That(window.FindControl<Button>("CreatePoll").Disabled, Is.True);
            Assert.That(window.FindControl<LineEdit>("QuestionInput").Text, Is.EqualTo(title));
        });
        Task<PollEditorResultEvent> pending = null!;
        await Server.WaitPost(() =>
        {
            pending = SEntMan.System<Editor>().SubmitAsync(session,
                new PollEditorCreateEvent(ticket, title, "Description", ["C", "B"], null, false));
        });
        Assert.That((await pending).ErrorKey, Is.EqualTo("os-poll-editor-error-permission"));
        Assert.That((await db.GetAllPollsAsync()).Any(p => p.Title == title), Is.False);
        await SetPollPermissions(AdminFlags.Admin | AdminFlags.GlobalPoll);
        await Client.WaitAssertion(() => Assert.That(window.FindControl<Button>("CreatePoll").Disabled, Is.False));

        PollEditorCreateEvent? submitted = null;
        await Client.WaitPost(() => window.CreateRequested += request => submitted = request);
        await ClickLaidOut(window.FindControl<Button>("CreatePoll"));
        for (var i = 0; i < 100 && window.IsOpen; i++)
            await Pair.ReallyBeIdle(2);
        await Client.WaitAssertion(() => Assert.That(window.IsOpen, Is.False));
        var poll = (await db.GetAllPollsAsync()).Single(p => p.Title == title);
        Assert.That(poll.Options.OrderBy(o => o.DisplayOrder).Select(o => o.OptionText), Is.EqualTo(new[] { "C", "B" }));
        Assert.That(poll.Description, Is.EqualTo("First line\nSecond line"));
        Assert.That(poll.AllowMultipleChoices, Is.False);
        Assert.That(submitted, Is.Not.Null);
        Assert.That(submitted!.EndsAtUtc, Is.EqualTo(expectedExpiry));
        Assert.That(poll.EndTime, Is.EqualTo(expectedExpiry), "Create directly from preview must preserve the frozen expiry.");

        // A successful client acknowledges its receipt before the next editor is opened.
        await Open();
        await Client.WaitAssertion(() =>
        {
            var next = LiveEditor();
            Assert.That(next, Is.Not.SameAs(window));
            Assert.That(next.FindControl<PanelContainer>("FormPanel").Visible, Is.True);
            Assert.That(next.FindControl<LineEdit>("QuestionInput").Text, Is.Empty);
            next.Close();
        });
    }

    [Test]
    public async Task CommitCallbackReportsPersistedIdEvenWhenPostCommitWorkFails()
    {
        var manager = Server.ResolveDependency<Content.Goobstation.Server.Polls.PollManager>();
        var db = Server.ResolveDependency<IServerDbManager>();
        var title = $"Committed {Guid.NewGuid():N}";
        var reported = new List<int>();
        var failure = new InvalidOperationException("Simulated interruption after database commit.");
        Task<PollData?> publication = null!;
        await Server.WaitPost(() =>
        {
            publication = manager.CreatePoll(title, string.Empty, ["Yes", "No"], null, false, null, id =>
            {
                reported.Add(id);
                throw failure;
            });
        });
        for (var i = 0; i < 100 && !publication.IsCompleted; i++)
            await Pair.ReallyBeIdle(2);
        Assert.That(publication.IsFaulted, Is.True, "The synthetic failure must actually interrupt the operation.");
        Assert.That(publication.Exception!.GetBaseException(), Is.SameAs(failure));
        var stored = (await db.GetAllPollsAsync()).Single(p => p.Title == title);
        Assert.That(reported, Is.EqualTo(new[] { stored.Id }), "The editor can audit the durable ID before later work fails.");
    }

    [Test]
    public async Task ClosedResultsIdentifyOnlyThePlayersOwnOptions()
    {
        var manager = Client.ResolveDependency<ClientPollManager>();
        await Client.WaitAssertion(() =>
        {
            foreach (var multiple in new[] { false, true })
            {
                var poll = new PollData
                {
                    PollId = 42,
                    Title = "Closed ballot",
                    Active = true,
                    AllowMultipleChoices = multiple,
                    Options =
                    [
                        new() { OptionId = 51, OptionText = "Not selected", DisplayOrder = 0, VoteCount = 8 },
                        new() { OptionId = 93, OptionText = "My choice", DisplayOrder = 1, VoteCount = 1 },
                        new() { OptionId = 27, OptionText = "Another choice", DisplayOrder = 2, VoteCount = 3 },
                    ],
                };
                List<PollVoteData> votes = [new() { PollId = poll.PollId, OptionId = 93 }];
                if (multiple)
                    votes.Add(new PollVoteData { PollId = poll.PollId, OptionId = 27 });
                var card = new PollControl(poll, manager);
                card.UpdateWithNewData(poll, votes);
                card.MarkClosed(); // Live close notification.
                CheckCard(card, votes, poll);
                card.UpdateWithNewData(poll, votes); // A later poll-list refresh must preserve the marker.
                CheckCard(card, votes, poll);
                card.UpdateWithNewData(poll, []); // An observer who never voted must not see a mark.
                CheckCard(card, [], poll);
            }

            static void CheckCard(PollControl card, List<PollVoteData> votes, PollData poll)
            {
                var marker = Loc.GetString("os-community-poll-selected");
                Assert.That(Descendants(card).OfType<BaseButton>(), Is.Empty, "No votes can be changed after close.");
                foreach (var option in poll.Options)
                {
                    var caption = Descendants(card).OfType<RichTextLabel>().Single(label => label.GetMessage() == option.OptionText);
                    var row = caption.Parent;
                    while (row != null && row is not PanelContainer)
                        row = row.Parent;
                    Assert.That(row, Is.Not.Null);
                    Assert.That(Descendants(row!).OfType<Label>().Count(label => label.Text == marker),
                        Is.EqualTo(votes.Count(v => v.OptionId == option.OptionId)), option.OptionText);
                }
            }
        });
    }

    [Test]
    [EnsureCVar(Side.Server, typeof(CCVars), nameof(CCVars.ConsoleLoginLocal), false)]
    public async Task OriginalCreatePollCommandStillPublishes()
    {
        var session = ServerSession!;
        var db = Server.ResolveDependency<IServerDbManager>();
        await db.UpdatePlayerRecordAsync(session.UserId, session.Name, IPAddress.Loopback, null);
        // Creating a poll from the console does not require the broad Admin flag.
        await SetPollPermissions(AdminFlags.GlobalPoll);
        await Server.WaitAssertion(() =>
        {
            Assert.That(Server.ResolveDependency<IConGroupController>().CanCommand(session, "createpoll"), Is.True);
            Assert.That(Server.ResolveDependency<IAdminManager>().HasAdminFlag(session, AdminFlags.Admin), Is.False);
        });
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

    private async Task SetPollPermissions(AdminFlags flags)
    {
        var session = ServerSession!;
        var db = Server.ResolveDependency<IServerDbManager>();
        var saved = await db.GetAdminDataForAsync(session.UserId);
        var record = saved ?? new Admin { UserId = session.UserId.UserId };
        record.Flags = AdminFlagsHelper.FlagsToNames(flags).Select(name => new AdminFlag { Flag = name }).ToList();
        if (saved == null)
            await db.AddAdminAsync(record);
        else
            await db.UpdateAdminAsync(record);

        var admins = Server.ResolveDependency<IAdminManager>();
        await Server.WaitPost(() => admins.ReloadAdmin(session));
        await PoolManager.WaitUntil(Server, () => admins.GetAdminData(session)?.Flags == flags);
        await Pair.ReallyBeIdle(5);
        await Client.WaitAssertion(() =>
            Assert.That(Client.ResolveDependency<IClientAdminManager>().GetAdminData()?.Flags, Is.EqualTo(flags)));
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
