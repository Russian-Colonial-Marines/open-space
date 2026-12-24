namespace Content.Arcane.Shared.PdaMessenger;

/// <summary>
/// A private notice sent only to the ID holder's session; the receiving client localizes its display.
/// </summary>
[Serializable, NetSerializable]
public sealed class PdaMessengerPrivateChatEvent(
    string senderName,
    LocId? jobTitle,
    string? customJobTitle,
    string? groupTitle,
    string text,
    Guid replyToken) : EntityEventArgs
{
    public const string ReplyCommand = "nanomax-reply";

    public readonly string SenderName = senderName;
    public readonly LocId? JobTitle = jobTitle;
    public readonly string? CustomJobTitle = customJobTitle;
    public readonly string? GroupTitle = groupTitle;
    public readonly string Text = text;
    public readonly Guid ReplyToken = replyToken;
}
