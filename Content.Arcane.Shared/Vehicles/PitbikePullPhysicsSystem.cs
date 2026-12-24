using Content.Shared.Movement.Events;
using Content.Shared.Movement.Pulling.Components;

namespace Content.Arcane.Shared.Vehicles;

/// <summary>
/// Adds drag to a pit bike while someone pulls it, without changing its free coasting.
/// </summary>
public sealed partial class PitbikePullPhysicsSystem : EntitySystem
{
    private const float PulledFrictionMultiplier = 4f;

    /// <inheritdoc />
    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PitbikeComponent, TileFrictionEvent>(OnTileFriction);
    }

    private void OnTileFriction(Entity<PitbikeComponent> bike, ref TileFrictionEvent args)
    {
        if (TryComp<PullableComponent>(bike.Owner, out var pullable) && pullable.BeingPulled)
            args.Modifier *= PulledFrictionMultiplier;
    }
}
