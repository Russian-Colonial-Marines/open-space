using System.Linq;
using System.Threading.Tasks;
using Content.OpenSpace.Shared.Polls;
using Content.Server.Administration.Logs;
using Content.Server.Polls;
using Content.Shared.Database;
using Robust.Server.Console;
using Robust.Shared.Player;

namespace Content.OpenSpace.Server.Polls;

/// <summary>
/// Administrative entry point to the existing persistent poll manager.
/// </summary>
/// <remarks>
/// A committed poll survives restart even if the client never received the reply, but the submission receipt
/// exists only in this server process. Reopening F7 can recover a result after reconnecting
/// to the same process; it cannot recover that result after a server restart.
/// </remarks>
public sealed partial class PollEditorSystem : EntitySystem
{
    [Dependency] private IConGroupController _groups = default!;
    [Dependency] private IGlobalPollPublisher _polls = default!;
    [Dependency] private IAdminLogManager _adminLog = default!;
    [Dependency] private INetManager _net = default!;

    // Unused tickets belong to their connection. Once submitted, keep one receipt per
    // account so reconnecting or reopening F7 cannot silently start a second publication.
    private readonly Dictionary<INetChannel, Guid> _drafts = new();
    private readonly Dictionary<NetUserId, Publication> _accepted = new();

    private sealed record Publication(PollEditorCreateEvent Draft, Task<PollEditorResultEvent> Result);

    public override void Initialize()
    {
        base.Initialize();
        SubscribeNetworkEvent<PollEditorCreateEvent>(OnCreate);
        SubscribeNetworkEvent<PollEditorAcknowledgeEvent>(OnAcknowledge);
        _net.Disconnect += OnDisconnect;
    }

    public override void Shutdown()
    {
        _net.Disconnect -= OnDisconnect;
        _drafts.Clear();
        _accepted.Clear();
        base.Shutdown();
    }

    private void OnDisconnect(object? sender, NetDisconnectedArgs args)
    {
        _drafts.Remove(args.Channel);
    }

    public Guid? TryOpen(ICommonSession sender)
    {
        if (!_groups.CanCommand(sender, "createpoll") || _accepted.ContainsKey(sender.UserId))
            return null;

        if (!_drafts.TryGetValue(sender.Channel, out var ticket))
            _drafts[sender.Channel] = ticket = Guid.NewGuid();

        return ticket;
    }

    public async void Open(ICommonSession sender)
    {
        if (!_groups.CanCommand(sender, "createpoll"))
            return;

        if (!_accepted.TryGetValue(sender.UserId, out var receipt))
        {
            if (TryOpen(sender) is { } ticket)
                RaiseNetworkEvent(new PollEditorOpenEvent(ticket), sender.Channel);

            return;
        }

        // F7 after a timeout/reconnect is a status read, never another INSERT.
        var channel = sender.Channel;
        RaiseNetworkEvent(new PollEditorOpenEvent(receipt.Draft.RequestId, receipt.Draft), channel);
        var result = await receipt.Result;
        if (channel.IsConnected && _groups.CanCommand(sender, "createpoll") &&
            _accepted.TryGetValue(sender.UserId, out var current) && ReferenceEquals(current, receipt))
            RaiseNetworkEvent(result, channel);
    }

    private void OnAcknowledge(PollEditorAcknowledgeEvent message, EntitySessionEventArgs args)
    {
        Acknowledge(args.SenderSession, message.RequestId);
    }

    public bool Acknowledge(ICommonSession sender, Guid requestId)
    {
        // A completed receipt belongs to its submitter even if publication permission was revoked.
        return _accepted.TryGetValue(sender.UserId, out var receipt) &&
            receipt.Draft.RequestId == requestId && receipt.Result.IsCompleted &&
            _accepted.Remove(sender.UserId);
    }

    private async void OnCreate(PollEditorCreateEvent message, EntitySessionEventArgs args)
    {
        var sender = args.SenderSession;
        var channel = sender.Channel;
        var result = await SubmitAsync(sender, message);
        if (channel.IsConnected)
            RaiseNetworkEvent(result, channel);
    }

    /// <summary>
    /// Authorizes the actual sender before checking its ticket or touching stored state.
    /// </summary>
    public Task<PollEditorResultEvent> SubmitAsync(ICommonSession sender, PollEditorCreateEvent message)
    {
        if (!_groups.CanCommand(sender, "createpoll"))
            return Reject("os-poll-editor-error-permission");

        if (_accepted.TryGetValue(sender.UserId, out var receipt))
        {
            if (receipt.Draft.RequestId == message.RequestId && receipt.Draft.AttemptId == message.AttemptId &&
                Matches(receipt.Draft, message))
                return receipt.Result;

            return Reject("os-poll-editor-error-request");
        }

        if (message.AttemptId == Guid.Empty || !_drafts.TryGetValue(sender.Channel, out var ticket) ||
            ticket != message.RequestId)
            return Reject("os-poll-editor-error-request");

        var error = PollEditorValidation.Validate(message.Title, message.Description, message.Options,
            message.EndsAtUtc, DateTime.UtcNow);
        if (error != null)
            return Reject(error);

        var draft = new PollEditorCreateEvent(ticket, message.Title.Trim(), message.Description.Trim(),
            message.Options.Select(option => option.Trim()).ToArray(), message.EndsAtUtc, message.AllowMultiple,
            message.AttemptId);
        _drafts.Remove(sender.Channel);
        var completion = new TaskCompletionSource<PollEditorResultEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        _accepted.Add(sender.UserId, new Publication(draft, completion.Task));
        _ = PublishAsync(sender, draft, completion);
        return completion.Task;

        Task<PollEditorResultEvent> Reject(string key) =>
            Task.FromResult(new PollEditorResultEvent(message.RequestId, key, attemptId: message.AttemptId));
    }

    private static bool Matches(PollEditorCreateEvent accepted, PollEditorCreateEvent request)
    {
        // A replay of a valid request can arrive after the poll has ended. Compare the
        // original end time exactly, without applying the current-clock validation again.
        if (PollEditorValidation.Validate(request.Title, request.Description, request.Options, null, default) != null ||
            request.AllowMultiple != accepted.AllowMultiple || request.EndsAtUtc != accepted.EndsAtUtc ||
            request.Title.Trim() != accepted.Title || request.Description.Trim() != accepted.Description ||
            request.Options.Length != accepted.Options.Length)
            return false;

        for (var i = 0; i < request.Options.Length; i++)
        {
            if (request.Options[i].Trim() != accepted.Options[i])
                return false;
        }
        return true;
    }

    private async Task PublishAsync(ICommonSession sender, PollEditorCreateEvent draft,
        TaskCompletionSource<PollEditorResultEvent> completion)
    {
        int? committedId = null;
        try
        {
            await _polls.PublishAsync(draft.Title, draft.Description, draft.Options.ToList(), draft.EndsAtUtc,
                draft.AllowMultiple, sender.UserId, OnCommitted);
        }
        catch (Exception ex)
        {
            // Conversion/broadcast can fail after commit. If the owner already reported
            // the stored id, creation succeeded; never suggest trying another INSERT.
            Log.Error($"Poll editor {draft.RequestId} by {sender.UserId}: stored id {committedId}, error: {ex}");
        }
        finally
        {
            completion.TrySetResult(new PollEditorResultEvent(draft.RequestId,
                committedId.HasValue ? null : "os-poll-editor-error-failed", committedId, draft.AttemptId));
        }

        void OnCommitted(int id)
        {
            committedId = id;
            Log.Info($"Poll editor {draft.RequestId}: {sender.UserId} created poll #{id}.");
            try
            {
                _adminLog.Add(LogType.Vote, LogImpact.Medium,
                    $"{sender} created poll #{id} via the editor ({draft.Options.Length} options, multiple: {draft.AllowMultiple}).");
            }
            catch (Exception ex)
            {
                Log.Error($"Could not write admin log for confirmed poll #{id} by {sender.UserId}: {ex}");
            }
            finally
            {
                // A stored poll is final even if read-back or notification never returns.
                completion.TrySetResult(new PollEditorResultEvent(draft.RequestId, null, id, draft.AttemptId));
            }
        }
    }
}
