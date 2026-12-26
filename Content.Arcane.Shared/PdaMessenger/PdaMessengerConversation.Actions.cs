namespace Content.Arcane.Shared.PdaMessenger;

public sealed partial class PdaMessengerConversation
{
    public const int MaxTitleLength = 48;
    public const int MaxGroupSize = 16;
    public const int ReactionCount = 6;
    public const string GroupPrefix = "group:";

    /// <summary>
    /// Whether this conversation has a group roster rather than two direct-message participants.
    /// </summary>
    [DataField]
    public bool IsGroup;

    /// <summary>
    /// Title chosen for a group; <see langword="null"/> for direct conversations.
    /// </summary>
    [DataField]
    public string? Title;

    /// <summary>
    /// NanoMax ID of the current group owner, transferred when the owner leaves; <see langword="null"/> for direct conversations.
    /// </summary>
    [DataField]
    public string? CreatorId;

    /// <summary>
    /// ID of the retained pinned message, or <see langword="null"/> if nothing is pinned.
    /// </summary>
    [DataField]
    public int? PinnedMessageId;

    /// <summary>
    /// The group badge selected from the fixed icon set; null displays the group's initials.
    /// </summary>
    [DataField]
    public PdaMessengerGroupIcon? GroupIcon;

    /// <summary>
    /// Non-append revision. A stale card needs a complete snapshot, not an ID-only delta.
    /// </summary>
    [DataField]
    public int Revision;

    /// <summary>
    /// Reactions are replaced, not mutated in place; snapshots can therefore share message values.
    /// </summary>
    public PdaMessengerConversation Snapshot(List<PdaMessengerMessage>? messages = null)
        => new()
        {
            Id = Id,
            Participants = new List<PdaMessengerContact>(Participants),
            Messages = messages ?? new List<PdaMessengerMessage>(Messages),
            IsGroup = IsGroup,
            Title = Title,
            CreatorId = CreatorId,
            PinnedMessageId = PinnedMessageId,
            GroupIcon = GroupIcon,
            Revision = Revision,
        };

    /// <summary>
    /// Rejects control characters, empty names and titles over the protocol limit.
    /// </summary>
    public static bool TryTitle(string? input, out string title)
    {
        title = input?.Trim() ?? string.Empty;
        if (title.Length is 0 or > MaxTitleLength)
            return false;

        foreach (var character in title)
            if (char.IsControl(character))
                return false;

        return true;
    }

    /// <summary>
    /// Applies an authorized non-append action to a retained message of the current thread.
    /// Membership and authorship are checked against the canonical record, not client hints.
    /// </summary>
    public bool TryChange(string userId, PdaMessengerCommand command, int maxLength)
    {
        if (command.ConversationId != Id || !Participants.Exists(contact => contact.UserId == userId))
            return false;

        var index = Messages.FindIndex(message => message.Id == command.MessageId);
        if (index < 0)
            return false;

        var message = Messages[index];
        if (message.GroupMembersAdded != null)
            return false;

        switch (command.Action)
        {
            case PdaMessengerAction.Edit when message.SenderId == userId && !message.Forwarded:
                var text = command.Text.Trim();
                if (text.Length > maxLength || text.Length == 0 && message.ImageId == null || text == message.Text)
                    return false;

                Messages[index] = message with { Text = text, Edited = true, ContentRevision = message.ContentRevision + 1 };
                break;
            case PdaMessengerAction.Delete when message.SenderId == userId:
                Messages.RemoveAt(index);
                if (PinnedMessageId == message.Id)
                    PinnedMessageId = null;
                break;
            case PdaMessengerAction.Pin when PinnedMessageId != message.Id:
                PinnedMessageId = message.Id;
                break;
            case PdaMessengerAction.Unpin when PinnedMessageId == message.Id:
                PinnedMessageId = null;
                break;
            case PdaMessengerAction.React when command.Reaction < ReactionCount:
                var reactions = message.Reactions == null
                    ? new Dictionary<string, byte>()
                    : new Dictionary<string, byte>(message.Reactions);
                if (reactions.TryGetValue(userId, out var existing) && existing == command.Reaction)
                    reactions.Remove(userId);
                else
                    reactions[userId] = command.Reaction;
                Messages[index] = message with { Reactions = reactions.Count > 0 ? reactions : null };
                break;
            default:
                return false;
        }

        Revision++;
        return true;
    }

    /// <summary>
    /// A double check means at least one recipient has opened this message, also for groups.
    /// </summary>
    public bool MarkRead(string userId, int firstVisibleMessageId = 0, IReadOnlySet<int>? messageIds = null)
    {
        if (!Participants.Exists(contact => contact.UserId == userId))
            return false;

        var changed = false;
        for (var i = 0; i < Messages.Count; i++)
        {
            var message = Messages[i];
            if (message.Id < firstVisibleMessageId || message.SenderId == userId || message.IsRead ||
                (messageIds != null && !messageIds.Contains(message.Id)))
                continue;

            Messages[i] = message with { IsRead = true };
            changed = true;
        }

        if (changed)
            Revision++;
        return changed;
    }
}
