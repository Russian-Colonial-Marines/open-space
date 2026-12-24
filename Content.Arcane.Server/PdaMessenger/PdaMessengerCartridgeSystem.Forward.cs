using Content.Arcane.Shared.PdaMessenger;
using Content.Shared.Database;
using Content.Shared.PDA;

namespace Content.Arcane.Server.PdaMessenger;

public sealed partial class PdaMessengerCartridgeSystem
{
    // Match the exact viewer history rather than assuming an old group member can see all cached relay posts.
    internal bool CanForwardPost(EntityUid loader, string userId, string source, int postId)
    {
        if (!TryCard(loader, out var card) || card.UserId != userId ||
            !card.History.TryGetValue(source, out var history) ||
            !history.Participants.Exists(member => member.UserId == userId))
            return false;

        var post = history.Messages.Find(message => message.Id == postId);
        return !string.IsNullOrEmpty(post.SenderId) && post.GroupMembersAdded == null
            && !card.BlockedUserIds.Contains(post.SenderId)
            && (post.ImageId is not { } image || _media.GetEntry(image) != null);
    }

    private readonly Dictionary<Guid, (bool Accepted, Guid? ImageId)> _forwardReceipts = new();

    internal void ConfirmForward(Guid receipt, Guid? imageId)
    {
        if (_forwardReceipts.ContainsKey(receipt))
            _forwardReceipts[receipt] = (true, imageId);
    }

    private void Forward(Entity<PdaMessengerCartridgeComponent> ent, EntityUid loader, EntityUid actor,
        string sender, PdaMessengerIdComponent card, PdaMessengerForwardMessage request)
    {
        var accepted = false;
        Guid? forwardedImageId = null;
        var acceptedComment = string.Empty;
        if (ent.Comp.Server is { } server && !string.IsNullOrEmpty(request.Recipient) &&
            !string.IsNullOrEmpty(request.SourceConversation) && request.Comment is { } comment &&
            comment.Trim().Length <= _config.GetCVar(ArcanePdaMessengerCVars.MaxMessageLength)
            && CanForwardPost(loader, sender, request.SourceConversation, request.MessageId) && TryReservePostCooldown(card, actor))
        {
            var receipt = Guid.NewGuid();
            var payload = new PdaMessengerForwardPayload
            {
                ReceiptId = receipt,
                SenderId = sender,
                SourceConversation = request.SourceConversation,
                MessageId = request.MessageId,
                Recipient = request.Recipient,
                Comment = comment.Trim(),
                HideAuthor = request.HideAuthor,
                SourceContentRevision = request.SourceContentRevision,
            };
            // The canonical append decides success, independently of the sender's history refresh.
            _forwardReceipts.Add(receipt, default);
            try
            {
                _deviceNetwork.SendPacket(loader, server, ref payload, _prototype.Index(ServerFrequency).Frequency);
                (accepted, forwardedImageId) = _forwardReceipts[receipt];
                acceptedComment = payload.Comment;
            }
            finally
            {
                _forwardReceipts.Remove(receipt);
            }
        }

        if (accepted)
        {
            _adminLog.Add(LogType.PdaInteract, LogImpact.Low,
                $"{ToPrettyString(actor):player} forwarded PDA post {request.MessageId} as {sender} to {request.Recipient} [image={forwardedImageId}].");
            if (acceptedComment.Length != 0)
                _adminLog.Add(LogType.PdaInteract, LogImpact.Low,
                    $"{ToPrettyString(actor):player} added a PDA forwarding comment as {sender} to {request.Recipient}: {acceptedComment}");
        }
        _ui.ServerSendUiMessage(loader, PdaUiKey.Key, new PdaMessengerForwardResult(request.RequestId, accepted), actor);
    }
}
