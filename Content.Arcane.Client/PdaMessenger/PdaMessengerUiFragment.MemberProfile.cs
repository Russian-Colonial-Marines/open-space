using Content.Arcane.Shared.PdaMessenger;

namespace Content.Arcane.Client.PdaMessenger;

public sealed partial class PdaMessengerUiFragment
{
    private bool _isPersonalProfile;

    private void ShowGroupMemberProfile(string groupId, string userId)
    {
        if (_state is not { } state || state.ActiveConversationId != groupId ||
            state.ActiveParticipants.Find(contact => contact.UserId == userId) is not { UserId: not null } member)
        {
            ShowGroupInfo(groupId);
            return;
        }

        ShowPersonalProfile(member, groupId);
    }

    private void ShowPersonalProfile(PdaMessengerContact peer, string? sourceGroup = null)
    {
        Action back = sourceGroup == null ? CloseAux : () => ShowGroupInfo(sourceGroup);
        Action rebuild = sourceGroup == null ? ShowProfile : () => ShowGroupMemberProfile(sourceGroup, peer.UserId);
        BeginAux(T("profile"), rebuild, back, iconBack: true);
        if (_state is not { Self: { } self } state)
            return;

        _isPersonalProfile = true;
        if (peer.UserId == self.UserId)
            peer = self;

        var header = new PanelContainer { PanelOverride = _statusBarBox };
        var hero = new BoxContainer { Orientation = LayoutOrientation.Vertical, SeparationOverride = 3 };
        var portrait = Portrait(peer, 60, "profile");
        portrait.HorizontalAlignment = HAlignment.Center;
        var circle = new GroupBadgeCircle(_chatHeaderBox.BorderColor, _chatHeaderBox.BackgroundColor)
        {
            SetSize = new Vector2(74),
            HorizontalAlignment = HAlignment.Center,
            MouseFilter = MouseFilterMode.Ignore,
        };
        circle.AddChild(portrait);
        hero.AddChild(circle);
        hero.AddChild(ProfileText(peer.Name, _palette.Fg, heading: true));
        if (peer.FormatJobTitle() is { Length: > 0 } job)
            hero.AddChild(ProfileText(job, _palette.FgMuted));

        // A visible directory entry is a live identity. A private thread may also carry
        // live availability; a cached member entry alone cannot establish online presence.
        var privateId = PdaMessengerConversation.GetId(self.UserId, peer.UserId);
        var directoryPeer = state.Contacts.Find(contact => contact.UserId == peer.UserId);
        var listed = directoryPeer.UserId != null;
        var privateThread = state.Conversations.Find(thread => !thread.IsGroup && thread.ConversationId == privateId);
        var status = self.UserId == peer.UserId ? PresenceText(self.Presence)
            : listed ? directoryPeer.Presence == PdaMessengerPresence.Active ? T("status-online") : PresenceText(directoryPeer.Presence)
            : privateThread.Online ? T("status-online")
            : privateThread.ConversationId != null ? T("status-offline")
            : null;
        if (status != null)
            hero.AddChild(ProfileText(status, _palette.FgMuted));
        header.AddChild(hero);
        AuxiliaryPane.AddChild(header);

        if (self.UserId == peer.UserId)
        {
            _refreshAux = next =>
            {
                if (sourceGroup != null && (next.ActiveConversationId != sourceGroup ||
                    !next.ActiveParticipants.Exists(contact => contact.UserId == self.UserId)))
                    back();
                else if (next.Self != self)
                    rebuild();
            };
            return;
        }

        // A person shown over a group still acts on the direct conversation, not on the group.
        var canDirect = listed || privateThread.ConversationId != null;
        var muted = state.MutedConversationIds.Contains(privateId);
        var row = new BoxContainer { SeparationOverride = 4, HorizontalExpand = true };
        var write = ProfileAction("profile-message", new ProfileMessageGlyph { Ink = _palette.Fg }, () =>
        {
            CloseAux();
            SelectPeer(peer);
        });
        write.Disabled = !canDirect;
        row.AddChild(write);

        var soundIcon = ProfileSoundGlyph(muted);
        var sound = ProfileAction("profile-mute", soundIcon, () =>
            OnAction?.Invoke(new PdaMessengerCommand(muted ? PdaMessengerAction.Unmute : PdaMessengerAction.Mute, privateId)));
        sound.Disabled = !canDirect;

        void UpdateSound(bool isMuted)
        {
            muted = isMuted;
            soundIcon.ModulateSelfOverride = muted ? _palette.FgMuted : _palette.Fg;
            sound.ToolTip = T(muted ? "unmute" : "mute");
            sound.StyleBoxOverride = muted ? _toolbarHover : _toolbarNormal;
        }

        UpdateSound(muted);
        row.AddChild(sound);

        var more = ProfileAction("profile-more", ProfileMenuGlyph());
        more.OnPressed += _ => ShowPersonalProfileMore(peer.UserId, more);
        row.AddChild(more);
        hero.AddChild(row);

        var groups = new BoxContainer { Orientation = LayoutOrientation.Vertical, Visible = false };
        AuxiliaryPane.AddChild(groups);
        RefreshCommonGroupsShortcut(peer.UserId, groups, rebuild);
        var previousForGroups = state;

        _refreshAux = next =>
        {
            if (sourceGroup != null && (next.ActiveConversationId != sourceGroup ||
                !next.ActiveParticipants.Exists(contact => contact.UserId == peer.UserId)))
            {
                back();
                return;
            }

            var live = sourceGroup != null ? next.ActiveParticipants.Find(contact => contact.UserId == peer.UserId)
                : next.Contacts.Find(contact => contact.UserId == peer.UserId);
            var nextThread = next.Conversations.Find(thread => !thread.IsGroup && thread.ConversationId == privateId);
            if ((live.UserId != null && live != peer) ||
                directoryPeer != next.Contacts.Find(contact => contact.UserId == peer.UserId) ||
                privateThread.ConversationId != nextThread.ConversationId || privateThread.Online != nextThread.Online)
            {
                rebuild();
                return;
            }

            if (muted != next.MutedConversationIds.Contains(privateId))
                UpdateSound(!muted);

            if (CommonGroupScopeChanged(previousForGroups, next))
                RefreshCommonGroupsShortcut(peer.UserId, groups, rebuild);
            previousForGroups = next;
        };
    }

    private Label ProfileText(string value, Color color, bool heading = false)
    {
        var label = new Label
        {
            Text = value,
            Align = Label.AlignMode.Center,
            ClipText = true,
            FontColorOverride = color,
        };
        if (heading)
            label.StyleClasses.Add("LabelHeading");
        return label;
    }

    private void ShowPersonalProfileMore(string userId, Control anchor)
    {
        const float width = 160;
        var blocked = _state?.BlockedUserIds.Contains(userId) == true;
        var list = CreatePopup(width);
        list.AddChild(ActionButton(blocked ? "unblock" : "block", () =>
        {
            ClosePopup();
            OnAction?.Invoke(new PdaMessengerSetBlocked(userId, !blocked));
        }, clipText: false));
        OpenProfileActionsPopup(anchor, width);
    }

    private sealed class ProfileMessageGlyph : Control
    {
        public Color Ink { get; init; }

        public ProfileMessageGlyph()
        {
            MinSize = new Vector2(18);
            HorizontalAlignment = HAlignment.Center;
            MouseFilter = MouseFilterMode.Ignore;
        }

        protected override void Draw(DrawingHandleScreen handle)
        {
            var center = (Vector2) PixelSize / 2f;
            void Bar(float x, float y, float width, float height)
                => handle.DrawRect(UIBox2.FromDimensions(center + new Vector2(x, y) * UIScale,
                    new Vector2(width, height) * UIScale), Ink);

            Bar(-7, -5, 14, 2);
            Bar(-7, -3, 2, 8);
            Bar(5, -3, 2, 8);
            Bar(-2, 3, 7, 2);
            Bar(-5, 5, 3, 2);
        }
    }
}
