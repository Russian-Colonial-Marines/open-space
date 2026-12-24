// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Arcane.Shared.Implants;
using Content.Shared.Implants;
using Content.Shared.Implants.Components;
using Content.Shared.Mobs.Components;
using Content.Shared.Projectiles;
using Content.Shared.Whitelist;
using Robust.Shared.Player;

namespace Content.Arcane.Server.Implants;

public sealed partial class ImplantOnHitSystem : EntitySystem
{
    [Dependency] private EntityWhitelistSystem _whitelist = default!;
    [Dependency] private SharedSubdermalImplantSystem _implant = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<ImplantOnHitComponent, ProjectileHitEvent>(OnProjectileHit);
    }

    private void OnProjectileHit(Entity<ImplantOnHitComponent> ent, ref ProjectileHitEvent args)
    {
        if (!HasComp<MobStateComponent>(args.Target) ||
            !ProtoMan.Index(ent.Comp.Implant).TryGetComponent<SubdermalImplantComponent>(out var prototype, Factory) ||
            !_whitelist.CheckBoth(args.Target, prototype.Blacklist, prototype.Whitelist))
            return;

        if (TryComp<ImplantedComponent>(args.Target, out var implanted))
        {
            foreach (var implant in implanted.ImplantContainer.ContainedEntities)
            {
                if (Prototype(implant)?.ID == ent.Comp.Implant.Id)
                    return;
            }
        }

        var inserted = _implant.AddImplant(args.Target, ent.Comp.Implant);
        if (ent.Comp.ShowTracSignal
            && inserted is { } uid
            && TryComp<ImplantedComponent>(args.Target, out var holder)
            && holder.ImplantContainer.Contains(uid))
        {
            RaiseNetworkEvent(new TracInstalledEvent(GetNetEntity(args.Target)), Filter.Pvs(args.Target));
        }
    }
}
