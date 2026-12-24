using Content.Arcane.Shared.PdaMessenger;

namespace Content.Arcane.Client.PdaMessenger;

public sealed partial class PdaMessengerUiFragment
{
    private readonly record struct QuotePreview(string? Author, string Snippet, Guid? Image, bool Available);
    private (int? Edit, int? Reply, QuotePreview? Quote, int Theme, int Culture, int Forward, string? Recipient)? _composerPresentation;

    private PdaMessengerMessage FindCurrentMessage(int id)
    {
        if (_state is not { ActiveConversationId: not null } state || state.ActiveConversationId != GetConversationId())
            return default;

        // The authorized active history is ordered by message ID. Do not keep a second quote history.
        var lo = 0;
        var hi = state.ActiveMessages.Count - 1;
        while (lo <= hi)
        {
            var mid = lo + ((hi - lo) >> 1);
            var message = state.ActiveMessages[mid];
            if (message.Id == id)
                return message;
            if (message.Id < id)
                lo = mid + 1;
            else
                hi = mid - 1;
        }

        return default;
    }

    private QuotePreview GetQuote(int messageId)
    {
        var message = FindCurrentMessage(messageId);
        if (string.IsNullOrEmpty(message.SenderId) || message.GroupMembersAdded != null)
            return new QuotePreview(null, T("reply-missing"), null, false);
        if (IsBlockedMessage(message))
            return new QuotePreview(null, T("blocked-message"), null, false);

        var author = _state?.Self is { } self && message.SenderId == self.UserId
            ? self.Name
            : _state?.ActiveParticipants.Find(contact => contact.UserId == message.SenderId).Name
              ?? message.FormerSenderName
              ?? Loc.GetString("pda-messenger-unknown-name");
        var snippet = string.IsNullOrWhiteSpace(message.Text)
            ? Loc.GetString("pda-messenger-image")
            : message.Text.Replace('\r', ' ').Replace('\n', ' ');
        return new QuotePreview(author, snippet, message.ImageId, true);
    }

    private bool CanSendReply(int? reply)
    {
        if (reply is not { } target)
            return true;

        var message = FindCurrentMessage(target);
        return !string.IsNullOrEmpty(message.SenderId) && message.GroupMembersAdded == null && !IsBlockedMessage(message);
    }

    private Control BuildQuote(QuotePreview quote, bool composing = false)
    {
        var background = Color.InterpolateBetween(_palette.ItemBg, _palette.Fg, 0.12f);
        var accent = Color.InterpolateBetween(_palette.NavBorder, _palette.Fg, 0.5f);
        var pane = new PanelContainer
        {
            Name = "NanoMaxQuote",
            HorizontalExpand = true,
            MouseFilter = MouseFilterMode.Ignore,
            PanelOverride = new StyleBoxFlat
            {
                BackgroundColor = background,
                BorderColor = accent,
                BorderThickness = new Thickness(3, 0, 0, 0),
                ContentMarginLeftOverride = 6,
                ContentMarginRightOverride = 5,
                ContentMarginTopOverride = 4,
                ContentMarginBottomOverride = 4,
            },
        };
        var row = new BoxContainer { Orientation = LayoutOrientation.Horizontal, SeparationOverride = 6, MouseFilter = MouseFilterMode.Ignore };
        pane.AddChild(row);
        if (quote.Image is { } id)
        {
            var thumbnail = Thumbnail(id, 32, 32);
            thumbnail.Name = "NanoMaxQuoteThumbnail";
            thumbnail.HorizontalExpand = false;
            thumbnail.MouseFilter = MouseFilterMode.Ignore;
            row.AddChild(thumbnail);
        }

        var text = new BoxContainer { Orientation = LayoutOrientation.Vertical, HorizontalExpand = true, MouseFilter = MouseFilterMode.Ignore };
        if (quote.Author is { } name)
            text.AddChild(new Label
            {
                Name = "NanoMaxQuoteAuthor",
                Text = composing ? Loc.GetString("pda-messenger-ui-reply-to", ("name", name)) : name,
                FontColorOverride = _palette.Fg,
                ClipText = true,
            });
        text.AddChild(new Label
        {
            Name = "NanoMaxQuoteSnippet",
            Text = quote.Snippet,
            FontColorOverride = quote.Available ? _palette.Fg : _palette.FgMuted,
            ClipText = true,
        });
        row.AddChild(text);
        return pane;
    }

    private void UpdateComposerContext()
    {
        QuotePreview? quote = _reply is { } reply ? GetQuote(reply) : null;
        var forward = CurrentForward;
        var presentation = (_edit, _reply, quote, _themeRevision, _cultureRevision, _forwardRevision, _recipientId);
        if (_composerPresentation != presentation)
        {
            _composerPresentation = presentation;
            ComposerContextRow.Visible = quote != null || _edit != null || forward != null;
            ComposerContextContent.RemoveAllChildren();
            if (forward != null)
                ComposerContextContent.AddChild(BuildForwardComposer(forward));
            else if (quote is { } preview)
                ComposerContextContent.AddChild(BuildQuote(preview, composing: true));
            else if (_edit != null)
                ComposerContextContent.AddChild(new Label { Text = T("editing"), FontColorOverride = _palette.Fg, ClipText = true });
            ComposerContext.ToolTip = T(forward == null ? "cancel-compose" : "cancel-forward");
            ComposerContext.Disabled = forward?.Pending != null;
        }

        UpdateComposerState();
    }
}
