using Content.Arcane.Shared.PdaMessenger;
using Content.Client.UserInterface.Systems.Chat;
using Content.Shared.Chat;

namespace Content.Arcane.Client.PdaMessenger;

/// <summary>
/// Presents authorized PDA notifications as localized game chat lines without a speech bubble.
/// </summary>
public sealed partial class PdaMessengerPrivateChatSystem : EntitySystem
{
    [Dependency] private IUserInterfaceManager _ui = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeNetworkEvent<PdaMessengerPrivateChatEvent>(OnPrivateChat);
    }

    private void OnPrivateChat(PdaMessengerPrivateChatEvent notice)
    {
        var senderName = FormattedMessage.EscapeText(string.IsNullOrEmpty(notice.SenderName)
            ? Loc.GetString("pda-messenger-unknown-name")
            : notice.SenderName);
        var jobTitle = notice.CustomJobTitle ??
                       (notice.JobTitle is { } title ? Loc.GetString(title) : string.Empty);
        if (!string.IsNullOrWhiteSpace(jobTitle))
            senderName = Loc.GetString("pda-messenger-chat-sender-job",
                ("sender", senderName), ("job", FormattedMessage.EscapeText(jobTitle)));

        var rawText = notice.Text.Length == 0 ? Loc.GetString("pda-messenger-image") : notice.Text;
        var escapedText = FormattedMessage.EscapeText(rawText);
        var wrapped = notice.GroupTitle == null
            ? Loc.GetString("pda-messenger-chat-direct", ("sender", senderName), ("text", escapedText))
            : Loc.GetString("pda-messenger-chat-group", ("group", FormattedMessage.EscapeText(notice.GroupTitle)),
                ("sender", senderName), ("text", escapedText));

        var replyLabel = FormattedMessage.EscapeStringParameter(Loc.GetString("pda-messenger-chat-reply"));
        wrapped += $" [cmdlink=\"{replyLabel}\" command=\"{PdaMessengerPrivateChatEvent.ReplyCommand} {notice.ReplyToken:N}\"/]";
        var chat = new ChatMessage(ChatChannel.Server, rawText, wrapped, NetEntity.Invalid, null, canCoalesce: false);
        _ui.GetUIController<ChatUIController>().ProcessChatMessage(chat, speechBubble: false);
    }
}
