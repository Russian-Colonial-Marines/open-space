using Content.Arcane.Shared.PdaMessenger;
using Content.Shared.DeviceNetwork.Components;
using Content.Shared.PDA;

namespace Content.Arcane.Server.PdaMessenger;

public sealed partial class PdaMessengerCartridgeSystem
{
    [Dependency] private PdaMessengerServerSystem _messengerRelay = default!;

    private void GetCommonGroups(Entity<PdaMessengerCartridgeComponent> messenger, EntityUid loader, EntityUid actor,
        string selfId, PdaMessengerCommonGroupsRequest request)
    {
        if (request.RequestId == Guid.Empty || request.PeerId is not { Length: > 0 and <= 128 })
            return;

        List<PdaMessengerCommonGroup> result = [];
        if (messenger.Comp.OpenConversation is { } origin &&
            IsKnownPeer(messenger.Comp, selfId, request.PeerId) &&
            messenger.Comp.Server is { } address &&
            TryComp<DeviceNetworkComponent>(loader, out var device) && _deviceNetwork.IsDeviceConnected((loader, device)) &&
            _deviceNetwork.FindDevice(device.DeviceNetId, address) is { } relay &&
            _station.GetOwningStation(loader) is { } station && _station.GetOwningStation(relay) == station &&
            TryComp<PdaMessengerServerComponent>(relay, out var contacts))
        {
            result = _messengerRelay.GetCommonGroups((relay, contacts), loader, device.Address, selfId, request.PeerId, origin);
        }

        // Reuse the actor validation of OnUiMessage but send only to that actor, never the whole BUI.
        _ui.ServerSendUiMessage(loader, PdaUiKey.Key,
            new PdaMessengerCommonGroupsReply(request.RequestId, selfId, request.PeerId, result), actor);
    }
}
