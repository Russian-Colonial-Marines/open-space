using Content.Arcane.Shared.PdaMessenger;
using Robust.Shared.Input;

namespace Content.Arcane.Client.PdaMessenger;

public sealed partial class PdaMessengerUiFragment
{
    // Reveal is local to the current account and conversation. Edits do not reveal new text or attachments.
    private readonly Dictionary<int, (string Text, Guid? Attachment)> _revealedBlockedMessages = new();

    private bool IsBlockedMessage(PdaMessengerMessage message)
        => message.SenderId != null && _state?.BlockedUserIds.Contains(message.SenderId) == true;

    private bool IsBlockedMessageRevealed(PdaMessengerMessage message)
        => _revealedBlockedMessages.TryGetValue(message.Id, out var shown) && shown == (message.Text, message.ImageId);

    private string QuoteText(PdaMessengerMessage message)
    {
        if (message.SenderId == null)
            return T("reply-missing");
        if (IsBlockedMessage(message))
            return T("blocked-message");
        return message.Text.Length == 0 ? Loc.GetString("pda-messenger-image") : message.Text;
    }

    private void RefreshBlockedPresentation(PdaMessengerUiState? previous, PdaMessengerUiState state)
    {
        if (previous == null || previous.Self?.UserId != state.Self?.UserId ||
            previous.ActiveConversationId != state.ActiveConversationId ||
            !previous.BlockedUserIds.SetEquals(state.BlockedUserIds))
        {
            if (previous != null && !previous.BlockedUserIds.SetEquals(state.BlockedUserIds))
            {
                ClosePopup();
                // The personal profile itself shows identity and controls, not messages or media.
                // Keep it open for its Unblock action, but purge every other auxiliary display.
                if (!_isPersonalProfile || previous.Self?.UserId != state.Self?.UserId ||
                    previous.ActiveConversationId != state.ActiveConversationId)
                    CloseAux();
            }

            _revealedBlockedMessages.Clear();
            _messageRows.Clear();
            _drawnHistory = default;
        }
    }

    private void ToggleBlockedMessage(PdaMessengerMessage clicked)
    {
        if (_state is not { } state || state.ActiveConversationId != GetConversationId() ||
            ChatSearchInput.Text.Trim().Length != 0)
            return;

        var message = state.ActiveMessages.Find(message => message.Id == clicked.Id &&
            message.SenderId == clicked.SenderId && message.Text == clicked.Text && message.ImageId == clicked.ImageId);
        if (!IsBlockedMessage(message))
            return;

        if (IsBlockedMessageRevealed(message))
            _revealedBlockedMessages.Remove(message.Id);
        else
            _revealedBlockedMessages[message.Id] = (message.Text, message.ImageId);

        RebuildMessageList(state.ActiveMessages, state.Self?.UserId, scrollToBottom: false);
    }

    private Control BuildBlockedMessage(PdaMessengerMessage message)
    {
        var row = new BoxContainer { Orientation = LayoutOrientation.Horizontal, HorizontalExpand = true };
        var button = new ContainerButton
        {
            MaxWidth = 310,
            StyleBoxOverride = _incomingBubbleBox,
            ToolTip = T("reveal-blocked-message"),
            CanKeyboardFocus = true,
        };
        var text = new RichTextLabel { ModulateSelfOverride = _palette.FgMuted, MouseFilter = MouseFilterMode.Ignore };
        text.SetMessage(T("blocked-message"));
        button.AddChild(text);
        button.OnPressed += _ => ToggleBlockedMessage(message);
        button.OnKeyBindDown += args =>
        {
            if (args.Function != EngineKeyFunctions.TextSubmit || !button.HasKeyboardFocus())
                return;
            args.Handle();
            ToggleBlockedMessage(message);
        };
        row.AddChild(button);
        row.AddChild(new Control { HorizontalExpand = true, MinWidth = 42 });
        return row;
    }
}
