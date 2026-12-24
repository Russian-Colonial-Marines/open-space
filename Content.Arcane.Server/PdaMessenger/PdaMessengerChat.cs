using Content.Arcane.Shared.PdaMessenger;
using Content.Shared.CartridgeLoader;
using Content.Shared.PDA;
using Robust.Shared.Player;

namespace Content.Arcane.Server.PdaMessenger;

public sealed partial class PdaMessengerCartridgeSystem
{
    private const int MaxChatRepliesPerPlayer = 64;

    private readonly Dictionary<NetUserId, Queue<ChatReply>> _chatReplies = new();

    private readonly record struct ChatReply(Guid Token, EntityUid Loader, EntityUid Card, string UserId, string ConversationId);

    private void ClearChat() => _chatReplies.Clear();

    private void NotifyChat(EntityUid loader, string userId, PdaMessengerContact sender, string? groupTitle,
        string conversationId, string text)
    {
        if (!TryComp<CartridgeLoaderComponent>(loader, out var loaderComp) || !loaderComp.NotificationsEnabled ||
            GetChatRecipient(loader, userId) is not { } recipient)
            return;

        var session = recipient.Session;
        if (!_chatReplies.TryGetValue(session.UserId, out var replies))
        {
            replies = new Queue<ChatReply>();
            _chatReplies.Add(session.UserId, replies);
        }

        if (replies.Count == MaxChatRepliesPerPlayer)
            replies.Dequeue();

        var token = Guid.NewGuid();
        replies.Enqueue(new ChatReply(token, loader, recipient.Card, userId, conversationId));

        // A single-channel event deliberately uses the non-recording overload.
        RaiseNetworkEvent(new PdaMessengerPrivateChatEvent(sender.Name, sender.JobTitle, sender.CustomJobTitle,
            groupTitle, text, token), session.Channel);
    }

    /// <summary>
    /// Resolves only the original card holder for current notifications and saved chat shortcuts.
    /// </summary>
    private (ICommonSession Session, EntityUid Card)? GetChatRecipient(EntityUid loader, string userId)
    {
        if (TerminatingOrDeleted(loader) || !TryComp<PdaComponent>(loader, out var pda) ||
            pda.ContainedId is not { } card || !TryComp<PdaMessengerIdComponent>(card, out var id) ||
            id.UserId != userId || id.ChatOwner is not { } owner)
            return null;

        var current = loader;
        for (var depth = 0; depth < 16 && _container.TryGetContainingContainer(current, out var container); depth++)
        {
            current = container.Owner;
            if (TryComp<ActorComponent>(current, out var actor))
            {
                return actor.PlayerSession.UserId == owner && actor.PlayerSession.AttachedEntity == current
                    ? (actor.PlayerSession, card)
                    : null;
            }
        }

        return null;
    }

    internal bool TryOpenChatReply(ICommonSession session, Guid token)
    {
        if (session.AttachedEntity is not { } actor || !_chatReplies.TryGetValue(session.UserId, out var replies))
            return false;

        foreach (var reply in replies)
        {
            if (reply.Token != token)
                continue;

            if (!_enabled || GetChatRecipient(reply.Loader, reply.UserId) is not { } recipient ||
                recipient.Session != session || recipient.Card != reply.Card ||
                !TryComp<CartridgeLoaderComponent>(reply.Loader, out var loader))
                return false;

            foreach (var messenger in GetMessengers(reply.Loader))
            {
                if (messenger.Comp.User?.UserId != reply.UserId ||
                    !messenger.Comp.History.TryGetValue(reply.UserId, out var history) ||
                    !history.TryGetValue(reply.ConversationId, out var thread) ||
                    !thread.Participants.Exists(participant => participant.UserId == reply.UserId))
                    continue;

                if (!_ui.IsUiOpen(reply.Loader, PdaUiKey.Key, actor) && !_ui.TryOpenUi(reply.Loader, PdaUiKey.Key, actor))
                    return false;

                if (loader.ActiveProgram != messenger.Owner)
                    _cartridgeLoader.ActivateProgram((reply.Loader, loader), messenger.Owner);

                messenger.Comp.ReplyFocusVersion++;
                OpenThread(messenger, reply.ConversationId);
                UpdateUi(messenger, reply.Loader);
                return true;
            }

            return false;
        }

        return false;
    }
}
