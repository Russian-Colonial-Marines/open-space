using Content.Arcane.Client.Chemistry;
using Content.Arcane.Shared.PdaMessenger;
using Content.Client.ContextMenu.UI;
using Robust.Client.GameObjects;

namespace Content.Arcane.Client.PdaMessenger;

public sealed partial class PdaMessengerUiFragment
{
    private void ShowMessageMenu(PdaMessengerMessage message, bool own)
    {
        if (GetConversationId() is not { } conversation || !CanSendReply(message.Id))
            return;

        ClosePopup();
        var popup = new Popup();
        var panel = new PanelContainer { MinWidth = 184 };
        panel.AddStyleClass(ContextMenuPopup.StyleClassContextMenuPopup);
        var list = new BoxContainer { Orientation = LayoutOrientation.Vertical };
        panel.AddChild(list);
        popup.AddChild(panel);
        _popup = popup;
        popup.OnPopupHide += () =>
        {
            if (_popup == popup)
                _popup = null;
        };

        // Re-resolve the selected message when executing a menu action, not the snapshot at menu open.
        void Run(Action<PdaMessengerMessage> action)
        {
            ClosePopup();
            if (GetConversationId() != conversation)
                return;
            var live = FindCurrentMessage(message.Id);
            if (live.SenderId != message.SenderId || IsBlockedMessage(live))
                return;
            action(live);
        }

        var reactions = new BoxContainer
        {
            Orientation = LayoutOrientation.Horizontal,
            HorizontalAlignment = HAlignment.Center,
            Margin = new Thickness(4),
            SeparationOverride = 2,
        };
        for (byte i = 0; i < PdaMessengerConversation.ReactionCount; i++)
        {
            var reaction = i;
            reactions.AddChild(ReactionChoice(reaction,
                () => Run(post => Command(PdaMessengerAction.React, post.Id, reaction: reaction))));
        }
        list.AddChild(reactions);

        const string verbIcons = "/Textures/Interface/VerbIcons/";
        void Add(string key, string texture, Action<PdaMessengerMessage> action) =>
            AddIcon(key, new SpriteSpecifier.Texture(new ResPath(texture)), action);

        void AddIcon(string key, SpriteSpecifier icon, Action<PdaMessengerMessage> action)
        {
            var row = new MessageMenuItem(key, icon);
            row.OnPressed += _ => Run(action);
            list.AddChild(row);
        }

        Add("reply", NanoChemIcons.Path("arrow_back"), post =>
        {
            if (CurrentForward?.Pending != null)
                return;
            ClearForward();
            ResetComposition();
            _reply = post.Id;
            UpdateComposerContext();
            MessageInput.GrabKeyboardFocus();
        });
        var pinned = _state?.PinnedMessageId == message.Id;
        Add(pinned ? "unpin" : "pin", NanoChemIcons.Path(pinned ? "star" : "star_border"), post =>
        {
            var action = _state?.PinnedMessageId == post.Id ? PdaMessengerAction.Unpin : PdaMessengerAction.Pin;
            Command(action, post.Id);
        });
        if (message.Text.Length != 0)
            AddIcon("copy-text", new SpriteSpecifier.Rsi(new ResPath("/Textures/_Arcane/Interface/crew_manifest.rsi"), "copy"),
                post => IoCManager.Resolve<IClipboardManager>().SetText(post.Text));
        if (CanSelectMessage(message))
            Add("message-selection-select", SelectMessageIcon, BeginMessageSelection);
        Add("forward", "/Textures/_Arcane/Interface/Ninja/right_arrow.svg.192dpi.png", post => ShowForward(post.Id));
        if (message.ImageId != null)
            Add("save-image", verbIcons + "pickup.svg.192dpi.png", post =>
            {
                if (post.ImageId != null)
                    Command(PdaMessengerAction.SaveImage, post.Id);
            });

        if (own && !message.Forwarded)
        {
            Add("edit", "/Textures/_Arcane/Interface/ink_highlighter.svg.96dpi.png", post =>
            {
                if (post.Forwarded || _state?.Self?.UserId != post.SenderId || CurrentForward?.Pending != null)
                    return;
                ClearForward();
                ResetComposition();
                _preEditText = MessageInput.Text;
                _edit = post.Id;
                MessageInput.Text = post.Text;
                UpdateComposerContext();
                MessageInput.GrabKeyboardFocus();
            });
        }

        if (own)
        {
            Add("delete", verbIcons + "delete_transparent.svg.192dpi.png", post =>
            {
                if (_state?.Self?.UserId == post.SenderId)
                    Command(PdaMessengerAction.Delete, post.Id);
            });
        }

        popup.OpenAtMouse();
    }

    private sealed partial class MessageMenuItem(string key, SpriteSpecifier icon) : ContextMenuElement(T(key))
    {
        protected override void EnteredTree()
        {
            base.EnteredTree();
            Name = "NanoMaxMessageMenu-" + key;
            if (Icon.ChildCount > 1)
                return;
            Icon.AddChild(new TextureRect
            {
                Texture = IoCManager.Resolve<IEntitySystemManager>().GetEntitySystem<SpriteSystem>().Frame0(icon),
                SetSize = new Vector2(18),
                Stretch = TextureRect.StretchMode.KeepAspectCentered,
                HorizontalAlignment = HAlignment.Center,
                VerticalAlignment = VAlignment.Center,
                MouseFilter = MouseFilterMode.Ignore,
            });
        }
    }
}
