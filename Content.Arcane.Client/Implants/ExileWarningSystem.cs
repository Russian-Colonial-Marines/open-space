// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Arcane.Shared.Implants;
using Content.Shared.Popups;

namespace Content.Arcane.Client.Implants;

public sealed partial class ExileWarningSystem : EntitySystem
{
    [Dependency] private SharedPopupSystem _popup = default!;

    [SubscribeNetworkEvent]
    private void OnWarning(ExileWarningEvent args)
    {
        if (!TryGetEntity(args.Anchor, out var anchor) || !HasComp<TransformComponent>(anchor))
            return;

        LocId key = args.Kind switch
        {
            ExileWarningKind.StationGateway => "exile-implant-gateway-blocked",
            _ => "exile-implant-shuttle-console-locked",
        };
        _popup.PopupEntity(Loc.GetString(key), anchor.Value, PopupType.MediumCaution);
    }
}
