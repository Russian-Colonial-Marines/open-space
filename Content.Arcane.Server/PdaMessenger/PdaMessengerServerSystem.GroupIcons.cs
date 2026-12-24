using Content.Arcane.Shared.PdaMessenger;

namespace Content.Arcane.Server.PdaMessenger;

public sealed partial class PdaMessengerServerSystem
{
    private static bool TryEditGroup(PdaMessengerConversation conversation, string userId,
        string? title, PdaMessengerGroupIcon? icon)
    {
        if (!conversation.IsGroup || conversation.CreatorId != userId ||
            !PdaMessengerConversation.TryTitle(title, out var normalized) ||
            (icon is { } badge && !Enum.IsDefined(badge)) ||
            (conversation.Title == normalized && conversation.GroupIcon == icon))
            return false;

        conversation.Title = normalized;
        conversation.GroupIcon = icon;
        conversation.Revision++;
        return true;
    }

    private static bool TrySetGroupIcon(PdaMessengerConversation conversation, string userId, PdaMessengerGroupIcon? icon)
    {
        if (!conversation.IsGroup || conversation.CreatorId != userId ||
            conversation.GroupIcon == icon || icon is { } badge && !Enum.IsDefined(badge))
            return false;

        conversation.GroupIcon = icon;
        conversation.Revision++;
        return true;
    }
}
