using System.Linq;
using Content.Arcane.Shared.PdaMessenger;

namespace Content.Arcane.Client.PdaMessenger;

public sealed partial class PdaMessengerUiFragment
{
    private sealed record AttachmentPreview(Guid Image, string Conversation, string Recipient, int? Reply, string Draft)
    {
        public string Caption = Draft;
    }

    private void PreviewAttachment(Guid image)
    {
        if (_recipientId is not { } recipient || GetConversationId() is not { } conversation || _edit != null)
            return;

        ShowAttachmentPreview(new AttachmentPreview(image, conversation, recipient, _reply, MessageInput.Text));
    }

    private bool CanConfirmAttachment(AttachmentPreview preview)
    {
        return _blockedReason == null
            && _edit == null
            && _reply == preview.Reply
            && CanSendReply(preview.Reply)
            && MessageInput.Text == preview.Draft
            && _recipientId == preview.Recipient
            && GetConversationId() == preview.Conversation
            && _state is { Status: PdaMessengerStatus.Connected } state
            && state.Gallery.Any(entry => entry.ImageId == preview.Image);
    }

    private void ShowAttachmentPreview(AttachmentPreview preview)
    {
        if (!CanConfirmAttachment(preview))
        {
            CloseAux();
            return;
        }

        BeginAux(T("send-image"), () => ShowAttachmentPreview(preview), showBack: false);
        var body = ListArea();
        var imagePanel = new PanelContainer { PanelOverride = _rowNormalBox, HorizontalExpand = true };
        var image = Thumbnail(preview.Image, 228, 400);
        image.HorizontalAlignment = HAlignment.Center;
        imagePanel.AddChild(image);
        body.AddChild(imagePanel);

        body.AddChild(new Label { Text = T("image-caption"), FontColorOverride = _palette.FgMuted, Margin = new Thickness(0, 5, 0, 0) });
        var caption = new LineEdit
        {
            Name = "AttachmentCaptionInput",
            Text = preview.Caption,
            StyleBoxOverride = _lineEditBox,
            HorizontalExpand = true,
        };
        body.AddChild(caption);
        var help = new Label { FontColorOverride = DangerColor, ClipText = true };
        body.AddChild(help);

        var actions = new BoxContainer { Orientation = LayoutOrientation.Horizontal, SeparationOverride = 6, HorizontalAlignment = HAlignment.Right };
        AuxiliaryPane.AddChild(actions);
        actions.AddChild(ActionButton("cancel", CloseAux, clipText: false));
        var send = new Button { Text = T("send"), StyleBoxOverride = _sendButtonBox };
        send.OnPressed += _ => Confirm();
        actions.AddChild(send);

        void Refresh()
        {
            var max = _config.GetCVar(ArcanePdaMessengerCVars.MaxMessageLength);
            var length = caption.Text.Trim().Length;
            send.Disabled = !CanConfirmAttachment(preview) || length > max;
            send.Label.FontColorOverride = send.Disabled ? _palette.FgMuted : _palette.Fg;
            help.Visible = length > max;
            help.Text = length > max ? Loc.GetString("pda-messenger-ui-too-long", ("length", length), ("max", max)) : string.Empty;
        }

        void Confirm()
        {
            if (!caption.IsInsideTree || !AuxiliaryPane.Visible)
                return;

            Refresh();
            if (send.Disabled)
                return;

            var text = caption.Text.Trim();
            // The preview no longer accepts a second press before the send is forwarded to the server.
            CloseAux();
            SendMessage(preview.Recipient, text, preview.Image, preview.Reply);
        }

        caption.OnTextChanged += _ =>
        {
            preview.Caption = caption.Text;
            Refresh();
        };
        caption.OnTextEntered += _ => Confirm();
        Refresh();
    }
}
