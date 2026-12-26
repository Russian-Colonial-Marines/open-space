// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Content.Goobstation.Shared.Polls;
using Content.Server.Database;
using Robust.Server.Player;

namespace Content.Goobstation.Server.Polls;

public sealed partial class PollManager : IPostInjectInit
{
    [Dependency] private IServerDbManager _db = null!;
    [Dependency] private IPlayerManager _playerManager = null!;
    [Dependency] private INetManager _net = null!;

    private readonly HashSet<int> _closedPolls = []; // Open-Space-Edit: Dictionary<int, Poll> _cachedPolls > HashSet<int> _closedPolls
    private readonly object _cacheLock = new();
    public event Action<INetChannel, IReadOnlyList<PollData>>? PollsSent; // Arcane

    public async Task<PollData?> CreatePoll(
        string title,
        string description,
        List<string> options,
        DateTime? endTime,
        bool allowMultipleChoices,
        NetUserId? creatorId = null)
        // Open-Space-Start
        => await CreatePoll(title, description, options, endTime, allowMultipleChoices, creatorId, null);

    /// <summary>
    /// Notifies the caller when the database has returned the stored id, before updating session-facing data.
    /// </summary>
    public async Task<PollData?> CreatePoll(
        string title,
        string description,
        List<string> options,
        DateTime? endTime,
        bool allowMultipleChoices,
        NetUserId? creatorId,
        Action<int>? onCommitted)
        // Open-Space-End
    {
        var poll = new Poll
        {
            Title = title,
            Description = description,
            StartTime = DateTime.UtcNow,
            EndTime = endTime,
            Active = true,
            AllowMultipleChoices = allowMultipleChoices,
            CreatedById = creatorId?.UserId,
            CreatedAt = DateTime.UtcNow,
            Options = []
        };

        for (var i = 0; i < options.Count; i++)
        {
            poll.Options.Add(new PollOption
            {
                OptionText = options[i],
                DisplayOrder = i
            });
        }

        var pollId = await _db.CreatePollAsync(poll);
        poll.Id = pollId;
        onCommitted?.Invoke(pollId); // Open-Space

        lock (_cacheLock)
            poll.Active &= !_closedPolls.Contains(pollId); // Open-Space-Edit: _cachedPolls[pollId] = poll > poll.Active &= !_closedPolls.Contains(pollId)

        var pollData = await ConvertToPollData(poll);

        if (pollData != null)
            BroadcastPollUpdate(pollData);

        return pollData;
    }

    public async Task<List<PollData>> GetActivePolls()
    {
        var polls = await _db.GetAllPollsAsync();
        var pollData = new List<PollData>();

        // Arcane-Start
        if (polls.Count == 0)
            return pollData;
        var seenCounts = await _db.GetPollSeenCountsAsync(polls.Select(poll => poll.Id).ToArray());
        // Arcane-End

        foreach (var poll in polls)
        {
            var data = await ConvertToPollData(poll, seenCounts.GetValueOrDefault(poll.Id)); // Arcane-Edit
            if (data != null)
                pollData.Add(data);
        }

        // Open-Space-Start
        lock (_cacheLock)
        {
            foreach (var data in pollData)
                ApplyKnownClosure(data);
        }
        // Open-Space-End

        return pollData;
    }

    public async Task<PollData?> GetPoll(int pollId)
    {
        var poll = await _db.GetPollAsync(pollId);
        return poll != null ? await ConvertToPollData(poll) : null;
    }

    public async Task<(bool success, string? error, PollData? poll)> CastVote(int pollId, int optionId, NetUserId userId)
    {
        var poll = await _db.GetPollAsync(pollId);

        if (poll == null)
            return (false, "Poll not found", null);

        if (!poll.Active)
            return (false, "Poll is not active", null);

        if (poll.EndTime < DateTime.UtcNow)
            return (false, "Poll has ended", null);

        if (!poll.Options.Any(o => o.Id == optionId))
            return (false, "Invalid option", null);

        var success = await _db.AddPollVoteAsync(pollId, optionId, userId);

        if (!success)
            return (false, "Failed to cast vote", null);

        var updatedPoll = await GetPoll(pollId);
        return (true, null, updatedPoll);
    }

    public async Task<bool> RemoveVote(int pollId, int optionId, NetUserId userId)
    {
        return await _db.RemovePollVoteAsync(pollId, optionId, userId);
    }

    public async Task<List<PollVoteData>> GetPlayerVotes(int pollId, NetUserId userId)
    {
        var votes = await _db.GetPlayerVotesAsync(pollId, userId);
        return votes.ConvertAll(v => new PollVoteData
        {
            PollId = v.PollId,
            OptionId = v.PollOptionId,
            VotedAt = v.VotedAt
        });
    }

    public async Task ClosePoll(int pollId)
    {
        // Open-Space-Edit-Start
        if (!await _db.UpdatePollStatusAsync(pollId, false))
            return;

        lock (_cacheLock)
        {
            _closedPolls.Add(pollId);
            // The closure and publication are ordered under the same lock only after DB commit.
            var closeMsg = new MsgPollClosed { PollId = pollId };
            _net.ServerSendToAll(closeMsg);
        }
        // Open-Space-Edit-End
    }

    private async Task<PollData?> ConvertToPollData(Poll poll, int? seenCount = null) // Arcane-Edit
    {
        var results = await _db.GetPollResultsAsync(poll.Id);

        string? creatorName = null;
        if (poll.CreatedBy != null)
        {
            var creatorRecord = await _db.GetPlayerRecordByUserId(new NetUserId(poll.CreatedBy.UserId), CancellationToken.None);
            creatorName = creatorRecord?.LastSeenUserName;
        }

        var data = new PollData // Open-Space-Edit: return new PollData > var data = new PollData
        {
            PollId = poll.Id,
            Title = poll.Title,
            Description = poll.Description,
            StartTime = poll.StartTime,
            EndTime = poll.EndTime,
            Active = poll.Active,
            AllowMultipleChoices = poll.AllowMultipleChoices,
            CreatedByName = creatorName,
            SeenCount = seenCount ?? await _db.GetPollSeenCountAsync(poll.Id), // Arcane-Edit
            Options = [.. poll.Options.OrderBy(o => o.DisplayOrder).Select(o => new PollOptionData
            {
                OptionId = o.Id,
                OptionText = o.OptionText,
                DisplayOrder = o.DisplayOrder,
                VoteCount = results.TryGetValue(o.Id, out var count) ? count : 0
            })]
        };

        // Open-Space-Start
        lock (_cacheLock)
            ApplyKnownClosure(data);
        return data;
        // Open-Space-End
    }

    // Open-Space-Start
    // Caller holds _cacheLock. Every outbound card rechecks this immediately before sending,
    // because previous async read-back (including seen-count queries) can predate a committed close.
    private void ApplyKnownClosure(PollData? poll)
    {
        if (poll != null && (_closedPolls.Contains(poll.PollId) || poll.EndTime <= DateTime.UtcNow))
            poll.Active = false;
    }
    // Open-Space-End

    private void BroadcastPollUpdate(PollData poll)
    {
        // Open-Space-Edit-Start
        lock (_cacheLock)
        {
            ApplyKnownClosure(poll);
            var updateMsg = new MsgPollUpdated { Poll = poll };
            _net.ServerSendToAll(updateMsg);
        }
        // Open-Space-Edit-End
    }

    private async void OnRequestActivePolls(MsgRequestActivePolls msg)
    {
        var polls = await GetActivePolls();
        // Arcane-Start
        var seen = _playerManager.TryGetSessionByChannel(msg.MsgChannel, out var session)
            ? await _db.GetSeenPollIdsAsync(session.UserId) : new HashSet<int>();
        // Arcane-End
        // Open-Space-Edit-Start
        lock (_cacheLock)
        {
            foreach (var poll in polls)
                ApplyKnownClosure(poll);
            var response = new MsgActivePollsResponse { Polls = polls, SeenPollIds = seen.ToList() }; // Arcane-Edit: Polls only > Polls + SeenPollIds
            PollsSent?.Invoke(msg.MsgChannel, polls); // Arcane
            _net.ServerSendMessage(response, msg.MsgChannel);
        }
        // Open-Space-Edit-End
    }

    private async void OnRequestPollDetails(MsgRequestPollDetails msg)
    {
        // Open-Space-Edit-Start
        var userId = _playerManager.TryGetSessionByChannel(msg.MsgChannel, out var session) && session.UserId != default
            ? session.UserId
            : (NetUserId?)null;
        await SendPollDetails(msg.PollId, userId, msg.MsgChannel);
        // Open-Space-Edit-End
    }

    // Open-Space-Start
    private async Task SendPollDetails(int pollId, NetUserId? userId, INetChannel channel)
    {
        if (!channel.IsConnected)
            return;

        var poll = await GetPoll(pollId);
        var votes = poll != null && userId is { } id
            ? await GetPlayerVotes(pollId, id)
            : new List<PollVoteData>();

        var response = new MsgPollDetailsResponse { Poll = poll, PlayerVotes = votes };
        lock (_cacheLock)
        {
            ApplyKnownClosure(poll);
            if (channel.IsConnected)
                _net.ServerSendMessage(response, channel);
        }
    }
    // Open-Space-End

    private async void OnCastVote(MsgCastPollVote msg)
    {
        if (!_playerManager.TryGetSessionByChannel(msg.MsgChannel, out var session) || session.UserId == default)
        {
            SendVoteResponse(false, "Not logged in", null, msg.MsgChannel);
            return;
        }

        var (success, error, updatedPoll) = await CastVote(msg.PollId, msg.OptionId, session.UserId);
        SendVoteResponse(success, error, updatedPoll, msg.MsgChannel);

        if (success && updatedPoll != null)
            BroadcastPollUpdate(updatedPoll);
        // Open-Space-Start
        else if (!success)
            await SendPollDetails(msg.PollId, session.UserId, msg.MsgChannel);
        // Open-Space-End
    }

    private async void OnRemoveVote(MsgRemovePollVote msg)
    {
        if (!_playerManager.TryGetSessionByChannel(msg.MsgChannel, out var session) || session.UserId == default)
        {
            SendVoteResponse(false, "Not logged in", null, msg.MsgChannel); // is this even possbile really? dunno but might as well check
            return;
        }

        var success = await RemoveVote(msg.PollId, msg.OptionId, session.UserId);
        var updatedPoll = success ? await GetPoll(msg.PollId) : null;

        SendVoteResponse(success, success ? null : "Failed to remove vote", updatedPoll, msg.MsgChannel);

        if (success && updatedPoll != null)
            BroadcastPollUpdate(updatedPoll);
        // Open-Space-Start
        else if (!success)
            await SendPollDetails(msg.PollId, session.UserId, msg.MsgChannel);
        // Open-Space-End
    }

    private void SendVoteResponse(bool success, string? error, PollData? poll, INetChannel channel)
    {
        var response = new MsgPollVoteResponse
        {
            Success = success,
            ErrorMessage = error,
            UpdatedPoll = poll
        };

        // Open-Space-Edit-Start
        lock (_cacheLock)
        {
            ApplyKnownClosure(poll);
            _net.ServerSendMessage(response, channel);
        }
        // Open-Space-Edit-End
    }

    void IPostInjectInit.PostInject()
    {
        _net.RegisterNetMessage<MsgRequestActivePolls>(OnRequestActivePolls);
        _net.RegisterNetMessage<MsgActivePollsResponse>();
        _net.RegisterNetMessage<MsgRequestPollDetails>(OnRequestPollDetails);
        _net.RegisterNetMessage<MsgPollDetailsResponse>();
        _net.RegisterNetMessage<MsgCastPollVote>(OnCastVote);
        _net.RegisterNetMessage<MsgRemovePollVote>(OnRemoveVote);
        _net.RegisterNetMessage<MsgPollVoteResponse>();
        _net.RegisterNetMessage<MsgPollUpdated>();
        _net.RegisterNetMessage<MsgPollClosed>();
    }
}
