using System.Linq;
using System.Threading.Tasks;
using Content.Goobstation.Server.Polls;
using Content.OpenSpace.Shared.Polls;
using Content.Server.Administration.Logs;
using Content.Shared.Database;
using Robust.Server.Console;
using Robust.Shared.Player;

namespace Content.OpenSpace.Server.Polls;

/// <summary>Session-bound administrative entry point to the existing persistent poll manager.</summary>
public sealed partial class PollEditorSystem : EntitySystem
{
    [Dependency] private IConGroupController _groups = default!;
    [Dependency] private PollManager _polls = default!;
    [Dependency] private IAdminLogManager _adminLog = default!;
    [Dependency] private INetManager _net = default!;

    // At most one ticket per authorized connection. A ticket never becomes valid again,
    // even after its cached result is discarded, the admin disconnects, or the server restarts.
    private readonly Dictionary<INetChannel, Editor> _editors = new();

    private sealed class Editor
    {
        public readonly Guid Id = Guid.NewGuid();
        public Task<PollEditorResultEvent>? Publication;
    }

    public override void Initialize()
    {
        base.Initialize();
        SubscribeNetworkEvent<PollEditorCreateEvent>(OnCreate);
        _net.Disconnect += OnDisconnect;
    }

    public override void Shutdown()
    {
        _net.Disconnect -= OnDisconnect;
        _editors.Clear();
        base.Shutdown();
    }

    private void OnDisconnect(object? sender, NetDisconnectedArgs args)
    {
        _editors.Remove(args.Channel);
    }

    public Guid? TryOpen(ICommonSession sender)
    {
        if (!_groups.CanCommand(sender, "createpoll"))
            return null;

        if (!_editors.TryGetValue(sender.Channel, out var editor) || editor.Publication is { IsCompleted: true })
            _editors[sender.Channel] = editor = new Editor();

        return editor.Id;
    }

    public void Open(ICommonSession sender)
    {
        if (TryOpen(sender) is { } id)
            RaiseNetworkEvent(new PollEditorOpenEvent(id), sender.Channel);
    }

    private async void OnCreate(PollEditorCreateEvent message, EntitySessionEventArgs args)
    {
        var sender = args.SenderSession;
        var result = await SubmitAsync(sender, message);
        if (sender.Channel.IsConnected)
            RaiseNetworkEvent(result, sender.Channel);
    }

    /// <summary>Authorizes the actual sender before checking its ticket or touching stored state.</summary>
    public Task<PollEditorResultEvent> SubmitAsync(ICommonSession sender, PollEditorCreateEvent message)
    {
        if (!_groups.CanCommand(sender, "createpoll"))
            return Reject("os-poll-editor-error-permission");
        if (!_editors.TryGetValue(sender.Channel, out var editor) || editor.Id != message.RequestId)
            return Reject("os-poll-editor-error-request");

        // One issued ticket identifies one operation, not a resubmittable form.
        // Concurrent/retried messages get the same task and cannot trigger another DB write.
        if (editor.Publication != null)
            return editor.Publication;

        var error = PollEditorValidation.Validate(message.Title, message.Description, message.Options,
            message.EndsAtUtc, DateTime.UtcNow);
        if (error != null)
            return Reject(error);

        return editor.Publication = PublishAsync(sender, message);

        Task<PollEditorResultEvent> Reject(string key) =>
            Task.FromResult(new PollEditorResultEvent(message.RequestId, key));
    }

    private async Task<PollEditorResultEvent> PublishAsync(ICommonSession sender, PollEditorCreateEvent draft)
    {
        int id;
        try
        {
            var poll = await _polls.CreatePoll(draft.Title.Trim(), draft.Description.Trim(),
                draft.Options.Select(option => option.Trim()).ToList(), draft.EndsAtUtc, draft.AllowMultiple,
                sender.UserId);
            if (poll == null)
                return new PollEditorResultEvent(draft.RequestId, "os-poll-editor-error-failed");
            id = poll.PollId;
        }
        catch (Exception ex)
        {
            // Conversion/broadcast can fail after commit. Keep the ticket consumed;
            // blindly retrying here could create a second persistent poll.
            Log.Error($"Could not confirm poll publication by {sender.UserId}: {ex}");
            return new PollEditorResultEvent(draft.RequestId, "os-poll-editor-error-failed");
        }

        try
        {
            _adminLog.Add(LogType.Vote, LogImpact.Medium,
                $"{sender} created poll #{id} via the editor ({draft.Options.Length} options, multiple: {draft.AllowMultiple}).");
        }
        catch (Exception ex)
        {
            // The poll is already committed. Do not tell the editor to repeat publication.
            Log.Error($"Could not write admin log for confirmed poll #{id} by {sender.UserId}: {ex}");
        }

        return new PollEditorResultEvent(draft.RequestId, null, id);
    }
}
