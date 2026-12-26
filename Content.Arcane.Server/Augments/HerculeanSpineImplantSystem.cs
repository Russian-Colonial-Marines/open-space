// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Medical.Common.Body;
using Content.Medical.Shared.Body;
using Content.Medical.Shared.Cybernetics;
using Content.Shared.Body;
using Content.Shared.Damage.Systems;
using Content.Shared.Emp;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Popups;
using Robust.Shared.Prototypes;

namespace Content.Arcane.Server.Augments;

public sealed partial class HerculeanSpineImplantSystem : EntitySystem
{
    private static readonly EntProtoId GravityCore = "AnomalyCoreGravity";
    private static readonly EntProtoId InertGravityCore = "AnomalyCoreGravityInert";

    [Dependency] private BodyPartSystem _parts = default!;
    [Dependency] private DamageableSystem _damageable = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private SharedPopupSystem _popup = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<HerculeanSpineImplantComponent, OrganEnabledEvent>(OnEnabled);
        SubscribeLocalEvent<HerculeanSpineImplantComponent, OrganDisabledEvent>(OnDisabled);
        SubscribeLocalEvent<HerculeanSpineImplantComponent, EmpPulseEvent>(OnEmp, after: [typeof(CyberneticsSystem)]);
        SubscribeLocalEvent<HerculeanSpineImplantComponent, InteractUsingEvent>(OnInteractUsing);
    }

    private void OnEnabled(Entity<HerculeanSpineImplantComponent> ent, ref OrganEnabledEvent args)
        => EntityManager.AddComponents(args.Body, ent.Comp.Effects);

    private void OnDisabled(Entity<HerculeanSpineImplantComponent> ent, ref OrganDisabledEvent args)
    {
        if (!TerminatingOrDeleted(args.Body))
            EntityManager.RemoveComponents(args.Body, ent.Comp.Effects);
    }

    private void OnInteractUsing(Entity<HerculeanSpineImplantComponent> ent, ref InteractUsingEvent args)
    {
        if (args.Handled || !TryComp<OrganComponent>(ent, out var organ) || organ.Body != null
            || MetaData(args.Used).EntityPrototype?.ID is not { } core || (core != GravityCore.Id && core != InertGravityCore.Id))
            return;

        args.Handled = true;
        if (ent.Comp.Upgrade is not { } upgrade)
        {
            _popup.PopupEntity(Loc.GetString("herculean-spine-core-already-installed"), ent, args.User);
            return;
        }

        var wasHeld = _hands.IsHolding(args.User, ent);
        var atlas = SpawnNextToOrDrop(upgrade, ent.Owner);
        Del(args.Used);
        Del(ent);
        if (wasHeld)
            _hands.TryPickupAnyHand(args.User, atlas);

        _popup.PopupEntity(Loc.GetString("herculean-spine-core-installed"), atlas, args.User);
    }

    private void OnEmp(Entity<HerculeanSpineImplantComponent> ent, ref EmpPulseEvent args)
    {
        if (!TryComp<OrganComponent>(ent, out var organ) || organ.Body is not { } body)
            return;

        args.Affected = true;
        _damageable.TryChangeDamage(_parts.GetOuterOrgan(ent.Owner), ent.Comp.EmpDamage, increaseOnly: true);
        _popup.PopupEntity(Loc.GetString("herculean-spine-emp"), body, body, PopupType.MediumCaution);
    }
}
