// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Shared.Ensnaring;
using Content.Shared.Ensnaring.Components;
using Content.Shared.EntityEffects;

namespace Content.Trauma.Shared.EntityEffects;

/// <summary>
/// Removes bolas from the target entity.
/// </summary>
public sealed partial class RemoveSnares : EntityEffectBase<RemoveSnares>
{
    public override string? EntityEffectGuidebookText(IPrototypeManager prototype, IEntitySystemManager entSys)
        => Loc.GetString("entity-effect-guidebook-remove-snares", ("chance", Probability));
}

public sealed partial class RemoveSnaresEffectSystem : EntityEffectSystem<EnsnareableComponent, RemoveSnares>
{
    [Dependency] private SharedEnsnareableSystem _ensnareable = default!; // Arcane-Edit: Instant do-after > Existing force-free API
    [Dependency] private SharedTransformSystem _transform = default!;

    protected override void Effect(Entity<EnsnareableComponent> ent, ref EntityEffectEvent<RemoveSnares> args)
    {
        // Arcane-Edit-Start: Remove snares from a snapshot rather than mutating the container during iteration.
        var user = args.User ?? ent.Owner;
        foreach (var bola in _ensnareable.ForceFreeAll(ent.AsNullable()))
            _transform.DropNextTo(bola, user);
        // Arcane-Edit-End
    }
}
