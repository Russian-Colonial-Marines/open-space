using Content.Arcane.Shared.PdaMessenger;

namespace Content.Arcane.Server.PdaMessenger;

public sealed partial class PdaMessengerCartridgeSystem
{
    private void AddGroupMembers(Entity<PdaMessengerCartridgeComponent> messenger, EntityUid loader,
        EntityUid actor, string selfId, PdaMessengerIdComponent card, PdaMessengerAddGroupMembers request)
    {
        if (messenger.Comp.Server is not { } address ||
            !card.History.TryGetValue(request.ConversationId, out var group) || !group.IsGroup ||
            group.CreatorId != selfId || !group.Participants.Exists(member => member.UserId == selfId) ||
            request.Members is not { Count: > 0 } ||
            request.Members.Count > PdaMessengerConversation.MaxGroupSize - group.Participants.Count ||
            !TryReservePostCooldown(card, actor))
            return;

        var payload = new PdaMessengerAddGroupMembersPayload
        {
            SenderId = selfId,
            ConversationId = group.Id,
            Members = request.Members,
        };
        _deviceNetwork.SendPacket(loader, address, ref payload, _prototype.Index(ServerFrequency).Frequency);
        if (!card.History.TryGetValue(group.Id, out var updated) || updated.Revision == group.Revision)
            _popup.PopupEntity(Loc.GetString("pda-messenger-ui-group-add-failed"), loader, actor);
    }
}
