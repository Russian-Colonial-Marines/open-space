using System.Linq;
using Content.Arcane.Shared.PdaMessenger;

namespace Content.Arcane.Client.PdaMessenger;

public sealed partial class PdaMessengerUiFragment
{
    private sealed class GroupAddDraft
    {
        public readonly HashSet<string> Members = new(StringComparer.Ordinal);
        public string Search = string.Empty;
    }

    private void ShowGroupAdd(string groupId, GroupAddDraft draft)
    {
        if (!TryGetOwnedGroup(groupId, out var group) || _state is not { } state || state.ActiveConversationId != groupId)
        {
            ShowGroupInfo(groupId);
            return;
        }

        BeginAux(T("group-add-members"), () => ShowGroupAdd(groupId, draft), () => ShowGroupInfo(groupId), iconBack: true);
        var capacity = PdaMessengerConversation.MaxGroupSize - group.ParticipantCount;
        if (capacity <= 0)
        {
            AuxiliaryPane.AddChild(new Label { Text = T("group-full"), FontColorOverride = _palette.FgMuted });
            return;
        }

        var existing = state.ActiveParticipants.Select(contact => contact.UserId).ToHashSet(StringComparer.Ordinal);
        var contacts = state.Contacts.Where(contact => !existing.Contains(contact.UserId) &&
            !state.BlockedUserIds.Contains(contact.UserId)).ToArray();
        draft.Members.IntersectWith(contacts.Select(contact => contact.UserId));

        var search = new LineEdit
        {
            Text = draft.Search,
            PlaceHolder = T("group-search-members"),
            StyleBoxOverride = _lineEditBox,
        };
        AuxiliaryPane.AddChild(search);
        var capacityLabel = new Label
        {
            Text = Loc.GetString("pda-messenger-ui-group-add-capacity", ("count", capacity)),
            FontColorOverride = _palette.FgMuted,
        };
        AuxiliaryPane.AddChild(capacityLabel);
        var list = ListArea();
        var footer = new BoxContainer { SeparationOverride = 5, HorizontalAlignment = HAlignment.Right };
        footer.AddChild(ActionButton("group-edit-cancel", () => ShowGroupInfo(groupId), clipText: false));
        var submit = ActionButton("group-add-confirm", () =>
        {
            if (_state is not { Status: PdaMessengerStatus.Connected } || draft.Members.Count == 0 ||
                !TryGetOwnedGroup(groupId, out var latest) ||
                draft.Members.Count > PdaMessengerConversation.MaxGroupSize - latest.ParticipantCount)
                return;

            OnAction?.Invoke(new PdaMessengerAddGroupMembers(groupId, draft.Members.ToList()));
            ShowGroupInfo(groupId);
        }, clipText: false);
        footer.AddChild(submit);
        AuxiliaryPane.AddChild(footer);

        void UpdateSubmit()
            => submit.Disabled = _state?.Status != PdaMessengerStatus.Connected ||
                draft.Members.Count == 0 || draft.Members.Count > capacity;

        void BuildRows()
        {
            draft.Search = search.Text;
            var query = draft.Search.Trim();
            list.RemoveAllChildren();
            foreach (var contact in contacts)
            {
                if (!MatchesSearch(contact, query))
                    continue;

                var row = new BoxContainer { SeparationOverride = 6, HorizontalExpand = true };
                row.AddChild(Portrait(contact, 26, "group-add"));
                var job = contact.FormatJobTitle();
                var button = new Button
                {
                    Text = job.Length == 0 ? contact.Name : $"{contact.Name} ({job})",
                    ToolTip = contact.Name,
                    HorizontalExpand = true,
                    ClipText = true,
                    ToggleMode = true,
                    Pressed = draft.Members.Contains(contact.UserId),
                    StyleBoxOverride = draft.Members.Contains(contact.UserId) ? _rowSelectedBox : _rowNormalBox,
                };
                button.Label.FontColorOverride = _palette.Fg;
                button.OnPressed += _ =>
                {
                    if (!draft.Members.Remove(contact.UserId) && draft.Members.Count < capacity)
                        draft.Members.Add(contact.UserId);
                    button.Pressed = draft.Members.Contains(contact.UserId);
                    button.StyleBoxOverride = button.Pressed ? _rowSelectedBox : _rowNormalBox;
                    UpdateSubmit();
                };
                row.AddChild(button);
                list.AddChild(row);
            }
            if (list.ChildCount == 0)
                list.AddChild(new Label { Text = T("group-no-contacts"), FontColorOverride = _palette.FgMuted });

            UpdateSubmit();
        }

        search.OnTextChanged += _ => BuildRows();
        _refreshAux = next =>
        {
            if (!TryGetOwnedGroup(groupId, out var changed) || next.ActiveConversationId != groupId)
                ShowGroupInfo(groupId);
            else if (changed.ParticipantCount != group.ParticipantCount ||
                     !state.ActiveParticipants.SequenceEqual(next.ActiveParticipants) ||
                     !state.Contacts.SequenceEqual(next.Contacts) ||
                     !state.BlockedUserIds.SetEquals(next.BlockedUserIds))
                ShowGroupAdd(groupId, draft);
            else
                UpdateSubmit();
        };
        BuildRows();
    }
}
