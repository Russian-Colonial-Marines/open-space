using System.Linq;
using Content.Arcane.Shared.PdaMessenger;

namespace Content.Arcane.Client.PdaMessenger;

public sealed partial class PdaMessengerUiFragment
{
    private readonly record struct GroupBadge(PdaMessengerGroupIcon Id, string State, string Label, ResPath? Sprite = null);

    private static readonly ResPath GroupBadgeSprite = new("/Textures/Structures/Wallmounts/signs.rsi");
    private static readonly GroupBadge[] GroupBadges =
    [
        new(PdaMessengerGroupIcon.Cargo, "cargo", "cargo"),
        new(PdaMessengerGroupIcon.Engineering, "eng", "engineering"),
        new(PdaMessengerGroupIcon.Medical, "medbay", "medical"),
        new(PdaMessengerGroupIcon.Science, "sci", "science"),
        new(PdaMessengerGroupIcon.Security, "security", "security"),
        new(PdaMessengerGroupIcon.Hydroponics, "hydro", "hydroponics"),
        new(PdaMessengerGroupIcon.Kitchen, "kitchen", "kitchen"),
        new(PdaMessengerGroupIcon.Telecoms, "telecoms", "telecoms"),
        new(PdaMessengerGroupIcon.Robotics, "robo", "robotics"),
        new(PdaMessengerGroupIcon.Chemistry, "chem", "chemistry"),
        new(PdaMessengerGroupIcon.Library, "biblio", "library"),
        new(PdaMessengerGroupIcon.Arcade, "arcade", "arcade"),
        new(PdaMessengerGroupIcon.Bar, "bar", "bar"),
        new(PdaMessengerGroupIcon.Salvage, "salvage", "salvage"),
        new(PdaMessengerGroupIcon.Mail, "mail", "mail"),
        new(PdaMessengerGroupIcon.Arrivals, "arrivals", "arrivals"),
        new(PdaMessengerGroupIcon.Wrench, "icon", "wrench", new("/Textures/Objects/Tools/wrench.rsi")),
        new(PdaMessengerGroupIcon.Flashlight, "flashlight-on", "flashlight", new("/Textures/Objects/Tools/flashlight.rsi")),
        new(PdaMessengerGroupIcon.Guitar, "icon", "guitar", new("/Textures/Objects/Fun/Instruments/guitar.rsi")),
        new(PdaMessengerGroupIcon.TwentySidedDie, "d20_20", "die", new("/Textures/Objects/Fun/dice.rsi")),
        new(PdaMessengerGroupIcon.Grimoire, "demon-grimoire", "grimoire", new("/Textures/_Arcane/Objects/Misc/books.rsi")),
        new(PdaMessengerGroupIcon.ClownPda, "pda-clown", "clown-pda", new("/Textures/_Arcane/Objects/Devices/pda.rsi")),
        new(PdaMessengerGroupIcon.Mop, "mop", "mop", new("/Textures/Objects/Specific/Janitorial/mop.rsi")),
        new(PdaMessengerGroupIcon.PizzaBox, "box-open", "pizza-box", new("/Textures/Objects/Consumable/Food/Baked/pizza.rsi")),
    ];

    private readonly Dictionary<PdaMessengerGroupIcon, Texture> _groupBadgeTextures = new();
    private Control? _headerGroupIcon;
    private (string Conversation, string Name, PdaMessengerGroupIcon? Icon) _headerGroupIconKey;

    private void ShowGroupHeaderIcon(PdaMessengerConversationSummary summary)
    {
        var key = (summary.ConversationId, summary.Peer.Name, summary.GroupIcon);
        if (_headerGroupIcon?.Parent == ChatPortrait && _headerGroupIconKey == key)
            return;

        ChatPortrait.RemoveAllChildren();
        _headerPortrait = null;
        _headerPortraitOwner = null;
        _headerGroupIcon = GroupIcon(summary.Peer.Name, summary.GroupIcon, 28);
        _headerGroupIconKey = key;
        ChatPortrait.AddChild(_headerGroupIcon);
    }

    private Control GroupIcon(string name, PdaMessengerGroupIcon? icon, int size)
    {
        foreach (var badge in GroupBadges)
        {
            if (badge.Id != icon)
                continue;

            if (!_groupBadgeTextures.TryGetValue(badge.Id, out var texture))
            {
                var sprites = IoCManager.Resolve<IEntitySystemManager>().GetEntitySystem<SpriteSystem>();
                texture = sprites.Frame0(new SpriteSpecifier.Rsi(badge.Sprite ?? GroupBadgeSprite, badge.State));
                _groupBadgeTextures.Add(badge.Id, texture);
            }

            return new TextureRect
            {
                Texture = texture,
                Stretch = TextureRect.StretchMode.KeepAspectCentered,
                SetSize = new Vector2(size),
                VerticalAlignment = VAlignment.Center,
                MouseFilter = MouseFilterMode.Ignore,
            };
        }

        // Initials are local presentation only; a group has no character presence or portrait.
        var initials = new PdaMessengerPortraitControl(size, TryReservePortraitLoad);
        initials.SetPortrait(null, name);
        return initials;
    }

    private sealed class GroupEditDraft(string title, PdaMessengerGroupIcon? icon)
    {
        public string Title = title;
        public PdaMessengerGroupIcon? Icon = icon;
        public (Guid Id, string Title, PdaMessengerGroupIcon? Icon)? Request;
        public float? LockUntil;
        public bool Failed;
    }

    private sealed record ActiveGroupEdit(string GroupId, GroupEditDraft Draft, Action? Refresh);
    private ActiveGroupEdit? _activeGroupEdit;

    internal void UpdateGroupEdit(PdaMessengerGroupEditResult result)
    {
        if (Disposed || _activeGroupEdit is not { } editor ||
            editor.Draft.Request is not { } request || request.Id != result.RequestId)
            return;

        var draft = editor.Draft;
        draft.Request = null;
        draft.LockUntil = null;
        draft.Failed = !result.Accepted;
        if (result.Accepted && editor.Refresh != null && request.Title == draft.Title.Trim() && request.Icon == draft.Icon)
            ShowGroupInfo(editor.GroupId);
        else
            editor.Refresh?.Invoke();
    }

    private void UpdateGroupEditTimeout()
    {
        if (_activeGroupEdit is not { } editor || editor.Draft.LockUntil is not { } deadline || _clock < deadline)
            return;

        // Unlock the form without losing the token for a slow confirmation.
        editor.Draft.LockUntil = null;
        editor.Refresh?.Invoke();
    }

    private bool TryGetOwnedGroup(string groupId, out PdaMessengerConversationSummary group)
    {
        if (Summary is { IsGroup: true, CanEditGroupIcon: true } current && current.ConversationId == groupId)
        {
            group = current;
            return true;
        }

        group = default;
        return false;
    }

    private void ShowGroupEdit(string groupId, GroupEditDraft draft)
    {
        if (!TryGetOwnedGroup(groupId, out _))
        {
            ShowGroupInfo(groupId);
            return;
        }

        BeginAux(T("manage-group"), () => ShowGroupEdit(groupId, draft), () => ShowGroupInfo(groupId), iconBack: true);

        var fields = new BoxContainer { SeparationOverride = 10, HorizontalExpand = true };
        var badge = new ContainerButton
        {
            ToolTip = T("choose-group-icon"),
            VerticalAlignment = VAlignment.Center,
            StyleBoxOverride = _toolbarNormal,
        };
        badge.AddChild(CircularGroupIcon(draft.Title, draft.Icon, 55));
        badge.OnPressed += _ =>
        {
            if (draft.LockUntil == null)
                ShowGroupIconPicker(groupId, draft);
        };
        fields.AddChild(badge);

        var name = new BoxContainer { Orientation = LayoutOrientation.Vertical, SeparationOverride = 4,
            HorizontalExpand = true, VerticalAlignment = VAlignment.Center };
        name.AddChild(new Label { Text = T("group-title"), FontColorOverride = _palette.FgMuted });
        var title = new LineEdit
        {
            Name = "GroupTitleInput",
            Text = draft.Title,
            PlaceHolder = T("group-title"),
            IsValid = text => text.Length <= PdaMessengerConversation.MaxTitleLength && !text.Any(char.IsControl),
            StyleBoxOverride = _lineEditBox,
            HorizontalExpand = true,
        };
        name.AddChild(title);
        fields.AddChild(name);
        AuxiliaryPane.AddChild(fields);
        AuxiliaryPane.AddChild(new Control { VerticalExpand = true, MouseFilter = MouseFilterMode.Ignore });
        var error = new Label { Name = "GroupEditError", Text = T("group-edit-failed"), Visible = draft.Failed };
        AuxiliaryPane.AddChild(error);
        var waiting = new Label { Text = T("group-edit-waiting"), FontColorOverride = _palette.FgMuted };
        AuxiliaryPane.AddChild(waiting);

        var footer = new BoxContainer { SeparationOverride = 6, HorizontalAlignment = HAlignment.Right };
        footer.AddChild(ActionButton("group-edit-cancel", () => ShowGroupInfo(groupId), clipText: false));
        var save = new Button { Text = T("group-edit-save"), StyleBoxOverride = _sendButtonBox, ClipText = false };
        save.Label.FontColorOverride = _palette.Fg;
        save.OnPressed += args =>
        {
            if (draft.LockUntil != null || _state is not { Status: PdaMessengerStatus.Connected } ||
                !TryGetOwnedGroup(groupId, out _) || !PdaMessengerConversation.TryTitle(draft.Title, out var normalized))
                return;

            var request = Guid.NewGuid();
            draft.Request = (request, normalized, draft.Icon);
            draft.LockUntil = _clock + 3;
            draft.Failed = false;
            Refresh();
            OnAction?.Invoke(new PdaMessengerEditGroup(groupId, normalized, draft.Icon, request));
        };
        footer.AddChild(save);
        AuxiliaryPane.AddChild(footer);

        void Refresh()
        {
            error.Visible = draft.Failed;
            waiting.Visible = draft.Request != null && draft.LockUntil == null;
            title.Editable = draft.LockUntil == null;
            badge.Disabled = draft.LockUntil != null;
            save.Disabled = draft.LockUntil != null || _state is not { Status: PdaMessengerStatus.Connected } ||
                !TryGetOwnedGroup(groupId, out var latest) ||
                !PdaMessengerConversation.TryTitle(draft.Title, out var normalized) ||
                (latest.Peer.Name == normalized && latest.GroupIcon == draft.Icon);
        }

        title.OnTextChanged += _ =>
        {
            draft.Title = title.Text;
            draft.Failed = false;
            // Initials preview an unsaved rename; rebuilding control state must not overwrite it.
            badge.RemoveAllChildren();
            badge.AddChild(CircularGroupIcon(draft.Title, draft.Icon, 55));
            Refresh();
        };
        _activeGroupEdit = new ActiveGroupEdit(groupId, draft, Refresh);
        _refreshAux = next =>
        {
            if (!TryGetOwnedGroup(groupId, out _))
                ShowGroupInfo(groupId);
            else
                Refresh();
        };
        Refresh();
    }

    private void ShowGroupIconPicker(string groupId, GroupEditDraft draft)
    {
        if (!TryGetOwnedGroup(groupId, out _))
        {
            ShowGroupInfo(groupId);
            return;
        }

        BeginAux(T("choose-group-icon"), () => ShowGroupIconPicker(groupId, draft),
            () => ShowGroupEdit(groupId, draft), iconBack: true);
        _activeGroupEdit = new ActiveGroupEdit(groupId, draft, null);
        _refreshAux = next =>
        {
            if (!TryGetOwnedGroup(groupId, out _))
                ShowGroupInfo(groupId);
        };
        var grid = new GridContainer { Columns = 2, HSeparationOverride = 5, VSeparationOverride = 5, HorizontalExpand = true };
        ListArea().AddChild(grid);
        foreach (var badge in GroupBadges)
        {
            var label = T("group-icon-" + badge.Label);
            var button = new ContainerButton
            {
                StyleBoxOverride = draft.Icon == badge.Id ? _rowSelectedBox : _rowNormalBox,
                HorizontalExpand = true,
                ToolTip = label,
            };
            var row = new BoxContainer { SeparationOverride = 5, HorizontalExpand = true, MinHeight = 38 };
            row.AddChild(GroupIcon(draft.Title, badge.Id, 32));
            row.AddChild(new Label { Text = label, ClipText = true, HorizontalExpand = true, FontColorOverride = _palette.Fg });
            button.AddChild(row);
            button.OnPressed += _ => Select(badge.Id);
            grid.AddChild(button);
        }

        if (draft.Icon != null)
            AuxiliaryPane.AddChild(ActionButton("remove-group-icon", () => Select(null), clipText: false));

        void Select(PdaMessengerGroupIcon? icon)
        {
            draft.Icon = icon;
            draft.Failed = false;
            ShowGroupEdit(groupId, draft);
        }
    }
}
