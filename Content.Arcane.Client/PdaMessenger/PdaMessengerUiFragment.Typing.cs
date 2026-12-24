using System.Linq;
using Content.Arcane.Shared.PdaMessenger;
using Robust.Shared.Timing;

namespace Content.Arcane.Client.PdaMessenger;

public sealed partial class PdaMessengerUiFragment
{
    private static readonly TimeSpan TypingPulseInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan TypingDisplayTimeout = TimeSpan.FromSeconds(4);
    [Dependency] private IGameTiming _typingTiming = default!;

    private readonly Dictionary<string, (string Name, TimeSpan Expires)> _visibleTypers = new();
    private readonly List<string> _staleTypers = new();
    private (string User, string Conversation)? _typingContext;
    private (PdaMessengerUiState? State, string? Peer, bool Visible) _typingObservation;
    private (string Conversation, string Peer)? _typingSent;
    private TimeSpan _nextTypingPulse;
    private bool _typingResumePending;
    private int _typingLabelCulture;

    private (string User, string Conversation)? GetTypingContext()
    {
        if (_state is not { Status: PdaMessengerStatus.Connected, Self: { } self, ActiveConversationId: { } conversation } ||
            GetConversationId() != conversation || !ActiveChatPane.VisibleInTree)
            return null;

        return (self.UserId, conversation);
    }

    private void SyncTypingContext()
    {
        var observation = (_state, _recipientId, ActiveChatPane.VisibleInTree);
        if (observation == _typingObservation)
            return;
        _typingObservation = observation;

        var current = GetTypingContext();
        if (current == _typingContext)
            return;

        StopLocalTyping();
        _typingContext = current;
        _visibleTypers.Clear();
        RefreshTypingLabel();
    }

    private void OnTypingInputChanged()
    {
        SyncTypingContext();
        if (_typingContext is not { } context || _recipientId is not { } peer ||
            !MessageInput.HasKeyboardFocus() || !MessageInput.Editable || _edit != null ||
            string.IsNullOrWhiteSpace(MessageInput.Text))
        {
            StopLocalTyping();
            return;
        }

        var now = _typingTiming.RealTime;
        if (now < _nextTypingPulse)
        {
            if (_typingSent == null)
                _typingResumePending = true;
            return;
        }

        _typingResumePending = false;
        _typingSent = (context.Conversation, peer);
        _nextTypingPulse = now + TypingPulseInterval;
        OnAction?.Invoke(new PdaMessengerTypingRequest(context.Conversation, peer, true));
    }

    internal void StopLocalTyping()
    {
        _typingResumePending = false;
        if (_typingSent is not { } sent)
            return;

        _typingSent = null;
        OnAction?.Invoke(new PdaMessengerTypingRequest(sent.Conversation, sent.Peer, false));
    }

    internal void ReceiveTyping(PdaMessengerTypingUiMessage message)
    {
        SyncTypingContext();
        if (_typingContext != (message.Viewer, message.Conversation))
            return;

        if (message.Name is { } name && _state?.BlockedUserIds.Contains(message.Author) != true)
            _visibleTypers[message.Author] = (name, _typingTiming.RealTime + TypingDisplayTimeout);
        else
            _visibleTypers.Remove(message.Author);

        RefreshTypingLabel();
    }

    private void ResetTypingIndicators()
    {
        StopLocalTyping();
        _visibleTypers.Clear();
        _typingContext = null;
        _typingObservation = default;
        RefreshTypingLabel();
    }

    private void UpdateTypingFrame()
    {
        SyncTypingContext();
        if ((_typingSent != null || _typingResumePending) &&
            (!MessageInput.HasKeyboardFocus() || !MessageInput.Editable || _edit != null ||
             string.IsNullOrWhiteSpace(MessageInput.Text)))
            StopLocalTyping();
        else if (_typingResumePending && _typingTiming.RealTime >= _nextTypingPulse)
            OnTypingInputChanged();
        if (_visibleTypers.Count == 0)
            return;

        _staleTypers.Clear();
        foreach (var (author, entry) in _visibleTypers)
        {
            if (entry.Expires <= _typingTiming.RealTime || _state?.BlockedUserIds.Contains(author) == true)
                _staleTypers.Add(author);
        }

        foreach (var author in _staleTypers)
            _visibleTypers.Remove(author);

        if (_staleTypers.Count > 0 || _typingLabelCulture != _cultureRevision)
            RefreshTypingLabel();
    }

    private void RefreshTypingLabel()
    {
        _typingLabelCulture = _cultureRevision;
        TypingStatusLabel.Visible = _visibleTypers.Count > 0;
        ChatJobLabel.Visible = !TypingStatusLabel.Visible;
        TypingStatusLabel.FontColorOverride = _palette.FgMuted;
        TypingStatusLabel.Text = _visibleTypers.Count switch
        {
            0 => string.Empty,
            1 => Loc.GetString("pda-messenger-ui-typing-one", ("name", _visibleTypers.Values.First().Name)),
            2 => Loc.GetString("pda-messenger-ui-typing-many",
                ("names", string.Join(", ", _visibleTypers.Values.Select(entry => entry.Name).OrderBy(name => name)))),
            _ => Loc.GetString("pda-messenger-ui-typing-group", ("count", _visibleTypers.Count)),
        };
    }
}
