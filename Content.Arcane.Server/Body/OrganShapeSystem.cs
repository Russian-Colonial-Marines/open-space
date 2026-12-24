using Content.Shared.Body;
using Content.Shared.Humanoid;
using Content.Shared.Humanoid.Markings;

namespace Content.Arcane.Server.Body;

/// <summary>
/// A regenerated organ is inserted without applying the character profile again.
/// Initialize only empty organs that use a required shape instead of a base sprite.
/// </summary>
public sealed partial class OrganShapeSystem : EntitySystem
{
    [Dependency] private BodySystem _body = default!;
    [Dependency] private MarkingManager _markings = default!;

    [SubscribeLocalEvent]
    private void OnInserted(Entity<VisualOrganMarkingsComponent> ent, ref OrganGotInsertedEvent args)
    {
        if (ent.Comp.ShapeLayer is not { } shape ||
            ent.Comp.Markings.Count != 0 ||
            !TryComp<VisualOrganComponent>(ent, out var visual))
            return;

        if (_body.GetOrgan(args.Target.Owner, HumanoidProfileSystem.TorsoCategory) is { } torso &&
            TryComp<VisualOrganComponent>(torso, out var chest))
        {
            var profile = new BodyRelayedEvent<ApplyOrganProfileDataEvent>(args.Target,
                new ApplyOrganProfileDataEvent(chest.Profile, null));
            RaiseLocalEvent(ent.Owner, ref profile);
        }

        _markings.EnsureValidLimits(ent.Comp.Markings, ent.Comp.MarkingData.Group, [shape],
            visual.Profile.SkinColor, visual.Profile.EyeColor);
        Dirty(ent);
    }
}
