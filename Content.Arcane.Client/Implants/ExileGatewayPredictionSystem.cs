using Content.Shared.Teleportation;
using Content.Trauma.Shared.Gateway;

namespace Content.Arcane.Client.Implants;

public sealed partial class ExileGatewayPredictionSystem : EntitySystem
{
    [SubscribeLocalEvent]
    private void OnPortalTeleportAttempt(Entity<GatewayComponent> ent, ref PortalTeleportAttemptEvent args)
    {
        // The server checks station ownership and carried exiles. Wait for its result
        // instead of predicting a transfer that could break an otherwise valid pull.
        args.Cancelled = true;
    }
}
