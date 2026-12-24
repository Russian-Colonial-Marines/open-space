using System.Linq;
using Content.Arcane.Shared.PdaMessenger;
using Robust.Shared.Input;

namespace Content.Arcane.Client.PdaMessenger;

public sealed partial class PdaMessengerUiFragment
{
    private const string SelectionIconRoot = "/Textures/Interface/Nano/Monotone/monotone_checkbox_";
    private const string SelectMessageIcon = SelectionIconRoot + "unchecked.svg.96dpi.png";
    private const string SelectedMessageIcon = SelectionIconRoot + "checked.svg.96dpi.png";

    private readonly HashSet<int> _selectedMessageIds = new();
    private (string Account, string Conversation)? _messageSelectionScope;

    private (string Account, string Conversation)? GetMessageSelectionScope()
    {
        if (!IsInsideTree || !MainPane.Visible || !ActiveChatPane.Visible || CurrentForward?.Pending != null ||
            _state is not { Status: PdaMessengerStatus.Connected, Self: { } self, ActiveConversationId: { } conversation } ||
            GetConversationId() != conversation)
            return null;

        return (self.UserId, conversation);
    }

    private bool CanSelectMessage(PdaMessengerMessage message)
    {
        if (GetMessageSelectionScope() == null)
            return false;

        var current = FindCurrentMessage(message.Id);
        return current.SenderId == message.SenderId && IsSelectableMessage(current, ChatSearchInput.Text.Trim());
    }

    private bool IsSelectableMessage(PdaMessengerMessage message, string search) =>
        message.SenderId != null && message.GroupMembersAdded == null && !IsBlockedMessage(message) &&
        (search.Length == 0 || message.Text.Contains(search, StringComparison.CurrentCultureIgnoreCase));

    private void BeginMessageSelection(PdaMessengerMessage message)
    {
        if (GetMessageSelectionScope() is not { } scope || !CanSelectMessage(message))
            return;

        _messageSelectionScope = scope;
        _selectedMessageIds.Clear();
        _selectedMessageIds.Add(message.Id);
        RefreshMessageSelectionRows();
        SelectionCancelButton.GrabKeyboardFocus();
    }

    private void ToggleSelectedMessage(PdaMessengerMessage message)
    {
        if (_messageSelectionScope is not { } scope || GetMessageSelectionScope() != scope || !CanSelectMessage(message))
            return;

        if (!_selectedMessageIds.Add(message.Id))
            _selectedMessageIds.Remove(message.Id);
        RefreshMessageSelectionRows();
    }

    private void ClearMessageSelection()
    {
        _messageSelectionScope = null;
        _selectedMessageIds.Clear();
        MessageSelectionBar.Visible = false;
        MessageComposerPane.Visible = true;
    }

    private void EndMessageSelection()
    {
        if (_messageSelectionScope == null)
            return;

        ClearMessageSelection();
        RefreshMessageSelectionRows();
    }

    private void RefreshMessageSelectionRows()
    {
        if (_state is { } state)
            RebuildMessageList(state.ActiveConversationId == GetConversationId()
                ? state.ActiveMessages
                : Array.Empty<PdaMessengerMessage>(), state.Self?.UserId, scrollToBottom: false);
    }

    private void WireMessageSelection()
    {
        WireSelectionButton(SelectionCopyButton, CopySelectedMessages);
        WireSelectionButton(SelectionCancelButton, EndMessageSelection);
        ChatSearchInput.OnKeyBindDown += HandleMessageSelectionEscape;
        OnKeyBindDown += HandleMessageSelectionEscape;
    }

    private void WireSelectionButton(BaseButton button, Action action)
    {
        button.CanKeyboardFocus = true;
        button.KeyboardFocusOnClick = true;
        button.OnPressed += _ => action();
        button.OnKeyBindDown += args =>
        {
            HandleMessageSelectionEscape(args);
            if (!args.Handled && args.Function == EngineKeyFunctions.TextSubmit &&
                button.HasKeyboardFocus() && !button.Disabled)
            {
                args.Handle();
                action();
            }
        };
    }

    private void HandleMessageSelectionEscape(GUIBoundKeyEventArgs args)
    {
        if (args.Function != EngineKeyFunctions.CloseModals || _messageSelectionScope == null)
            return;

        args.Handle();
        EndMessageSelection();
    }

    private void RefreshMessageSelection(IReadOnlyList<PdaMessengerMessage> visibleMessages, string search)
    {
        if (_messageSelectionScope == null)
            return;

        if (_messageSelectionScope != GetMessageSelectionScope())
        {
            ClearMessageSelection();
            return;
        }

        // Revoke deleted, blocked or no longer displayed messages as soon as the history updates.
        var eligible = new HashSet<int>();
        var hasText = false;
        foreach (var post in visibleMessages)
        {
            if (!_selectedMessageIds.Contains(post.Id) || !IsSelectableMessage(post, search))
                continue;

            eligible.Add(post.Id);
            hasText |= !string.IsNullOrWhiteSpace(post.Text);
        }

        _selectedMessageIds.IntersectWith(eligible);
        MessageSelectionBar.Visible = true;
        MessageComposerPane.Visible = false;
        MessageSelectionCount.Text = Loc.GetString("pda-messenger-ui-message-selection-count",
            ("count", _selectedMessageIds.Count));
        MessageSelectionCount.FontColorOverride = _palette.Fg;
        SelectionCopyButton.Text = T("copy-text");
        SelectionCopyButton.Disabled = !hasText;
        SelectionCopyButton.ToolTip = hasText ? T("copy-text") : T("message-selection-no-text");
        SelectionCancelButton.Text = T("message-selection-cancel");
        SelectionCancelButton.ToolTip = T("message-selection-cancel-hint");
        SelectionCopyButton.StyleBoxOverride = SelectionCancelButton.StyleBoxOverride = _toolbarNormal;
        SelectionCopyButton.Label.FontColorOverride = hasText ? _palette.Fg : _palette.FgMuted;
        SelectionCancelButton.Label.FontColorOverride = _palette.Fg;
    }

    private void CopySelectedMessages()
    {
        var plainText = GetSelectedMessageText();
        if (plainText.Length != 0)
            IoCManager.Resolve<IClipboardManager>().SetText(plainText);

        EndMessageSelection();
    }

    /// <summary>
    /// Builds the clipboard text from the current authorized conversation snapshot.
    /// </summary>
    internal string GetSelectedMessageText()
    {
        if (_messageSelectionScope is not { } scope || GetMessageSelectionScope() != scope || _state is not { } state)
            return string.Empty;

        // Take current bodies in the displayed order, not the order in which the user clicked them.
        var search = ChatSearchInput.Text.Trim();
        return string.Join("\n\n", state.ActiveMessages
            .Where(post => _selectedMessageIds.Contains(post.Id) && IsSelectableMessage(post, search) &&
                !string.IsNullOrWhiteSpace(post.Text))
            .Select(post => post.Text));
    }

    private void UpdateMessageSelectionMark(Control row, PdaMessengerMessage message, string search)
    {
        var mark = row.Children.OfType<MessageSelectionMark>().FirstOrDefault();
        if (_messageSelectionScope == null || !IsSelectableMessage(message, search))
        {
            mark?.Orphan();
            return;
        }

        if (mark == null)
        {
            mark = new MessageSelectionMark(message.Id);
            WireSelectionButton(mark, () => ToggleSelectedMessage(message));
            row.AddChild(mark);
            mark.SetPositionFirst();
        }

        var selected = _selectedMessageIds.Contains(message.Id);
        mark.StyleBoxOverride = selected ? _toolbarHover : _toolbarNormal;
        mark.ToolTip = T(selected ? "message-selection-unmark" : "message-selection-select");
        mark.Glyph.TexturePath = selected ? SelectedMessageIcon : SelectMessageIcon;
        mark.Glyph.ModulateSelfOverride = _palette.Fg;
    }

    private sealed class MessageSelectionMark : ContainerButton
    {
        public readonly TextureRect Glyph = new()
        {
            SetSize = new Vector2(16),
            Stretch = TextureRect.StretchMode.KeepAspectCentered,
            MouseFilter = MouseFilterMode.Ignore,
        };

        public MessageSelectionMark(int messageId)
        {
            Name = "NanoMaxSelectionMark-" + messageId;
            MinSize = new Vector2(24);
            Margin = new Thickness(0, 0, 5, 0);
            VerticalAlignment = VAlignment.Center;
            AddChild(Glyph);
        }
    }
}
