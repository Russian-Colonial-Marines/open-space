using Content.Arcane.Shared.PdaMessenger;
using Content.Shared.PDA;

namespace Content.Arcane.Server.PdaMessenger;

public sealed partial class PdaMessengerCartridgeSystem
{
    private void EditGroup(Entity<PdaMessengerCartridgeComponent> messenger, EntityUid loader,
        EntityUid actor, string selfId, PdaMessengerIdComponent card, PdaMessengerEditGroup request)
    {
        var accepted = false;
        if (messenger.Comp.Server is { } address &&
            card.History.TryGetValue(request.ConversationId, out var group) && group.IsGroup &&
            group.CreatorId == selfId && group.Participants.Exists(member => member.UserId == selfId) &&
            PdaMessengerConversation.TryTitle(request.Title, out var title) &&
            (request.Icon is not { } icon || Enum.IsDefined(icon)) &&
            (group.Title != title || group.GroupIcon != request.Icon) && TryReservePostCooldown(card, actor))
        {
            var payload = new PdaMessengerMutationPayload
            {
                SenderId = selfId,
                ConversationId = group.Id,
                Action = PdaMessengerAction.EditGroup,
                GroupIcon = request.Icon,
                Text = title,
            };
            accepted = SendMutationWithReceipt(loader, address, ref payload);
        }

        _ui.ServerSendUiMessage(loader, PdaUiKey.Key, new PdaMessengerGroupEditResult(request.RequestId, accepted), actor);
    }

    private void SetGroupIcon(Entity<PdaMessengerCartridgeComponent> messenger, EntityUid loader,
        EntityUid actor, string selfId, PdaMessengerIdComponent card, PdaMessengerSetGroupIcon request)
    {
        if (messenger.Comp.Server is not { } address ||
            !card.History.TryGetValue(request.ConversationId, out var group) ||
            !group.IsGroup || group.CreatorId != selfId ||
            request.Icon is { } icon && !Enum.IsDefined(icon) ||
            !TryReservePostCooldown(card, actor))
            return;

        var payload = new PdaMessengerMutationPayload
        {
            SenderId = selfId,
            ConversationId = group.Id,
            Action = PdaMessengerAction.SetGroupIcon,
            GroupIcon = request.Icon,
            Text = string.Empty,
        };
        _deviceNetwork.SendPacket(loader, address, ref payload, _prototype.Index(ServerFrequency).Frequency);
    }
}
