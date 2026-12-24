// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Linq;
using Content.Goobstation.Shared.Polls;

namespace Content.Goobstation.Client.Polls;

public sealed partial class PollManager
{
    [Dependency] private IClientNetManager _net = default!;

    private readonly Dictionary<int, PollData> _activePolls = [];
    private readonly Dictionary<int, List<PollVoteData>> _playerVotes = [];
    // Arcane-Start: keep server-confirmed votes and option counts for clean rollback on rejected votes
    private readonly Dictionary<int, List<PollVoteData>> _confirmedPlayerVotes = [];
    private readonly Dictionary<int, Dictionary<int, int>> _confirmedOptionCounts = [];
    // Arcane-End

    public event Action<List<PollData>>? OnActivePollsUpdated;
    public event Action<PollData>? OnPollUpdated;
    public event Action<int>? OnPollClosed;
    public event Action<PollData, List<PollVoteData>>? OnPollDetailsReceived;
    public event Action<bool, string?>? OnVoteResponse;
    // Arcane-Start
    public event Action<IReadOnlyList<int>>? SeenPollIdsReceived;
    public event Action<int>? PollDisplayed;
    public event Action<int, int>? SeenCountChanged;
    // Arcane-End

    public IReadOnlyDictionary<int, PollData> ActivePolls => _activePolls;

    internal void NotifyPollDisplayed(int id) => PollDisplayed?.Invoke(id); // Arcane

    // Arcane-Start
    public void UpdateSeenCount(int id, int count)
    {
        if (!_activePolls.TryGetValue(id, out var poll) || count <= poll.SeenCount)
            return;

        // A delayed view count must not replace newer votes or reopen a closed poll.
        poll.SeenCount = count;
        SeenCountChanged?.Invoke(id, count);
    }

    private PollData PreserveSeenCount(PollData poll)
    {
        if (_activePolls.TryGetValue(poll.PollId, out var previous) && previous.StartTime == poll.StartTime)
            poll.SeenCount = Math.Max(poll.SeenCount, previous.SeenCount);
        return poll;
    }

    private void OnDisconnect(object? sender, NetDisconnectedArgs args)
    {
        _activePolls.Clear();
        _playerVotes.Clear();
        _confirmedPlayerVotes.Clear();
        _confirmedOptionCounts.Clear();
    }

    private void SaveConfirmedCounts(PollData poll)
    {
        var counts = new Dictionary<int, int>(poll.Options.Count);
        foreach (var option in poll.Options)
            counts[option.OptionId] = option.VoteCount;

        _confirmedOptionCounts[poll.PollId] = counts;
    }

    private static List<PollVoteData> CloneVotes(List<PollVoteData>? votes)
    {
        return votes == null ? [] : [.. votes];
    }
    // Arcane-End

    public void Initialize()
    {
        _net.Disconnect += OnDisconnect; // Arcane
        _net.RegisterNetMessage<MsgRequestActivePolls>();
        _net.RegisterNetMessage<MsgActivePollsResponse>(HandleActivePollsResponse);
        _net.RegisterNetMessage<MsgRequestPollDetails>();
        _net.RegisterNetMessage<MsgPollDetailsResponse>(HandlePollDetailsResponse);
        _net.RegisterNetMessage<MsgCastPollVote>();
        _net.RegisterNetMessage<MsgRemovePollVote>();
        _net.RegisterNetMessage<MsgPollVoteResponse>(HandlePollVoteResponse);
        _net.RegisterNetMessage<MsgPollUpdated>(HandlePollUpdated);
        _net.RegisterNetMessage<MsgPollClosed>(HandlePollClosed);
    }

    public void RequestActivePolls()
    {
        var msg = new MsgRequestActivePolls();
        _net.ClientSendMessage(msg);
    }

    public void RequestPollDetails(int pollId)
    {
        var msg = new MsgRequestPollDetails { PollId = pollId };
        _net.ClientSendMessage(msg);
    }

    public void CastVote(int pollId, int optionId)
    {
        if (!_playerVotes.ContainsKey(pollId))
            _playerVotes[pollId] = [];

        if (_activePolls.TryGetValue(pollId, out var poll) && !poll.AllowMultipleChoices)
            _playerVotes[pollId].Clear();

        if (!_playerVotes[pollId].Any(v => v.OptionId == optionId))
        {
            _playerVotes[pollId].Add(new PollVoteData
            {
                PollId = pollId,
                OptionId = optionId,
                VotedAt = DateTime.UtcNow
            });
        }

        var msg = new MsgCastPollVote
        {
            PollId = pollId,
            OptionId = optionId
        };
        _net.ClientSendMessage(msg);
    }

    public void RemoveVote(int pollId, int optionId)
    {
        if (_playerVotes.TryGetValue(pollId, out var value))
            value.RemoveAll(v => v.OptionId == optionId);

        var msg = new MsgRemovePollVote
        {
            PollId = pollId,
            OptionId = optionId
        };

        _net.ClientSendMessage(msg);
    }

    public List<PollVoteData> GetPlayerVotes(int pollId)
    {
        return _playerVotes.TryGetValue(pollId, out var votes) ? votes : [];
    }

    public bool HasVotedForOption(int pollId, int optionId)
    {
        if (!_playerVotes.TryGetValue(pollId, out var votes))
            return false;

        return votes.Any(v => v.OptionId == optionId);
    }

    private void HandleActivePollsResponse(MsgActivePollsResponse msg)
    {
        // Arcane-Start
        foreach (var poll in msg.Polls)
            PreserveSeenCount(poll);
        // Arcane-End
        _activePolls.Clear();
        // Arcane-Start: apply batched server-confirmed player votes and option counts
        _playerVotes.Clear();
        _confirmedPlayerVotes.Clear();
        _confirmedOptionCounts.Clear();
        // Arcane-End

        foreach (var poll in msg.Polls)
        {
            _activePolls[poll.PollId] = poll;
            // Arcane-Start
            _playerVotes[poll.PollId] = [];
            _confirmedPlayerVotes[poll.PollId] = [];
            SaveConfirmedCounts(poll);
            // Arcane-End
        }

        // Arcane-Start
        foreach (var vote in msg.PlayerVotes)
        {
            if (!_playerVotes.TryGetValue(vote.PollId, out var list))
            {
                list = [];
                _playerVotes[vote.PollId] = list;
            }

            list.Add(vote);
        }

        foreach (var (pollId, list) in _playerVotes)
            _confirmedPlayerVotes[pollId] = CloneVotes(list);
        // Arcane-End

        OnActivePollsUpdated?.Invoke(msg.Polls);
        SeenPollIdsReceived?.Invoke(msg.SeenPollIds); // Arcane
    }

    private void HandlePollDetailsResponse(MsgPollDetailsResponse msg)
    {
        if (msg.Poll != null)
        {
            _activePolls[msg.Poll.PollId] = PreserveSeenCount(msg.Poll); // Arcane-Edit
            _playerVotes[msg.Poll.PollId] = msg.PlayerVotes;
            // Arcane-Start
            _confirmedPlayerVotes[msg.Poll.PollId] = CloneVotes(msg.PlayerVotes);
            SaveConfirmedCounts(msg.Poll);
            // Arcane-End

            OnPollDetailsReceived?.Invoke(msg.Poll, msg.PlayerVotes);
        }
    }

    private void HandlePollVoteResponse(MsgPollVoteResponse msg)
    {
        // Arcane-Start: update confirmed player votes strictly from server-authoritative data, never from optimistic state
        if (msg.PollId != 0 && msg.PlayerVotes != null)
        {
            _confirmedPlayerVotes[msg.PollId] = CloneVotes(msg.PlayerVotes);
            _playerVotes[msg.PollId] = CloneVotes(msg.PlayerVotes);
        }
        // Arcane-End

        if (msg.Success && msg.UpdatedPoll != null)
        {
            _activePolls[msg.UpdatedPoll.PollId] = PreserveSeenCount(msg.UpdatedPoll); // Arcane-Edit
            SaveConfirmedCounts(msg.UpdatedPoll); // Arcane
        }
        // Arcane-Start: roll back optimistic selection and counts when server rejects or rate-limits a vote
        else if (!msg.Success && msg.PollId != 0 && _activePolls.TryGetValue(msg.PollId, out var poll))
        {
            var restoredVotes = _confirmedPlayerVotes.TryGetValue(msg.PollId, out var confirmed)
                ? CloneVotes(confirmed)
                : [];
            _playerVotes[msg.PollId] = restoredVotes;

            if (_confirmedOptionCounts.TryGetValue(msg.PollId, out var counts))
            {
                foreach (var option in poll.Options)
                {
                    if (counts.TryGetValue(option.OptionId, out var count))
                        option.VoteCount = count;
                }
            }

            OnPollDetailsReceived?.Invoke(poll, restoredVotes);
        }
        // Arcane-End

        OnVoteResponse?.Invoke(msg.Success, msg.ErrorMessage);
    }

    private void HandlePollUpdated(MsgPollUpdated msg)
    {
        _activePolls[msg.Poll.PollId] = PreserveSeenCount(msg.Poll); // Arcane-Edit
        SaveConfirmedCounts(msg.Poll); // Arcane
        OnPollUpdated?.Invoke(msg.Poll);
    }

    private void HandlePollClosed(MsgPollClosed msg)
    {
        if (_activePolls.TryGetValue(msg.PollId, out var value))
            value.Active = false;

        OnPollClosed?.Invoke(msg.PollId);
    }
}
