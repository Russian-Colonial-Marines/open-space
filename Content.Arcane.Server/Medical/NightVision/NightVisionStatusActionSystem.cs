using Content.Shared.Actions;
using Content.Shared.Overlays;
using Content.Shared.StatusEffectNew;

namespace Content.Arcane.Server.Medical.NightVision;

/// <summary>
/// Grants toggles owned by their night vision status effect, independently of other vision sources.
/// </summary>
public sealed partial class NightVisionStatusActionSystem : EntitySystem
{
    [Dependency] private SharedActionsSystem _actions = default!;

    [SubscribeLocalEvent]
    private void OnStatusEffectApplied(Entity<NightVisionComponent> ent, ref StatusEffectAppliedEvent args)
    {
        if (!ent.Comp.RelayOverlay || ent.Comp.Action is not { } prototype)
            return;

        _actions.AddAction(args.Target, ref ent.Comp.ActionEntity, prototype, ent);
    }

    [SubscribeLocalEvent]
    private void OnStatusEffectRemoved(Entity<NightVisionComponent> ent, ref StatusEffectRemovedEvent args)
    {
        if (ent.Comp.ActionEntity is { } action)
            _actions.RemoveProvidedAction(args.Target, ent, action);
    }
}
