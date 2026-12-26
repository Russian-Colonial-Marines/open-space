// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Content.Goobstation.Shared.Polls;
using Content.Server.Database;
using Robust.Server.Player;
// Arcane-Start
using Robust.Shared.Enums;
using Robust.Shared.Player;
using Robust.Shared.Timing;
// Arcane-End

namespace Content.Goobstation.Server.Polls;

public sealed partial class PollManager : IPostInjectInit
{
    [Dependency] private IServerDbManager _db = null!;
    [Dependency] private IPlayerManager _playerManager = null!;
    [Dependency] private INetManager _net = null!;
    // Arcane-Start
    [Dependency] private IGameTiming _timing = null!;
    [Dependency] private ILogManager _logManager = null!;

    private static readonly TimeSpan ReadWindowPeriod = TimeSpan.FromSeconds(5);
    private const int ReadBurstLimit = 12;
    private static readonly TimeSpan VoteWindowPeriod = TimeSpan.FromSeconds(3);
    private const int VoteBurstLimit = 6;
    private const int VoteRejectReplyCap = 10;

    private struct RateWindow
    {
        public TimeSpan WindowExpires;
        public int Count;
    }

    private readonly Dictionary<NetUserId, RateWindow> _readWindows = new();
    private readonly Dictionary<NetUserId, RateWindow> _voteWindows = new();
    private ISawmill _sawmill = default!;
    // Arcane-End

    private readonly Dictionary<int, Poll> _cachedPolls = [];
    private readonly HashSet<int> _closedPolls = []; // Open-Space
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
        // Open-Space-Edit-Start
        {
            poll.Active &= !_closedPolls.Contains(pollId);
            _cachedPolls[pollId] = poll;
        }
        // Open-Space-Edit-End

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

        // Arcane-Start: keep lightweight in-memory cache fresh for non-blocking tab completion
        lock (_cacheLock)
        {
            _cachedPolls.Clear();
            foreach (var poll in polls)
            // Open-Space-Edit-Start
            {
                poll.Active &= !_closedPolls.Contains(poll.Id);
                _cachedPolls[poll.Id] = poll;
            }
            // Open-Space-Edit-End
        }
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
            if (_cachedPolls.TryGetValue(pollId, out var poll))
                poll.Active = false;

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

    // Arcane-Start: non-blocking snapshot for console completion and O(1) per-player cooldowns
    public List<(int Id, string Title)> GetCachedPollCompletions(bool activeOnly = true)
    {
        lock (_cacheLock)
        {
            var result = new List<(int Id, string Title)>(_cachedPolls.Count);
            foreach (var poll in _cachedPolls.Values)
            {
                // Open-Space-Edit-Start
                if (!activeOnly || poll.Active && !_closedPolls.Contains(poll.Id)
                    && (poll.EndTime == null || poll.EndTime > DateTime.UtcNow))
                // Open-Space-Edit-End
                    result.Add((poll.Id, poll.Title));
            }

            return result;
        }
    }

    internal bool TryConsumeReadCooldown(NetUserId userId)
    {
        return TryConsumeWindow(_readWindows, userId, ReadWindowPeriod, ReadBurstLimit, out _);
    }

    private bool TryConsumeVoteBurst(NetUserId userId, out bool shouldReplyReject)
    {
        if (TryConsumeWindow(_voteWindows, userId, VoteWindowPeriod, VoteBurstLimit, out var count))
        {
            shouldReplyReject = false;
            return true;
        }

        shouldReplyReject = count <= VoteRejectReplyCap;
        return false;
    }

    private bool TryConsumeWindow(
        Dictionary<NetUserId, RateWindow> windows,
        NetUserId userId,
        TimeSpan period,
        int limit,
        out int count)
    {
        var now = _timing.RealTime;
        windows.TryGetValue(userId, out var window);
        if (window.WindowExpires <= now)
        {
            window.WindowExpires = now + period;
            window.Count = 0;
        }

        window.Count++;
        windows[userId] = window;
        count = window.Count;
        return count <= limit;
    }

    private void OnPlayerStatusChanged(object? sender, SessionStatusEventArgs args)
    {
        if (args.NewStatus != SessionStatus.Disconnected)
            return;

        _readWindows.Remove(args.Session.UserId);
        _voteWindows.Remove(args.Session.UserId);
    }
    // Arcane-End

    private async void OnRequestActivePolls(MsgRequestActivePolls msg)
    {
        // Arcane-Edit-Start: Burst-limit DB queries, batch player votes and catch async void exceptions
        if (!TryConsumeReadCooldown(msg.MsgChannel.UserId))
            return;

        try
        {
            var polls = await GetActivePolls();
            HashSet<int> seen;
            List<PollVoteData> playerVotes;
            if (_playerManager.TryGetSessionByChannel(msg.MsgChannel, out var session))
            {
                seen = await _db.GetSeenPollIdsAsync(session.UserId);
                var votes = await _db.GetAllPlayerVotesAsync(session.UserId);
                playerVotes = votes.ConvertAll(v => new PollVoteData
                {
                    PollId = v.PollId,
                    OptionId = v.PollOptionId,
                    VotedAt = v.VotedAt
                });
            }
            else
            {
                seen = new HashSet<int>();
                playerVotes = [];
            }

            var response = new MsgActivePollsResponse
            {
                Polls = polls,
                SeenPollIds = seen.ToList(),
                PlayerVotes = playerVotes
            };
            // Open-Space-Edit-Start
            lock (_cacheLock)
            {
                foreach (var poll in polls)
                    ApplyKnownClosure(poll);
                PollsSent?.Invoke(msg.MsgChannel, polls);
                if (msg.MsgChannel.IsConnected)
                    _net.ServerSendMessage(response, msg.MsgChannel);
            }
            // Open-Space-Edit-End
        }
        catch (Exception ex)
        {
            _sawmill.Error($"Error handling MsgRequestActivePolls for {msg.MsgChannel.UserId}: {ex}");
        }
        // Arcane-Edit-End
    }

    private async void OnRequestPollDetails(MsgRequestPollDetails msg)
    {
        // Arcane-Edit-Start: Burst-limit DB queries and catch async void exceptions
        if (!TryConsumeReadCooldown(msg.MsgChannel.UserId))
            return;

        try
        {
            // Open-Space-Edit-Start
            var userId = _playerManager.TryGetSessionByChannel(msg.MsgChannel, out var session) && session.UserId != default
                ? session.UserId
                : (NetUserId?)null;
            await SendPollDetails(msg.PollId, userId, msg.MsgChannel);
            // Open-Space-Edit-End
        }
        catch (Exception ex)
        {
            _sawmill.Error($"Error handling MsgRequestPollDetails for {msg.MsgChannel.UserId}: {ex}");
        }
        // Arcane-Edit-End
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
        // Arcane-Edit-Start: Burst-limit votes, reply on rate limit so client rolls back, and catch async void exceptions
        if (!_playerManager.TryGetSessionByChannel(msg.MsgChannel, out var session) || session.UserId == default)
        {
            SendVoteResponse(msg.PollId, false, "Not logged in", null, msg.MsgChannel);
            return;
        }

        if (!TryConsumeVoteBurst(session.UserId, out var shouldReplyReject))
        {
            if (shouldReplyReject && msg.MsgChannel.IsConnected)
                SendVoteResponse(msg.PollId, false, "Too many vote requests, please wait.", null, msg.MsgChannel);
            return;
        }

        try
        {
            var (success, error, updatedPoll) = await CastVote(msg.PollId, msg.OptionId, session.UserId);
            List<PollVoteData>? playerVotes = null;
            try
            {
                playerVotes = await GetPlayerVotes(msg.PollId, session.UserId);
            }
            catch (Exception votesEx)
            {
                _sawmill.Error($"Error reading poll votes after CastVote for {session.UserId}: {votesEx}");
            }

            if (msg.MsgChannel.IsConnected)
                SendVoteResponse(msg.PollId, success, error, updatedPoll, msg.MsgChannel, playerVotes);

            if (success && updatedPoll != null)
                BroadcastPollUpdate(updatedPoll);
        }
        catch (Exception ex)
        {
            _sawmill.Error($"Error handling MsgCastPollVote for {session.UserId}: {ex}");
            if (msg.MsgChannel.IsConnected)
                SendVoteResponse(msg.PollId, false, "Failed to cast vote", null, msg.MsgChannel);
        }
        // Arcane-Edit-End
    }

    private async void OnRemoveVote(MsgRemovePollVote msg)
    {
        // Arcane-Edit-Start: Burst-limit votes, reply on rate limit so client rolls back, and catch async void exceptions
        if (!_playerManager.TryGetSessionByChannel(msg.MsgChannel, out var session) || session.UserId == default)
        {
            SendVoteResponse(msg.PollId, false, "Not logged in", null, msg.MsgChannel);
            return;
        }

        if (!TryConsumeVoteBurst(session.UserId, out var shouldReplyReject))
        {
            if (shouldReplyReject && msg.MsgChannel.IsConnected)
                SendVoteResponse(msg.PollId, false, "Too many vote requests, please wait.", null, msg.MsgChannel);
            return;
        }

        try
        {
            var success = await RemoveVote(msg.PollId, msg.OptionId, session.UserId);
            var updatedPoll = success ? await GetPoll(msg.PollId) : null;
            List<PollVoteData>? playerVotes = null;
            try
            {
                playerVotes = await GetPlayerVotes(msg.PollId, session.UserId);
            }
            catch (Exception votesEx)
            {
                _sawmill.Error($"Error reading poll votes after RemoveVote for {session.UserId}: {votesEx}");
            }

            if (msg.MsgChannel.IsConnected)
                SendVoteResponse(msg.PollId, success, success ? null : "Failed to remove vote", updatedPoll, msg.MsgChannel, playerVotes);

            if (success && updatedPoll != null)
                BroadcastPollUpdate(updatedPoll);
        }
        catch (Exception ex)
        {
            _sawmill.Error($"Error handling MsgRemovePollVote for {session.UserId}: {ex}");
            if (msg.MsgChannel.IsConnected)
                SendVoteResponse(msg.PollId, false, "Failed to remove vote", null, msg.MsgChannel);
        }
        // Arcane-Edit-End
    }

    private void SendVoteResponse(int pollId, bool success, string? error, PollData? poll, INetChannel channel, List<PollVoteData>? playerVotes = null) // Arcane-Edit: include pollId and authoritative player votes
    {
        var response = new MsgPollVoteResponse
        {
            PollId = pollId, // Arcane
            Success = success,
            ErrorMessage = error,
            UpdatedPoll = poll,
            PlayerVotes = playerVotes // Arcane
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
        // Arcane-Start
        _sawmill = _logManager.GetSawmill("polls");
        _playerManager.PlayerStatusChanged += OnPlayerStatusChanged;
        // Arcane-End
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
