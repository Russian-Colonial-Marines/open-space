// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Linq;
using Content.Client.UserInterface.Controls;
using Content.Goobstation.Shared.Polls;

namespace Content.Goobstation.Client.Polls.UI;

[GenerateTypedNameReferences]
public sealed partial class PollVotingWindow : FancyWindow
{
    [Dependency] private PollManager _pollManager = default!;

    public PollVotingWindow()
    {
        RobustXamlLoader.Load(this);
        IoCManager.InjectDependencies(this);

        RefreshButton.OnPressed += _ => RefreshPolls();

        _pollManager.OnActivePollsUpdated += HandlePollsUpdated;
        _pollManager.OnPollUpdated += HandlePollUpdated;
        _pollManager.OnPollClosed += HandlePollClosed;
        _pollManager.OnVoteResponse += HandleVoteResponse;
        _pollManager.OnPollDetailsReceived += HandlePollDetailsReceived;
        _pollManager.SeenCountChanged += HandleSeenCountChanged; // Arcane

        RefreshPolls();
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);

        if (disposing)
        {
            _pollManager.OnActivePollsUpdated -= HandlePollsUpdated;
            _pollManager.OnPollUpdated -= HandlePollUpdated;
            _pollManager.OnPollClosed -= HandlePollClosed;
            _pollManager.OnVoteResponse -= HandleVoteResponse;
            _pollManager.OnPollDetailsReceived -= HandlePollDetailsReceived;
            _pollManager.SeenCountChanged -= HandleSeenCountChanged; // Arcane
        }
    }

    private void RefreshPolls()
    {
        SetStatus("poll-voting-window-loading"); // Open-Space-Edit: resolve again on language change
        _pollManager.RequestActivePolls();
    }

    private void HandlePollsUpdated(List<PollData> polls)
    {
        PollsList.RemoveAllChildren();

        if (polls.Count == 0)
        {
            SetStatus("os-community-poll-empty"); // Open-Space-Edit: empty active and closed list
            return;
        }

        // Open-Space-Edit-Start: count the actual cards after building the list; use one expiry boundary to sort.
        var now = DateTime.UtcNow;
        var sortedPolls = polls.OrderBy(p =>
        {
            if (!p.Active || p.EndTime <= now)
            // Open-Space-Edit-End
                return 3;

            if (!p.EndTime.HasValue)
                return 2;

            return 1;
        })
        .ThenBy(p => p.EndTime ?? DateTime.MaxValue)
        .ThenBy(p => p.PollId);
        foreach (var poll in sortedPolls)
        {
            /* // Arcane-Edit-Start: Player votes are batched in MsgActivePollsResponse
            _pollManager.RequestPollDetails(poll.PollId);
            */ // Arcane-Edit-End
            var pollControl = new PollControl(poll, _pollManager);
            PollsList.AddChild(pollControl);
            // Arcane-Start
            if (IsOpen)
                _pollManager.NotifyPollDisplayed(poll.PollId);
            // Arcane-End
        }
        SetSummary(); // Open-Space
    }

    private void HandlePollUpdated(PollData poll)
    {
        foreach (var child in PollsList.Children)
        {
            if (child is PollControl pollControl && pollControl.PollId == poll.PollId)
            {
                var votes = _pollManager.GetPlayerVotes(poll.PollId);
                pollControl.UpdateWithNewData(poll, votes);
                pollControl.EnableVoting();
                RefreshVisibleSummary(); // Open-Space
                break;
            }
        }
    }

    private void HandlePollClosed(int pollId)
    {
        foreach (var child in PollsList.Children)
        {
            if (child is PollControl pollControl && pollControl.PollId == pollId)
            {
                pollControl.MarkClosed();
                RefreshVisibleSummary(); // Open-Space
                break;
            }
        }
    }

    // Arcane-Start
    private void HandleSeenCountChanged(int pollId, int count)
    {
        foreach (var child in PollsList.Children)
        {
            if (child is PollControl poll && poll.PollId == pollId)
            {
                poll.UpdateSeenCount(count);
                break;
            }
        }
    }
    // Arcane-End

    private void HandleVoteResponse(bool success, string? error)
    {
        if (!success && error != null)
        {
            SetStatus("poll-voting-window-error", ("error", error)); // Open-Space-Edit: preserve the translated status

            foreach (var child in PollsList.Children)
            {
                if (child is PollControl pollControl)
                    pollControl.EnableVoting();
            }
        }
    }

    private void HandlePollDetailsReceived(PollData poll, List<PollVoteData> votes)
    {
        foreach (var child in PollsList.Children)
        {
            if (child is PollControl pollControl && pollControl.PollId == poll.PollId)
            {
                pollControl.UpdateWithNewData(poll, votes);
                pollControl.EnableVoting();
                RefreshVisibleSummary(); // Open-Space
                break;
            }
        }
    }
}

public sealed partial class PollControl : BoxContainer // Open-Space-Edit: partial for owner-local presentation
{
    private readonly PollManager _pollManager;
    private PollData _poll;
    private List<PollVoteData> _playerVotes = [];
    private readonly Dictionary<int, CheckBox> _optionCheckBoxes = [];
    private readonly Dictionary<int, Button> _optionButtons = [];
    private bool _isVoting;
    private Label _seenLabel = default!; // Arcane

    public int PollId => _poll.PollId;

    public PollControl(PollData poll, PollManager pollManager)
    {
        _poll = poll;
        _pollManager = pollManager;
        _playerVotes = _pollManager.GetPlayerVotes(_poll.PollId);

        Orientation = LayoutOrientation.Vertical;
        SeparationOverride = 0;

        BuildUI();
    }

    private void BuildUI()
    {
        // Open-Space-Edit-Start: keep visual layout separate from the existing voting handlers.
        var container = CreateCard();
        // Open-Space-Edit-End

        var totalVotes = _poll.Options.Sum(o => o.VoteCount);
        var optionsContainer = new BoxContainer
        {
            Orientation = LayoutOrientation.Vertical,
            SeparationOverride = 3 // Open-Space-Edit: 8 > 3
        };
        container.AddChild(optionsContainer);

        if (_poll.AllowMultipleChoices)
        {
            foreach (var option in _poll.Options.OrderBy(o => o.DisplayOrder))
            {
                var optionBox = CreateOptionControl(option, totalVotes, true);
                optionsContainer.AddChild(optionBox);
            }
        }
        else
        {
            var buttonGroup = new ButtonGroup();

            foreach (var option in _poll.Options.OrderBy(o => o.DisplayOrder))
            {
                var optionBox = CreateOptionControl(option, totalVotes, false, buttonGroup);
                optionsContainer.AddChild(optionBox);
            }
        }
    }

    private PanelContainer CreateOptionControl(PollOptionData option, int totalVotes, bool isMultiChoice, ButtonGroup? buttonGroup = null)
    {
        var hasVoted = _playerVotes.Any(v => v.OptionId == option.OptionId);
        var percentage = totalVotes > 0 ? (option.VoteCount * 100.0f / totalVotes) : 0;

        // Open-Space-Edit-Start: render results first and align the action at the right edge.
        var optionContainer = CreateResultRow(option, percentage, out var optionPanel);
        // Open-Space-Edit-End

        var now = DateTime.UtcNow;
        var isClosed = IsClosedAt(now); // Open-Space-Edit: share the expiry boundary with the status badge.

        if (!isClosed)
        {
            Control voteControl;
            if (isMultiChoice)
            {
                var checkbox = new CheckBox
                {
                    // Open-Space-Start
                    Text = Loc.GetString(hasVoted ? "os-community-poll-withdraw" : "os-community-poll-vote"),
                    MinWidth = 116,
                    // Open-Space-End
                    Pressed = hasVoted,
                    VerticalAlignment = Control.VAlignment.Center
                };

                var optionId = option.OptionId;
                checkbox.OnToggled += args =>
                {
                    if (!CanSubmitVote()) // Open-Space-Edit: revalidate the deadline when clipped or stale controls are clicked.
                        return;

                    _isVoting = true;

                    if (args.Pressed)
                    {
                        var opt = _poll.Options.FirstOrDefault(o => o.OptionId == optionId);
                        if (opt != null)
                            opt.VoteCount++;
                    }
                    else
                    {
                        var opt = _poll.Options.FirstOrDefault(o => o.OptionId == optionId);
                        if (opt?.VoteCount > 0)
                            opt.VoteCount--;
                    }

                    if (args.Pressed)
                        _pollManager.CastVote(_poll.PollId, optionId);
                    else
                        _pollManager.RemoveVote(_poll.PollId, optionId);

                    _playerVotes = _pollManager.GetPlayerVotes(_poll.PollId);
                    RebuildUIOptimistically();
                };

                _optionCheckBoxes[option.OptionId] = checkbox;
                voteControl = checkbox;
            }
            else
            {
                var button = new Button
                {
                    // Open-Space-Edit-Start: single-choice votes can be changed but not withdrawn.
                    Text = Loc.GetString(hasVoted ? "os-community-poll-selected" : "os-community-poll-vote"),
                    StyleClasses = { hasVoted ? "ButtonColorCentralCommandDepartment" : "ButtonColorCommandDepartment" },
                    // Open-Space-Edit-End
                    ToggleMode = true,
                    Pressed = hasVoted,
                    Group = buttonGroup,
                    MinWidth = 116, // Open-Space-Edit: 60 > 116 for Russian and English captions
                    VerticalAlignment = VAlignment.Center
                };

                var optionId = option.OptionId;
                button.OnPressed += _ =>
                {
                    if (!CanSubmitVote()) // Open-Space-Edit: revalidate the deadline when clipped or stale controls are clicked.
                        return;

                    var alreadyVoted = _playerVotes.Any(v => v.OptionId == optionId);
                    if (alreadyVoted)
                        return;

                    _isVoting = true;

                    foreach (var prevVote in _playerVotes.ToList())
                    {
                        var opt = _poll.Options.FirstOrDefault(o => o.OptionId == prevVote.OptionId);
                        if (opt?.VoteCount > 0)
                            opt.VoteCount--;
                    }

                    var newOpt = _poll.Options.FirstOrDefault(o => o.OptionId == optionId);
                    if (newOpt != null)
                        newOpt.VoteCount++;

                    _pollManager.CastVote(_poll.PollId, optionId);

                    _playerVotes = _pollManager.GetPlayerVotes(_poll.PollId);
                    RebuildUIOptimistically();
                };

                _optionButtons[option.OptionId] = button;
                voteControl = button;
            }
            optionContainer.AddChild(voteControl);
        }
        // Open-Space-Start: show the player's original choice after voting closes.
        else if (hasVoted)
            optionContainer.AddChild(MetaLabel(Loc.GetString("os-community-poll-selected")));
        // Open-Space-End

        // Open-Space-Edit-Start: CreateResultRow already added the text, count and bar before the action.
        return optionPanel;
        // Open-Space-Edit-End
    }

    public void UpdatePoll(PollData poll)
    {
        _poll = poll;
        RemoveAllChildren();
        _optionCheckBoxes.Clear();
        _optionButtons.Clear();
        _isVoting = false;
        BuildUI();
    }

    // Arcane-Start
    public void UpdateSeenCount(int count)
    {
        _poll.SeenCount = Math.Max(_poll.SeenCount, count);
        _seenLabel.Text = Loc.GetString("os-community-poll-views", ("count", _poll.SeenCount)); // Open-Space-Edit: seen-by > compact view count
    }
    // Arcane-End

    public void UpdateWithNewData(PollData poll, List<PollVoteData> votes)
    {
        _poll = poll;
        _playerVotes = votes;
        RemoveAllChildren();
        _optionCheckBoxes.Clear();
        _optionButtons.Clear();
        _isVoting = false;
        BuildUI();
    }

    public void MarkClosed()
    {
        _poll.Active = false;
        RemoveAllChildren();
        _optionCheckBoxes.Clear();
        _optionButtons.Clear();
        BuildUI();
        DisableAllControls();
    }

    public void EnableVoting()
    {
        _isVoting = false;
        foreach (var checkbox in _optionCheckBoxes.Values)
            checkbox.Disabled = false;

        foreach (var button in _optionButtons.Values)
            button.Disabled = false;
    }

    private void DisableAllControls()
    {
        foreach (var checkbox in _optionCheckBoxes.Values)
            checkbox.Disabled = true;

        foreach (var button in _optionButtons.Values)
            button.Disabled = true;
    }

    private void RebuildUIOptimistically()
    {
        RemoveAllChildren();
        _optionCheckBoxes.Clear();
        _optionButtons.Clear();
        BuildUI();
        DisableAllControls();
    }
}
