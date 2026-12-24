using Content.Arcane.Server.NanoGallery;
using Content.Arcane.Shared.PdaMessenger;
using Content.Shared.DeviceNetwork.Events;
using Content.Shared.GameTicking;

namespace Content.Arcane.Server.PdaMessenger;

public sealed partial class PdaMessengerServerSystem
{
    [Dependency] private PdaMediaStoreSystem _forwardMedia = default!;

    private void OnForward(Entity<PdaMessengerServerComponent> ent, ref DeviceNetworkPacketEvent<PdaMessengerForwardPayload> args)
    {
        var data = args.Data;
        if (!TryPreparePacketHandling(ent) || data.SenderId == data.Recipient ||
            !ent.Comp.Directory.TryGetValue(data.SenderId, out var sender) ||
            sender.Loader != args.Sender.Owner || sender.Address != args.SenderAddress ||
            !ent.Comp.Conversations.TryGetValue(data.SourceConversation, out var source) ||
            !source.Participants.Exists(member => member.UserId == data.SenderId) ||
            data.MessageId < FirstVisibleMessageId(ent.Comp, data.SourceConversation, data.SenderId) ||
            !_cartridges.CanForwardPost(sender.Loader, data.SenderId, data.SourceConversation, data.MessageId))
            return;

        var post = source.Messages.Find(message => message.Id == data.MessageId);
        var comment = data.Comment.Trim();
        if (string.IsNullOrEmpty(post.SenderId) || post.GroupMembersAdded != null ||
            post.ContentRevision != data.SourceContentRevision ||
            _cartridges.Blocks(sender.Loader, data.SenderId, post.SenderId) ||
            post.Text.Length == 0 && post.ImageId == null ||
            post.ImageId is { } image && _forwardMedia.GetEntry(image) == null ||
            comment.Length > _maxMessageLength || _historyCap < (comment.Length == 0 ? 1 : 2))
            return;

        PdaMessengerConversation destination;
        if (data.Recipient.StartsWith(PdaMessengerConversation.GroupPrefix, StringComparison.Ordinal))
        {
            if (!ent.Comp.Conversations.TryGetValue(data.Recipient, out var group) || !group.IsGroup ||
                !group.Participants.Exists(member => member.UserId == data.SenderId))
                return;
            destination = group;
        }
        else
        {
            if (!ent.Comp.Directory.TryGetValue(data.Recipient, out var recipient) ||
                _cartridges.Blocks(sender.Loader, data.SenderId, data.Recipient) ||
                _cartridges.Blocks(recipient.Loader, data.Recipient, data.SenderId) ||
                _cartridges.Blocks(recipient.Loader, data.Recipient, post.SenderId))
                return;
            var conversationId = PdaMessengerConversation.GetId(data.SenderId, data.Recipient);
            if (!recipient.Listed && !ent.Comp.Conversations.ContainsKey(conversationId))
                return;
            destination = GetOrCreateConversation(ent, sender.Contact, recipient.Contact);
        }

        var time = _gameTicker.RoundDuration();
        PdaMessengerMessage? preceding = comment.Length == 0
            ? null
            : new PdaMessengerMessage(_nextMessageId++, data.SenderId, comment, time) { SentOn = _stationDate };
        var author = data.HideAuthor ? null
            : post.Forwarded ? post.ForwardedAuthor
            : source.Participants.Find(member => member.UserId == post.SenderId).Name ?? post.FormerSenderName;
        var forwarded = new PdaMessengerMessage(_nextMessageId++, data.SenderId, post.Text, time, post.ImageId)
        {
            SentOn = _stationDate,
            Forwarded = true,
            ForwardedAuthor = author,
        };

        // All decisions precede either append; new monotonic IDs and the validated cap make both appends succeed.
        if (preceding is { } first)
            destination.AddMessage(first, _historyCap);
        destination.AddMessage(forwarded, _historyCap);
        if (data.ReceiptId is { } receipt)
            _cartridges.ConfirmForward(receipt, forwarded.ImageId);

        foreach (var member in destination.Participants)
        {
            if (!ent.Comp.Directory.TryGetValue(member.UserId, out var recipient))
                continue;
            if (preceding is { } firstMessage)
                Deliver(ent, destination, firstMessage, recipient);
            Deliver(ent, destination, forwarded, recipient);
        }
    }
}
