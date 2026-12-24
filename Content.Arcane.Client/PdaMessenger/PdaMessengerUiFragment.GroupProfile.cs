using System.Linq;
using Content.Arcane.Client.Chemistry;
using Content.Arcane.Shared.PdaMessenger;

namespace Content.Arcane.Client.PdaMessenger;

public sealed partial class PdaMessengerUiFragment
{
    private Action<PdaMessengerUiState>? _refreshAux;

    private void ShowGroupInfo(string groupId)
    {
        if (Summary is not { IsGroup: true } group || group.ConversationId != groupId || _state is not { } state)
        {
            CloseAux();
            return;
        }

        BeginAux(T("group-info"), () => ShowGroupInfo(groupId), iconBack: true);

        var header = new PanelContainer { PanelOverride = _statusBarBox };
        var hero = new BoxContainer { Orientation = LayoutOrientation.Vertical, SeparationOverride = 3 };
        hero.AddChild(CircularGroupIcon(group.Peer.Name, group.GroupIcon, 58));
        hero.AddChild(new Label
        {
            Text = group.Peer.Name,
            Align = Label.AlignMode.Center,
            ClipText = true,
            ToolTip = group.Peer.Name,
            FontColorOverride = _palette.Fg,
            StyleClasses = { "LabelHeading" },
        });
        var online = state.ActiveConversationId == groupId ? state.ActiveGroupOnlineCount : null;
        var count = Loc.GetString("pda-messenger-ui-group-member-total", ("count", group.ParticipantCount));
        hero.AddChild(new Label
        {
            Text = online is { } number ? Loc.GetString("pda-messenger-ui-group-member-presence",
                ("total", count), ("online", number)) : count,
            Align = Label.AlignMode.Center,
            FontColorOverride = _palette.FgMuted,
            Margin = new Thickness(0, 0, 0, 4),
        });

        var muted = state.MutedConversationIds.Contains(groupId);
        var actions = new BoxContainer { SeparationOverride = 4, HorizontalExpand = true };
        var sound = ProfileAction("profile-mute", ProfileSoundGlyph(muted), () =>
            OnAction?.Invoke(new PdaMessengerCommand(muted ? PdaMessengerAction.Unmute : PdaMessengerAction.Mute, groupId)));
        sound.ToolTip = T(muted ? "unmute" : "mute");
        sound.StyleBoxOverride = muted ? _toolbarHover : _toolbarNormal;
        actions.AddChild(sound);

        if (group.CanEditGroupIcon)
        {
            actions.AddChild(ProfileAction("manage-group", ProfileGlyph("settings"),
                () => ShowGroupEdit(groupId, new GroupEditDraft(group.Peer.Name, group.GroupIcon))));
        }

        var more = ProfileAction("profile-more", ProfileMenuGlyph());
        more.OnPressed += _ => ShowGroupMore(groupId, more);
        actions.AddChild(more);
        hero.AddChild(actions);
        header.AddChild(hero);
        AuxiliaryPane.AddChild(header);

        AuxiliaryPane.AddChild(new PanelContainer { SetHeight = 1, PanelOverride = _dividerBox });
        var memberHeader = new BoxContainer { SeparationOverride = 4 };
        memberHeader.AddChild(new Label
        {
            Text = T("group-members"),
            FontColorOverride = _palette.FgMuted,
            HorizontalExpand = true,
            VerticalAlignment = VAlignment.Center,
        });
        if (group.CanEditGroupIcon)
        {
            var add = ProfileAction("group-add-members", new ToolbarGlyph { IsAdd = true, Ink = _palette.Fg },
                () => ShowGroupAdd(groupId, new GroupAddDraft()), iconOnly: true);
            add.Disabled = state.Status != PdaMessengerStatus.Connected || state.ActiveConversationId != groupId ||
                group.ParticipantCount >= PdaMessengerConversation.MaxGroupSize;
            if (group.ParticipantCount >= PdaMessengerConversation.MaxGroupSize)
                add.ToolTip = T("group-full");
            memberHeader.AddChild(add);
        }
        AuxiliaryPane.AddChild(memberHeader);
        var list = ListArea();
        var loaded = state.ActiveConversationId == groupId;
        if (!loaded)
            list.AddChild(new Label { Text = T("group-members-loading"), FontColorOverride = _palette.FgMuted });

        var members = loaded ? state.ActiveParticipants.ToArray() : Array.Empty<PdaMessengerContact>();
        foreach (var contact in members.OrderByDescending(member => member.UserId == group.GroupCreatorId)
                     .ThenBy(member => member.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var button = new ContainerButton { HorizontalExpand = true, StyleBoxOverride = _rowNormalBox, ToolTip = contact.Name };
            var row = new BoxContainer { SeparationOverride = 6, HorizontalExpand = true, MinHeight = 30 };
            row.AddChild(Portrait(contact, 28, "group-info"));
            var identity = new BoxContainer { Orientation = LayoutOrientation.Vertical, HorizontalExpand = true, VerticalAlignment = VAlignment.Center };
            identity.AddChild(new Label { Text = contact.Name, ClipText = true, FontColorOverride = _palette.Fg });
            if (contact.FormatJobTitle() is { Length: > 0 } job)
                identity.AddChild(new Label { Text = job, ClipText = true, FontColorOverride = _palette.FgMuted });
            row.AddChild(identity);
            if (contact.UserId == group.GroupCreatorId)
            {
                var badge = new PanelContainer { PanelOverride = _toolbarHover, VerticalAlignment = VAlignment.Center };
                badge.AddChild(new Label { Text = T("group-owner"), FontColorOverride = _palette.Fg });
                row.AddChild(badge);
            }

            button.AddChild(row);
            button.OnPressed += _ => ShowGroupMemberProfile(groupId, contact.UserId);
            list.AddChild(button);
        }

        _refreshAux = next =>
        {
            if (Summary is not { IsGroup: true } changed || changed.ConversationId != groupId)
                CloseAux();
            else if (changed.Peer.Name != group.Peer.Name || changed.GroupIcon != group.GroupIcon ||
                     changed.ParticipantCount != group.ParticipantCount || changed.GroupCreatorId != group.GroupCreatorId ||
                     changed.CanEditGroupIcon != group.CanEditGroupIcon || next.Status != state.Status ||
                     next.ActiveGroupOnlineCount != state.ActiveGroupOnlineCount ||
                     muted != next.MutedConversationIds.Contains(groupId) || loaded != (next.ActiveConversationId == groupId) ||
                     loaded && !members.SequenceEqual(next.ActiveParticipants))
                ShowGroupInfo(groupId);
        };
    }

    private TextureRect ProfileGlyph(string name) => NanoChemIcons.Glyph(name, 18, _palette.Fg);

    private TextureRect ProfileSoundGlyph(bool muted) => new()
    {
        TexturePath = "/Textures/_Arcane/Interface/Jukebox/volume_up.png",
        Stretch = TextureRect.StretchMode.KeepAspectCentered,
        SetSize = new Vector2(18),
        HorizontalAlignment = HAlignment.Center,
        MouseFilter = MouseFilterMode.Ignore,
        ModulateSelfOverride = muted ? _palette.FgMuted : _palette.Fg,
    };

    private MenuGlyph ProfileMenuGlyph() => new()
    {
        Horizontal = true,
        Ink = _palette.Fg,
        MinSize = new Vector2(18),
        HorizontalAlignment = HAlignment.Center,
        MouseFilter = MouseFilterMode.Ignore,
    };

    private ContainerButton ProfileAction(string key, Control glyph, Action? clicked = null, bool iconOnly = false)
    {
        var button = new ContainerButton
        {
            HorizontalExpand = !iconOnly,
            MinHeight = iconOnly ? 24 : 47,
            MinWidth = iconOnly ? 24 : 64,
            StyleBoxOverride = _toolbarNormal,
            ToolTip = T(key),
        };
        var content = new BoxContainer
        {
            Orientation = LayoutOrientation.Vertical,
            HorizontalAlignment = HAlignment.Center,
            VerticalAlignment = VAlignment.Center,
            SeparationOverride = 2,
            MouseFilter = MouseFilterMode.Ignore,
        };
        content.AddChild(glyph);
        if (!iconOnly)
            content.AddChild(new Label { Text = T(key), Align = Label.AlignMode.Center, FontColorOverride = _palette.Fg });
        button.AddChild(content);
        if (clicked != null)
            button.OnPressed += _ => clicked();
        return button;
    }

    private void ShowGroupMore(string groupId, Control anchor)
    {
        const float width = 186;
        var list = CreatePopup(width);
        if (TryGetOwnedGroup(groupId, out var group))
        {
            var add = ActionButton("group-add-members", () => ShowGroupAdd(groupId, new GroupAddDraft()), clipText: false);
            add.Disabled = _state is not { Status: PdaMessengerStatus.Connected } ||
                _state.ActiveConversationId != groupId || group.ParticipantCount >= PdaMessengerConversation.MaxGroupSize;
            if (group.ParticipantCount >= PdaMessengerConversation.MaxGroupSize)
                add.ToolTip = T("group-full");
            list.AddChild(add);
        }
        list.AddChild(ActionButton("leave-group", () =>
        {
            OnAction?.Invoke(new PdaMessengerCommand(PdaMessengerAction.Leave, groupId));
            RememberDraft();
            _recipientId = null;
            CloseAux();
            UpdatePaneVisibility();
        }, clipText: false));

        OpenProfileActionsPopup(anchor, width);
    }

    private void OpenProfileActionsPopup(Control anchor, float width)
    {
        if (Root is not { } root || _popup is not { } popup)
            return;

        popup.OnPopupHide += popup.Orphan;
        root.ModalRoot.AddChild(popup);
        var position = anchor.GlobalPosition + new Vector2(anchor.Width - width, anchor.Height + 2);
        popup.Open(UIBox2.FromDimensions(position, new Vector2(width, 0)),
            altPosUp: anchor.GlobalPosition + new Vector2(anchor.Width - width, 0));
    }

    private Control CircularGroupIcon(string name, PdaMessengerGroupIcon? icon, int size)
    {
        var circle = new GroupBadgeCircle(_chatHeaderBox.BorderColor, _chatHeaderBox.BackgroundColor)
        {
            SetSize = new Vector2(size),
            HorizontalAlignment = HAlignment.Center,
            VerticalAlignment = VAlignment.Center,
            MouseFilter = MouseFilterMode.Ignore,
        };
        var art = GroupIcon(name, icon, size * 2 / 3);
        art.HorizontalAlignment = HAlignment.Center;
        circle.AddChild(art);
        return circle;
    }

    private sealed class GroupBadgeCircle(Color rim, Color fill) : PanelContainer
    {
        protected override void Draw(DrawingHandleScreen handle)
        {
            var center = (Vector2) PixelSize / 2f;
            var radius = Math.Min(center.X, center.Y);
            handle.DrawCircle(center, radius, rim);
            handle.DrawCircle(center, Math.Max(0, radius - UIScale), fill);
        }
    }
}
