using System.Linq;
using Content.Arcane.Shared.PdaMessenger;

namespace Content.Arcane.Client.PdaMessenger;

public sealed partial class PdaMessengerUiFragment
{
    private sealed record ForwardDraft(string SourceConversation, int MessageId, string SourceSender,
        int SourceContentRevision, QuotePreview Preview)
    {
        public string? Recipient;
        public string Search = string.Empty;
        public bool HideAuthor;
        public bool Failed;
        public Guid? Pending;
        public string? SentComment;
        public string? SentConversation;
    }

    private ForwardDraft? _forwardDraft;
    private int _forwardRevision;
    private ForwardDraft? CurrentForward => _forwardDraft is { Recipient: not null } draft
        && draft.Recipient == _recipientId ? draft : null;

    private void ShowForward(int messageId)
    {
        if (GetConversationId() is not { } conversation || GetQuote(messageId) is not { Available: true } quote ||
            _forwardDraft?.Pending != null)
            return;

        var source = FindCurrentMessage(messageId);
        if (source.Forwarded)
            quote = quote with { Author = source.ForwardedAuthor };
        ShowForwardPicker(new ForwardDraft(conversation, messageId, source.SenderId, source.ContentRevision, quote with { Image = null }));
    }

    private void ShowForwardPicker(ForwardDraft draft)
    {
        BeginAux(T("forward"), () => ShowForwardPicker(draft));
        var search = new LineEdit { Text = draft.Search, PlaceHolder = T("forward-search"), StyleBoxOverride = _lineEditBox, HorizontalExpand = true };
        AuxiliaryPane.AddChild(search);
        var list = ListArea();

        void Refresh()
        {
            list.RemoveAllChildren();
            if (_state is not { Self: { } self } state)
                return;
            var shown = new HashSet<string>();
            foreach (var contact in state.Conversations.Where(thread => thread.IsGroup || thread.Online).Select(thread => thread.Peer).Concat(state.Contacts))
            {
                if (contact.UserId == self.UserId || state.BlockedUserIds.Contains(contact.UserId) ||
                    !shown.Add(contact.UserId) || !MatchesSearch(contact, draft.Search.Trim()))
                    continue;
                var button = new Button
                {
                    Name = "NanoMaxForward-" + contact.UserId,
                    Text = contact.Name,
                    StyleBoxOverride = _rowNormalBox,
                    HorizontalExpand = true,
                    ClipText = true,
                };
                button.Label.FontColorOverride = _palette.Fg;
                button.OnPressed += _ =>
                {
                    if (!button.IsInsideTree || draft.Pending != null)
                        return;
                    CloseAux();
                    ResetComposition();
                    SelectPeer(contact);
                    draft.Recipient = contact.UserId;
                    _forwardDraft = draft;
                    InvalidateForward();
                    MessageInput.GrabKeyboardFocus();
                };
                list.AddChild(button);
            }

            if (list.ChildCount == 0)
                list.AddChild(new Label { Text = T("forward-no-recipients"), FontColorOverride = _palette.FgMuted, ClipText = true });
        }

        search.OnTextChanged += _ =>
        {
            draft.Search = search.Text;
            Refresh();
        };
        Refresh();
    }

    private Control BuildForwardComposer(ForwardDraft draft)
    {
        var stack = new BoxContainer { Orientation = LayoutOrientation.Vertical, SeparationOverride = 3, HorizontalExpand = true };
        var headline = draft.Failed || draft.HideAuthor || draft.Preview.Author == null
            ? T("forwarded")
            : Loc.GetString("pda-messenger-ui-forwarded-with-author", ("name", draft.Preview.Author));
        var snippet = draft.Failed ? T("forward-failed") : draft.Preview.Snippet;
        stack.AddChild(BuildQuote(new QuotePreview(headline, snippet, null, !draft.Failed)));
        if (draft.Failed)
            return stack;

        var actions = new BoxContainer { Orientation = LayoutOrientation.Horizontal, SeparationOverride = 4 };
        stack.AddChild(actions);
        var change = ActionButton("forward-change-recipient", () => ShowForwardPicker(draft), clipText: false);
        change.Disabled = draft.Pending != null;
        actions.AddChild(change);
        if (draft.Preview.Author != null)
        {
            var hide = new CheckBox { Text = T("forward-hide-author"), Pressed = draft.HideAuthor, Disabled = draft.Pending != null };
            hide.OnToggled += args =>
            {
                draft.HideAuthor = args.Pressed;
                InvalidateForward();
            };
            actions.AddChild(hide);
        }
        return stack;
    }

    private void SubmitForward(ForwardDraft draft, string text)
    {
        if (draft.Recipient is not { } recipient || draft.Pending != null || draft.Failed)
            return;

        var token = Guid.NewGuid();
        draft.SentComment = MessageInput.Text;
        draft.SentConversation = GetConversationId();
        draft.Pending = token;
        InvalidateForward();
        OnAction?.Invoke(new PdaMessengerForwardMessage(token, draft.SourceConversation, draft.MessageId, recipient, text,
            draft.HideAuthor, draft.SourceContentRevision));
    }

    internal void UpdateForward(PdaMessengerForwardResult result)
    {
        if (_forwardDraft is not { } draft || draft.Pending != result.RequestId)
            return;

        var unchanged = CurrentForward == draft && MessageInput.Text == draft.SentComment;
        draft.Pending = null;
        if (result.Accepted)
        {
            _forwardDraft = null;
            if (draft.SentConversation is { } id && _drafts.TryGetValue(id, out var saved) && saved == draft.SentComment)
                _drafts.Remove(id);

            if (unchanged)
                MessageInput.Clear();
        }
        else
        {
            // Access may have changed; never keep presenting the old source after a refusal.
            draft.Failed = true;
        }

        InvalidateForward();
    }

    private void CheckForwardVisibility(PdaMessengerUiState state)
    {
        if (_forwardDraft is not { } draft || draft.Failed)
            return;

        if (state.BlockedUserIds.Contains(draft.SourceSender) ||
            !state.Conversations.Any(thread => thread.ConversationId == draft.SourceConversation) ||
            state.ActiveConversationId == draft.SourceConversation && !state.ActiveMessages.Any(post => post.Id == draft.MessageId))
        {
            draft.Failed = true;
            InvalidateForward();
        }
    }

    private void CancelComposerContext()
    {
        if (CurrentForward is { } draft)
        {
            if (draft.Pending == null)
                ClearForward();
            return;
        }

        ResetComposition();
    }

    private void ClearForward()
    {
        _forwardDraft = null;
        InvalidateForward();
    }

    private void InvalidateForward()
    {
        _forwardRevision++;
        UpdateComposerContext();
    }

    private string ForwardingLabel(PdaMessengerMessage message) => message.ForwardedAuthor is { } author
        ? Loc.GetString("pda-messenger-ui-forwarded-with-author", ("name", author))
        : T("forwarded");
}
