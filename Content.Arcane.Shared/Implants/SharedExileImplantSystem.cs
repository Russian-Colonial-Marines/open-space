// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Shared.UserInterface;
using Content.Shared.Whitelist;
using Robust.Shared.Player;

namespace Content.Arcane.Shared.Implants;

public sealed partial class SharedExileImplantSystem : EntitySystem
{
    [Dependency] private INetManager _net = default!;
    [Dependency] private EntityWhitelistSystem _whitelist = default!;

    // Avoid a module dependency on the Lavaland shuttle implementation.
    private readonly EntityWhitelist _consoles = new()
    {
        Components = ["DockingConsole", "SalvageExpeditionConsole"]
    };

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<ExileImplantedComponent, UserOpenActivatableUIAttemptEvent>(OnUserOpenUIAttempt);
    }

    private void OnUserOpenUIAttempt(Entity<ExileImplantedComponent> ent, ref UserOpenActivatableUIAttemptEvent args)
    {
        if (!_whitelist.IsWhitelistPass(_consoles, args.Target))
            return;

        args.Cancel();

        if (!args.Silent)
            SendWarning(args.Target, ent, ExileWarningKind.ShuttleConsole);
    }

    // The denial remains predicted, but only the server sends its warning. The recipient
    // localizes it once, independent of server language and without a duplicate predicted popup.
    public void SendWarning(EntityUid anchor, EntityUid recipient, ExileWarningKind kind)
    {
        if (_net.IsClient || !TryComp<ActorComponent>(recipient, out var actor))
            return;

        RaiseNetworkEvent(new ExileWarningEvent(GetNetEntity(anchor), kind), actor.PlayerSession);
    }
}
